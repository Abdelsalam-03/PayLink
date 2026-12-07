using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Events;
using PayLink.BuildingBlocks.Infrastructure.Jobs;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.BuildingBlocks.Infrastructure.Time;

namespace PayLink.BuildingBlocks.Infrastructure;

public static class InfrastructureRegistration
{
    public static IServiceCollection AddPayLinkInfrastructure(
        this IServiceCollection services,
        string? connectionString,
        Action<PayLinkInfrastructureOptions>? configure = null)
    {
        var options = new PayLinkInfrastructureOptions();
        configure?.Invoke(options);
        options.Validate();

        services.AddSingleton(options);
        services.AddSingleton(_ => new PostgresDatabase(connectionString));
        services.TryAddSingleton<IClock, SystemClock>();
        services.AddSingleton<ITransactionCoordinator, PostgresTransactionCoordinator>();
        services.AddSingleton<PostgresCommandFactory>();
        services.AddSingleton<MigrationRunner>();
        services.AddSingleton<DurableQueue>();
        services.AddSingleton<EventRegistry>();
        services.AddSingleton<IEventPublisher, OutboxPublisher>();
        services.AddSingleton<InProcessDispatcher>();
        services.AddSingleton<JobRegistry>();
        services.AddSingleton<IJobScheduler, PostgresJobScheduler>();
        services.AddSingleton<DurableWorkProcessor>();

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddHealthChecks().AddCheck<PostgresReadinessCheck>("postgresql",
                tags: ["ready"], timeout: TimeSpan.FromSeconds(5));
            if (options.ApplyMigrations || options.EnableWorkers)
            {
                services.AddHostedService<TechnicalWorker>();
            }
        }

        return services;
    }

    /// <summary>Registers an immutable SQL migration owned by a module.</summary>
    public static IServiceCollection AddPayLinkMigration(
        this IServiceCollection services,
        string owner,
        int version,
        string sql)
    {
        ValidateContract(owner, version);
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        return services.AddSingleton(new DatabaseMigration(owner, version, sql));
    }

    public static IServiceCollection AddPayLinkEventType<TEvent>(
        this IServiceCollection services, string eventType, int schemaVersion)
    {
        ValidateContract(eventType, schemaVersion);
        return services.AddSingleton(new EventTypeRegistration(eventType, schemaVersion, typeof(TEvent)));
    }

    public static IServiceCollection AddPayLinkEventHandler<TEvent, THandler>(
        this IServiceCollection services,
        string eventType,
        int schemaVersion,
        string consumerId)
        where THandler : class, IEventHandler<TEvent>
    {
        ValidateContract(eventType, schemaVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerId);
        services.TryAddScoped<THandler>();
        return services.AddSingleton(new EventSubscription(
            eventType,
            schemaVersion,
            typeof(TEvent),
            consumerId,
            (provider, json, transaction, ct) =>
            {
                var envelope = JsonSerializer.Deserialize<EventEnvelope<TEvent>>(json)
                    ?? throw new JsonException("The durable event envelope is missing.");
                return provider.GetRequiredService<THandler>().HandleAsync(envelope, transaction, ct);
            }));
    }

    public static IServiceCollection AddPayLinkJobHandler<TPayload, THandler>(
        this IServiceCollection services,
        string jobType,
        int schemaVersion)
        where THandler : class, IJobHandler<TPayload>
    {
        ValidateContract(jobType, schemaVersion);
        services.TryAddScoped<THandler>();
        return services.AddSingleton(new JobRegistration(
            jobType,
            schemaVersion,
            typeof(TPayload),
            (provider, json, ct) =>
            {
                var job = JsonSerializer.Deserialize<ScheduledJob<TPayload>>(json)
                    ?? throw new JsonException("The durable job envelope is missing.");
                return provider.GetRequiredService<THandler>().HandleAsync(job, ct);
            }));
    }

    private static void ValidateContract(string name, int version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
    }
}
