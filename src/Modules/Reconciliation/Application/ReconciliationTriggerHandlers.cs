using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.Events;
using PayLink.Reconciliation.Contracts;
using PayLink.Reconciliation.Contracts.Commands;
using PayLink.Reconciliation.Domain;

namespace PayLink.Reconciliation.Application;

internal sealed class SettlementReadyHandler(
    IReconciliationRepository repository,
    IJobScheduler scheduler,
    IClock clock) : IEventHandler<SettlementReadyV1>
{
    public async Task HandleAsync(
        EventEnvelope<SettlementReadyV1> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        var p = message.Payload;
        await repository.UpsertSettlementImportAsync(
            new SettlementImportRecord(p.ImportId, p.BillerId, p.CairoDay, p.Checksum, p.IsComplete, p.ReceivedAtUtc, null),
            transaction,
            cancellationToken);

        var cutoffUtc = p.ReceivedAtUtc.ToUniversalTime();
        var job = new ScheduledJob<ReconciliationComparisonJobPayload>(
            $"reconcile:{p.ImportId:D}",
            ReconciliationService.CompareJobType,
            1,
            clock.UtcNow,
            new ReconciliationComparisonJobPayload(p.ImportId, cutoffUtc, message.Metadata.CorrelationId),
            new ActorContext(null, ActorRole.System, message.Metadata.CorrelationId),
            MaxAttempts: 5,
            RetryDelay: TimeSpan.FromMinutes(1));

        await scheduler.ScheduleAsync(job, transaction, cancellationToken);
    }
}

internal sealed class NightlyRunDueHandler(
    IReconciliationRepository repository,
    IJobScheduler scheduler) : IEventHandler<NightlyRunDueV1>
{
    public async Task HandleAsync(
        EventEnvelope<NightlyRunDueV1> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        var p = message.Payload;
        var uncompared = await repository.ListUncomparedImportsForDayAsync(p.CairoDay, transaction, cancellationToken);
        foreach (var import in uncompared)
        {
            var job = new ScheduledJob<ReconciliationComparisonJobPayload>(
                $"reconcile:{import.ImportId:D}",
                ReconciliationService.CompareJobType,
                1,
                p.DueAtUtc,
                new ReconciliationComparisonJobPayload(import.ImportId, p.CutoffUtc.ToUniversalTime(), message.Metadata.CorrelationId),
                new ActorContext(null, ActorRole.System, message.Metadata.CorrelationId),
                MaxAttempts: 5,
                RetryDelay: TimeSpan.FromMinutes(1));

            await scheduler.ScheduleAsync(job, transaction, cancellationToken);
        }
    }
}

internal sealed class ReconciliationComparisonJobHandler(IReconciliationComparison comparison)
    : IJobHandler<ReconciliationComparisonJobPayload>
{
    public async Task HandleAsync(
        ScheduledJob<ReconciliationComparisonJobPayload> job,
        CancellationToken cancellationToken = default)
    {
        var result = await comparison.RunComparisonAsync(
            new RunComparisonCommand(job.Payload.ImportId, job.Payload.CutoffUtc, job.Payload.CorrelationId),
            cancellationToken);

        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Reconciliation comparison failed with {result.Error}.");
        }
    }
}
