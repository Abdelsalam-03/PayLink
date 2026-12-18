using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.Audit.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.Integration.Tests;

public sealed class AuditIntegrationTests
{
    [PostgresFact]
    public async Task Audit_records_are_persisted_and_history_is_filterable_and_pageable()
    {
        await using var database = await PostgresFixture.CreateAsync();
        await using var services = database.NewProvider(includeAuditModule: true);
        var migrations = services.GetRequiredService<MigrationRunner>();
        await migrations.ApplyAsync(default);
        Assert.True(await migrations.IsReadyAsync(default));

        using var scope = services.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditApi>();
        var coordinator = scope.ServiceProvider.GetRequiredService<ITransactionCoordinator>();
        var actor = new ActorIdentity(Guid.NewGuid(), ActorRole.Customer);
        var financialTransactionId = Guid.NewGuid();
        var paymentReference = "PAY-AUDIT-1001";
        var occurredAtUtc = database.Clock.UtcNow;

        var financialResult = await coordinator.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            var result = await audit.AppendFinancialAsync(
                new FinancialAuditRecord(
                    financialTransactionId,
                    Guid.NewGuid(),
                    actor,
                    actor,
                    new FinancialAccountReference(Guid.NewGuid(), FinancialAccountType.WalletAvailable),
                    new FinancialAccountReference(Guid.NewGuid(), FinancialAccountType.BillerPayable),
                    new Money(352.50m),
                    "Bill payment",
                    occurredAtUtc,
                    "audit-financial-correlation",
                    paymentReference),
                transaction,
                cancellationToken);
            Assert.True(result.IsSuccess);
            return TransactionDecision<Result<AuditId>>.Commit(result);
        });
        Assert.True(financialResult.IsSuccess);

        var before = new AuditPropertySnapshot(
            ImmutableDictionary<string, string>.Empty.Add("status", "pending"));
        var after = new AuditPropertySnapshot(
            ImmutableDictionary<string, string>.Empty.Add("status", "active"));
        var administrativeResult = await coordinator.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            var result = await audit.AppendAdministrativeAsync(
                new AdministrativeAuditRecord(
                    new ActorIdentity(Guid.NewGuid(), ActorRole.Administrator),
                    new AuditTarget("BillerConfiguration", "biller-42"),
                    "EnableBiller",
                    before,
                    after,
                    "Approved configuration review",
                    occurredAtUtc.AddMinutes(1),
                    "audit-administrative-correlation"),
                transaction,
                cancellationToken);
            Assert.True(result.IsSuccess);
            return TransactionDecision<Result<AuditId>>.Commit(result);
        });
        Assert.True(administrativeResult.IsSuccess);

        var lifecycleResult = await audit.AppendSecurityOrLifecycleAsync(
            new SecurityOrLifecycleAuditRecord(
                actor,
                "PaymentCompleted",
                new AuditTarget("Payment", paymentReference),
                paymentReference,
                occurredAtUtc.AddSeconds(1),
                "Biller confirmed payment",
                "audit-lifecycle-correlation"));
        Assert.True(lifecycleResult.IsSuccess);

        var queryActor = new ActorContext(Guid.NewGuid(), ActorRole.Administrator, "audit-query-correlation");
        var financialHistory = await audit.GetAuditHistoryAsync(new AuditHistoryQuery(
            queryActor,
            new AuditTarget("FinancialTransaction", financialTransactionId.ToString()),
            null,
            new PageRequest(10)));
        Assert.True(financialHistory.IsSuccess);
        var financial = Assert.Single(financialHistory.Value!.Items);
        Assert.Equal(AuditCategory.Financial, financial.Category);
        Assert.Equal(352.50m, financial.Financial!.Amount.Amount);
        Assert.Equal(financialTransactionId, financial.Financial.FinancialTransactionId);
        Assert.Equal("EGP", financial.Financial.Amount.Currency);

        var administrativeHistory = await audit.GetAuditHistoryAsync(new AuditHistoryQuery(
            queryActor,
            new AuditTarget("BillerConfiguration", "biller-42"),
            null,
            new PageRequest(10)));
        Assert.True(administrativeHistory.IsSuccess);
        var administrative = Assert.Single(administrativeHistory.Value!.Items);
        Assert.Equal("pending", administrative.Administrative!.Before!.Properties["status"]);
        Assert.Equal("active", administrative.Administrative.After!.Properties["status"]);

        var firstPaymentPage = await audit.GetAuditHistoryAsync(new AuditHistoryQuery(
            queryActor,
            null,
            paymentReference,
            new PageRequest(1)));
        Assert.True(firstPaymentPage.IsSuccess);
        Assert.Equal(AuditCategory.SecurityOrLifecycle, Assert.Single(firstPaymentPage.Value!.Items).Category);
        Assert.NotNull(firstPaymentPage.Value.NextCursor);

        var secondPaymentPage = await audit.GetAuditHistoryAsync(new AuditHistoryQuery(
            queryActor,
            null,
            paymentReference,
            new PageRequest(1, firstPaymentPage.Value.NextCursor)));
        Assert.True(secondPaymentPage.IsSuccess);
        var secondPaymentEntry = Assert.Single(secondPaymentPage.Value!.Items);
        Assert.Equal(AuditCategory.Financial, secondPaymentEntry.Category);
    }
}