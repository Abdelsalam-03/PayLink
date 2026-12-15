using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Fees.Application;
using PayLink.Fees.Contracts.Commands;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Contracts.Queries;
using PayLink.Fees.Domain;
using PayLink.Testing;

namespace PayLink.Fees.Tests;

public sealed class FeesApplicationTests
{
    private static readonly Guid BillerId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid ServiceId = Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly ServiceKey Service = new(BillerId, ServiceId);
    private static readonly Guid RuleId = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid AdminId = Guid.Parse("10000000-0000-0000-0000-000000000099");
    private static readonly Guid AgentId = Guid.Parse("10000000-0000-0000-0000-000000000050");

    private static ActorContext AdminActor() => new(AdminId, ActorRole.Administrator, "corr-admin");

    [Fact]
    public async Task CalculateQuote_ComputesNormalAndAgentAssistedQuote_AndAppliesCairoPromotion()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var repo = new InMemoryFeesRepository();
        var tx = new FakeTransactionCoordinator(repo);
        var audit = new ContractFake<IAuditApi>();
        audit.Respond(a => a.AppendAdministrativeAsync(default!, default!, default),
            Result<AuditId>.Success(new AuditId(Guid.NewGuid()), "corr-admin"));

        var fees = new FeesService(repo, tx, clock, new FeesOptions(), audit.Api);

        // Missing rule -> NotFound
        var missing = await fees.CalculateQuoteAsync(
            new CalculateQuoteQuery(Service, new Money(350m), clock.UtcNow, false));
        Assert.False(missing.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, missing.Error);

        // Seed rule via admin
        var upsert = await fees.UpsertFeeRuleAsync(new UpsertFeeRuleCommand(
            AdminActor(), RuleId, Service, new FixedFeeRule(new Money(2.50m)), true, null));
        Assert.True(upsert.IsSuccess);

        // Agent-assisted quote
        var agentQuote = await fees.CalculateQuoteAsync(
            new CalculateQuoteQuery(Service, new Money(350.00m), clock.UtcNow, true));
        Assert.True(agentQuote.IsSuccess);
        Assert.Equal(2.50m, agentQuote.Value!.Fee.Amount);
        Assert.Equal(352.50m, agentQuote.Value.Total.Amount);
        Assert.Equal(0.40m, agentQuote.Value.AgentRate);
        Assert.Equal(1.00m, agentQuote.Value.AgentCommission!.Value.Amount);
        Assert.Null(agentQuote.Value.PromotionId);

        // Activate promotion on Cairo date 2026-12-02..2026-12-03
        var promo = await fees.SetPromotionAsync(new SetPromotionCommand(
            AdminActor(), BillerId, new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 3), null));
        Assert.True(promo.IsSuccess);

        var promoQuote = await fees.CalculateQuoteAsync(
            new CalculateQuoteQuery(Service, new Money(350.00m), clock.UtcNow, true));
        Assert.True(promoQuote.IsSuccess);
        Assert.Equal(0.00m, promoQuote.Value!.Fee.Amount);
        Assert.Equal(350.00m, promoQuote.Value.Total.Amount);
        Assert.Equal(0.00m, promoQuote.Value.AgentCommission!.Value.Amount);
        Assert.Equal(promo.Value!.PromotionId, promoQuote.Value.PromotionId);
        Assert.True(promoQuote.Value.PricingVersion > agentQuote.Value.PricingVersion);
    }

    [Fact]
    public async Task UpsertFeeRule_UpdatesImmediately_EnforcesAuthVersionAndAuditRollback()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var repo = new InMemoryFeesRepository();
        var tx = new FakeTransactionCoordinator(repo);
        var auditCalls = new List<AdministrativeAuditRecord>();
        var failAudit = false;
        var audit = new ContractFake<IAuditApi>();
        audit.Handle(a => a.AppendAdministrativeAsync(default!, default!, default), inv =>
        {
            var record = inv.Argument<AdministrativeAuditRecord>(0);
            if (failAudit)
            {
                return Task.FromResult(Result<AuditId>.Failure(ErrorCode.TransientInfrastructureError, record.CorrelationId));
            }
            auditCalls.Add(record);
            return Task.FromResult(Result<AuditId>.Success(new AuditId(Guid.NewGuid()), record.CorrelationId));
        });

        var fees = new FeesService(repo, tx, clock, new FeesOptions(), audit.Api);

        // Anonymous & Customer rejected
        var anon = await fees.UpsertFeeRuleAsync(new UpsertFeeRuleCommand(
            new(null, ActorRole.Anonymous, "c1"), RuleId, Service, new FixedFeeRule(new Money(2.50m)), true, null));
        Assert.Equal(ErrorCode.Unauthenticated, anon.Error);

        var customer = await fees.UpsertFeeRuleAsync(new UpsertFeeRuleCommand(
            new(Guid.NewGuid(), ActorRole.Customer, "c2"), RuleId, Service, new FixedFeeRule(new Money(2.50m)), true, null));
        Assert.Equal(ErrorCode.Forbidden, customer.Error);

        // Create v1
        var v1 = await fees.UpsertFeeRuleAsync(new UpsertFeeRuleCommand(
            AdminActor(), RuleId, Service, new FixedFeeRule(new Money(2.50m)), true, null));
        Assert.True(v1.IsSuccess);
        Assert.Equal(1, v1.Value!.Version);
        Assert.Single(auditCalls);

        // Stale expected version -> conflict
        var stale = await fees.UpsertFeeRuleAsync(new UpsertFeeRuleCommand(
            AdminActor(), RuleId, Service, new FixedFeeRule(new Money(3.00m)), true, 0));
        Assert.Equal(ErrorCode.IdempotencyConflict, stale.Error);

        // Audit failure rolls back update
        failAudit = true;
        var rolledBack = await fees.UpsertFeeRuleAsync(new UpsertFeeRuleCommand(
            AdminActor(), RuleId, Service, new FixedFeeRule(new Money(9.00m)), true, 1));
        Assert.False(rolledBack.IsSuccess);
        var afterRollback = await fees.CalculateQuoteAsync(
            new CalculateQuoteQuery(Service, new Money(100m), clock.UtcNow, false));
        Assert.Equal(2.50m, afterRollback.Value!.Fee.Amount);

        // Valid runtime update -> immediately reflected
        failAudit = false;
        var v2 = await fees.UpsertFeeRuleAsync(new UpsertFeeRuleCommand(
            AdminActor(), RuleId, Service, new FixedFeeRule(new Money(3.00m)), true, 1));
        Assert.True(v2.IsSuccess);
        Assert.Equal(2, v2.Value!.Version);

        var updatedQuote = await fees.CalculateQuoteAsync(
            new CalculateQuoteQuery(Service, new Money(100m), clock.UtcNow, false));
        Assert.Equal(3.00m, updatedQuote.Value!.Fee.Amount);
    }

    [Fact]
    public async Task RecordCommission_JoinsCallerTransaction_IsIdempotent_AndDetectsConflict()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var repo = new InMemoryFeesRepository();
        var tx = new FakeTransactionCoordinator(repo);
        var commissions = new CommissionsService(repo, tx, clock);
        var callerTx = new FakeTransactionContext();

        var cmd = new RecordCommissionCommand(
            "pay-001", AgentId, new Money(2.50m), 0.40m, new Money(1.00m), new OperationKey("comm:pay-001"));

        var first = await commissions.RecordCommissionAsync(cmd, callerTx);
        Assert.True(first.IsSuccess);
        Assert.Equal(0, tx.CoordinatorCalls); // Must NOT open nested transaction!

        // Exact replay -> same CommissionId
        var replay = await commissions.RecordCommissionAsync(cmd, callerTx);
        Assert.True(replay.IsSuccess);
        Assert.Equal(first.Value!.CommissionId, replay.Value!.CommissionId);

        // Conflicting payload on same PaymentReference -> IdempotencyConflict
        var conflict = await commissions.RecordCommissionAsync(
            cmd with { FeeBase = new Money(5.00m), Amount = new Money(2.00m) }, callerTx);
        Assert.False(conflict.IsSuccess);
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.Error);

        var fetched = await commissions.GetCommissionAsync(new GetCommissionQuery("pay-001"));
        Assert.True(fetched.IsSuccess);
        Assert.Equal(first.Value.CommissionId, fetched.Value!.CommissionId);
    }

    [Fact]
    public async Task UpsertFeeRule_And_SetPromotion_ConcurrentVersionConflictOnWrite_RollsBackWithoutAudit()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var repo = new InMemoryFeesRepository();
        var tx = new FakeTransactionCoordinator(repo);
        var auditCalls = 0;
        var audit = new ContractFake<IAuditApi>();
        audit.Handle(a => a.AppendAdministrativeAsync(default!, default!, default), inv =>
        {
            auditCalls++;
            var record = inv.Argument<AdministrativeAuditRecord>(0);
            return Task.FromResult(Result<AuditId>.Success(new AuditId(Guid.NewGuid()), record.CorrelationId));
        });

        var fees = new FeesService(repo, tx, clock, new FeesOptions(), audit.Api);
        Assert.True((await fees.UpsertFeeRuleAsync(new UpsertFeeRuleCommand(
            AdminActor(), RuleId, Service, new FixedFeeRule(new Money(2.50m)), true, null))).IsSuccess);
        Assert.True((await fees.SetPromotionAsync(new SetPromotionCommand(
            AdminActor(), BillerId, new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 3), null))).IsSuccess);

        var callsBeforeRace = auditCalls;
        repo.SimulateConcurrentWriteConflict = true;

        var ruleRace = await fees.UpsertFeeRuleAsync(new UpsertFeeRuleCommand(
            AdminActor(), RuleId, Service, new FixedFeeRule(new Money(4.00m)), true, 1));
        Assert.Equal(ErrorCode.IdempotencyConflict, ruleRace.Error);

        var promoRace = await fees.SetPromotionAsync(new SetPromotionCommand(
            AdminActor(), BillerId, new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 5), 1));
        Assert.Equal(ErrorCode.IdempotencyConflict, promoRace.Error);
        Assert.Equal(callsBeforeRace, auditCalls);
    }

    private sealed class FakeTransactionContext : ITransactionContext;

    private sealed class FakeTransactionCoordinator(InMemoryFeesRepository repo) : ITransactionCoordinator
    {
        public int CoordinatorCalls { get; private set; }

        public async Task<T> ExecuteAsync<T>(
            Func<ITransactionContext, CancellationToken, Task<TransactionDecision<T>>> work,
            CancellationToken cancellationToken = default)
        {
            CoordinatorCalls++;
            var snapshot = repo.Snapshot();
            var decision = await work(new FakeTransactionContext(), cancellationToken);
            if (!decision.ShouldCommit)
            {
                repo.Restore(snapshot);
            }
            return decision.Value;
        }
    }

    private sealed class InMemoryFeesRepository : IFeesRepository
    {
        private long sequence;
        public bool SimulateConcurrentWriteConflict { get; set; }
        private Dictionary<Guid, StoredFeeRule> rules = [];
        private Dictionary<Guid, StoredPromotion> promotions = [];
        private Dictionary<string, CommissionRecord> commissionsByRef = new(StringComparer.Ordinal);
        private Dictionary<string, CommissionRecord> commissionsByKey = new(StringComparer.Ordinal);

        internal (long Seq, Dictionary<Guid, StoredFeeRule> Rules, Dictionary<Guid, StoredPromotion> Promotions,
            Dictionary<string, CommissionRecord> ByRef, Dictionary<string, CommissionRecord> ByKey) Snapshot() =>
            (sequence, new(rules), new(promotions), new(commissionsByRef, StringComparer.Ordinal), new(commissionsByKey, StringComparer.Ordinal));

        internal void Restore(
            (long Seq, Dictionary<Guid, StoredFeeRule> Rules, Dictionary<Guid, StoredPromotion> Promotions,
            Dictionary<string, CommissionRecord> ByRef, Dictionary<string, CommissionRecord> ByKey) snap)
        {
            sequence = snap.Seq;
            rules = snap.Rules;
            promotions = snap.Promotions;
            commissionsByRef = snap.ByRef;
            commissionsByKey = snap.ByKey;
        }

        public Task<StoredFeeRule?> GetActiveRuleByServiceAsync(ServiceKey service, ITransactionContext tx, CancellationToken ct) =>
            Task.FromResult(rules.Values.FirstOrDefault(r => r.IsActive && r.Service == service));

        public Task<StoredFeeRule?> GetRuleByIdAsync(Guid ruleId, ITransactionContext tx, CancellationToken ct, bool forUpdate = false) =>
            Task.FromResult(rules.GetValueOrDefault(ruleId));

        public Task<StoredPromotion?> GetPromotionByBillerAsync(Guid billerId, ITransactionContext tx, CancellationToken ct, bool forUpdate = false) =>
            Task.FromResult(promotions.GetValueOrDefault(billerId));

        public Task<IReadOnlyList<StoredFeeRule>> ListRulesAsync(
            Guid? billerId, ServiceKey? service, bool activeOnly, Guid? afterRuleId, int limit, ITransactionContext tx, CancellationToken ct)
        {
            var items = rules.Values
                .Where(r => (!billerId.HasValue || r.Service.BillerId == billerId.Value)
                    && (!service.HasValue || r.Service == service.Value)
                    && (!activeOnly || r.IsActive)
                    && (!afterRuleId.HasValue || r.RuleId.CompareTo(afterRuleId.Value) > 0))
                .OrderBy(r => r.RuleId)
                .Take(limit)
                .ToArray();
            return Task.FromResult<IReadOnlyList<StoredFeeRule>>(items);
        }

        public Task<StoredFeeRule?> TryUpsertRuleAsync(
            Guid ruleId, ServiceKey service, FeeRuleDefinition definition, bool isActive, long? expectedPreviousVersion, long nextVersion, ITransactionContext tx, CancellationToken ct)
        {
            if (SimulateConcurrentWriteConflict)
            {
                return Task.FromResult<StoredFeeRule?>(null);
            }

            var stored = new StoredFeeRule(ruleId, service, definition, isActive, nextVersion, ++sequence);
            rules[ruleId] = stored;
            return Task.FromResult<StoredFeeRule?>(stored);
        }

        public Task<StoredPromotion?> TryUpsertPromotionAsync(
            Guid promotionId, Guid billerId, DateOnly startsOn, DateOnly endsOnInclusive, long? expectedPreviousVersion, long nextVersion, ITransactionContext tx, CancellationToken ct)
        {
            if (SimulateConcurrentWriteConflict)
            {
                return Task.FromResult<StoredPromotion?>(null);
            }

            var stored = new StoredPromotion(promotionId, billerId, startsOn, endsOnInclusive, nextVersion, ++sequence);
            promotions[billerId] = stored;
            return Task.FromResult<StoredPromotion?>(stored);
        }

        public Task<CommissionRecord?> GetCommissionByPaymentReferenceAsync(string paymentReference, ITransactionContext tx, CancellationToken ct) =>
            Task.FromResult(commissionsByRef.GetValueOrDefault(paymentReference));

        public Task<CommissionRecord?> GetCommissionByOperationKeyAsync(string operationKey, ITransactionContext tx, CancellationToken ct) =>
            Task.FromResult(commissionsByKey.GetValueOrDefault(operationKey));

        public Task<CommissionRecord> InsertCommissionAsync(CommissionRecord record, ITransactionContext tx, CancellationToken ct)
        {
            commissionsByRef[record.PaymentReference] = record;
            commissionsByKey[record.OperationKey.Value] = record;
            return Task.FromResult(record);
        }
    }
}
