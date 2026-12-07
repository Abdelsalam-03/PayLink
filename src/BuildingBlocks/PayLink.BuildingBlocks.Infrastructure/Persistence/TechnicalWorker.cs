using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PayLink.BuildingBlocks.Infrastructure.Persistence;

internal sealed class TechnicalWorker(
    MigrationRunner migrations,
    DurableWorkProcessor processor,
    PayLinkInfrastructureOptions options,
    ILogger<TechnicalWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.ApplyMigrations)
        {
            await RunMigrationsAsync(stoppingToken);
        }

        if (options.EnableWorkers)
        {
            await Task.WhenAll(
                RunQueueAsync(QueueKind.Outbox, stoppingToken),
                RunQueueAsync(QueueKind.Jobs, stoppingToken));
        }
    }

    private async Task RunMigrationsAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await migrations.ApplyAsync(stoppingToken);
                return;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("PayLink migrations could not run ({FailureType}).", exception.GetType().Name);
            }

            await Task.Delay(options.PollInterval, stoppingToken);
        }
    }

    private async Task RunQueueAsync(QueueKind kind, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await processor.ProcessOneAsync(kind, stoppingToken))
                {
                    continue;
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("PayLink {QueueKind} processing could not make progress ({FailureType}).",
                    kind, exception.GetType().Name);
            }

            await Task.Delay(options.PollInterval, stoppingToken);
        }
    }
}
