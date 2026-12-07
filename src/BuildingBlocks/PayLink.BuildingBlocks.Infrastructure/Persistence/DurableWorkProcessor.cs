using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PayLink.BuildingBlocks.Infrastructure.Events;
using PayLink.BuildingBlocks.Infrastructure.Jobs;

namespace PayLink.BuildingBlocks.Infrastructure.Persistence;

internal sealed class DurableWorkProcessor(
    DurableQueue queue,
    InProcessDispatcher events,
    JobRegistry jobs,
    IServiceScopeFactory scopeFactory,
    PayLinkInfrastructureOptions options,
    ILogger<DurableWorkProcessor> logger)
{
    internal async Task<bool> ProcessOneAsync(QueueKind kind, CancellationToken cancellationToken)
    {
        var work = await queue.TryClaimAsync(kind, cancellationToken);
        if (work is null)
        {
            return false;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(options.WorkTimeout);
        try
        {
            if (kind == QueueKind.Outbox)
            {
                await events.DispatchAsync(work, deadline.Token);
            }
            else
            {
                var registration = jobs.GetHandler(work.ContractName, work.Version);
                await using var scope = scopeFactory.CreateAsyncScope();
                await registration.HandleAsync(scope.ServiceProvider, work.Message, deadline.Token);
            }

            deadline.Token.ThrowIfCancellationRequested();
            await queue.CompleteAsync(kind, work, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            var failure = exception.GetType().Name;
            logger.LogWarning("PayLink {QueueKind} work failed with {FailureType}.", kind, failure);
            await queue.FailAsync(kind, work, failure, cancellationToken);
        }

        return true;
    }
}
