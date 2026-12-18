using System.Collections.Immutable;
using PayLink.Audit.Application;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Queries;
using PayLink.Audit.Domain;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using Xunit;

namespace PayLink.Audit.Tests;

public sealed class AuditServiceTests
{
    private readonly InMemoryAuditRepository repository = new();
    private readonly FakeTransactionCoordinator coordinator = new();
    private readonly AuditService service;

    public AuditServiceTests()
    {
        service = new AuditService(repository, coordinator);
    }

    [Fact]
    public async Task AppendFinancialAsync_ValidRecord_StoresEntryAndReturnsAuditId()
    {
        var actor = new ActorIdentity(Guid.NewGuid(), ActorRole.Customer);
        var record = new FinancialAuditRecord(
            FinancialTransactionId: Guid.NewGuid(),
            MovementId: Guid.NewGuid(),
            InitiatingActor: actor,
            ExecutingActor: actor,
            Sender: new FinancialAccountReference(Guid.NewGuid(), FinancialAccountType.WalletAvailable),
            Receiver: new FinancialAccountReference(Guid.NewGuid(), FinancialAccountType.WalletHeld),
            Amount: new Money(352.50m),
            Purpose: "Hold funds for electricity bill",
            OccurredAtUtc: DateTimeOffset.UtcNow,
            CorrelationId: "corr-101",
            PaymentReference: "PAY-101");

        var result = await service.AppendFinancialAsync(record, new FakeTransactionContext());

        Assert.True(result.IsSuccess);
        Assert.NotEqual(Guid.Empty, result.Value.Value);
        Assert.Single(repository.Entries);
        Assert.Equal(AuditCategory.Financial, repository.Entries[0].Category);
    }

    [Fact]
    public async Task AppendFinancialAsync_EmptyPurpose_ReturnsInvalidInput()
    {
        var actor = new ActorIdentity(Guid.NewGuid(), ActorRole.Customer);
        var record = new FinancialAuditRecord(
            Guid.NewGuid(), Guid.NewGuid(), actor, actor,
            new FinancialAccountReference(Guid.NewGuid(), FinancialAccountType.WalletAvailable),
            new FinancialAccountReference(Guid.NewGuid(), FinancialAccountType.WalletHeld),
            new Money(100m), "", DateTimeOffset.UtcNow, "corr-102", "PAY-102");

        var result = await service.AppendFinancialAsync(record, new FakeTransactionContext());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidInput, result.Error);
        Assert.Empty(repository.Entries);
    }

    [Fact]
    public async Task AppendSecurityOrLifecycleAsync_WithoutTransaction_UsesCoordinatorAndStoresEntry()
    {
        var record = new SecurityOrLifecycleAuditRecord(
            new ActorIdentity(Guid.NewGuid(), ActorRole.Customer),
            "VelocityBlocked",
            new AuditTarget("Account", "acc-1"),
            null,
            DateTimeOffset.UtcNow,
            "More than 5 payments in 60 seconds",
            "corr-103");

        var result = await service.AppendSecurityOrLifecycleAsync(record);

        Assert.True(result.IsSuccess);
        Assert.Single(repository.Entries);
        Assert.Equal("VelocityBlocked", repository.Entries[0].Action);
    }

    [Fact]
    public async Task GetAuditHistoryAsync_CustomerRole_ReturnsForbidden()
    {
        var query = new AuditHistoryQuery(
            new ActorContext(Guid.NewGuid(), ActorRole.Customer, "corr-104"),
            new AuditTarget("Account", "acc-1"),
            null,
            new PageRequest(20));

        var result = await service.GetAuditHistoryAsync(query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.Forbidden, result.Error);
    }

    [Fact]
    public async Task GetAuditHistoryAsync_InvalidCursor_ReturnsInvalidInputBeforeStartingTransaction()
    {
        var query = new AuditHistoryQuery(
            new ActorContext(Guid.NewGuid(), ActorRole.Administrator, "corr-invalid-cursor"),
            new AuditTarget("Payment", "PAY-105"),
            null,
            new PageRequest(10, "not-a-valid-cursor"));

        var result = await service.GetAuditHistoryAsync(query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidInput, result.Error);
        Assert.Equal(0, coordinator.Calls);
    }

    [Fact]
    public async Task GetAuditHistoryAsync_AdminQueriesByPaymentReference_ReturnsDescendingResults()
    {
        var t1 = DateTimeOffset.UtcNow.AddMinutes(-5);
        var t2 = DateTimeOffset.UtcNow;
        var actor = new ActorIdentity(Guid.NewGuid(), ActorRole.Customer);

        await service.AppendFinancialAsync(new FinancialAuditRecord(
            Guid.NewGuid(), Guid.NewGuid(), actor, actor,
            new FinancialAccountReference(Guid.NewGuid(), FinancialAccountType.WalletAvailable),
            new FinancialAccountReference(Guid.NewGuid(), FinancialAccountType.WalletHeld),
            new Money(50m), "Hold", t1, "corr-1", "PAY-999"), new FakeTransactionContext());

        await service.AppendSecurityOrLifecycleAsync(new SecurityOrLifecycleAuditRecord(
            actor, "Completed", new AuditTarget("Payment", "PAY-999"), "PAY-999", t2, "Biller confirmed", "corr-2"));

        var query = new AuditHistoryQuery(
            new ActorContext(Guid.NewGuid(), ActorRole.Administrator, "corr-admin"),
            null,
            "PAY-999",
            new PageRequest(10));

        var result = await service.GetAuditHistoryAsync(query);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Items.Length);
        Assert.Equal("Completed", result.Value.Items[0].Action);
    }

    private sealed class FakeTransactionContext : ITransactionContext { }

    private sealed class FakeTransactionCoordinator : ITransactionCoordinator
    {
        public int Calls { get; private set; }

        public async Task<T> ExecuteAsync<T>(
            Func<ITransactionContext, CancellationToken, Task<TransactionDecision<T>>> work,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            var decision = await work(new FakeTransactionContext(), cancellationToken);
            return decision.Value;
        }
    }

    private sealed class InMemoryAuditRepository : IAuditRepository
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task InsertAsync(AuditEntry entry, ITransactionContext transaction, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<Page<AuditView>> QueryHistoryAsync(
            AuditTarget? target, string? paymentReference, PageRequest page,
            ITransactionContext transaction, CancellationToken cancellationToken)
        {
            var items = Entries
                .Where(e =>
                    (target is null || (e.Target?.Type == target.Type && e.Target?.Id == target.Id)) &&
                    (paymentReference is null || e.PaymentReference == paymentReference))
                .OrderByDescending(e => e.OccurredAtUtc)
                .ThenByDescending(e => e.AuditId.Value)
                .Take(page.Limit)
                .Select(e => e.ToView())
                .ToImmutableArray();

            return Task.FromResult(new Page<AuditView>(items, page, null));
        }
    }
}