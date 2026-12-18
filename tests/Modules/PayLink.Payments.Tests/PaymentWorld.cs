using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Catalog.Contracts.DTOs;
using PayLink.Catalog.Contracts.Interfaces;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Contracts.Interfaces;
using PayLink.Fraud;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Payments.Application;
using PayLink.Payments.Contracts.Commands;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Contracts.Events;
using PayLink.Payments.Contracts.Interfaces;
using PayLink.Payments.Contracts.Queries;
using PayLink.Testing;
using PayLink.Testing.Fixtures;

namespace PayLink.Payments.Tests;

internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES")))
        {
            Skip = "Set PAYLINK_TEST_POSTGRES to a PostgreSQL connection with CREATEDB permission.";
        }
    }
}

/// <summary>Real Payments and Fraud on PostgreSQL; the other parts are contract fakes.</summary>
internal sealed class PaymentWorld : IAsyncDisposable
{
    private static readonly ServiceKey Service = new(Guid.NewGuid(), Guid.NewGuid());
    private readonly Lock gate = new();
    private readonly NpgsqlDataSource admin;
    private readonly string database;
    private ServiceProvider provider = null!;

    private PaymentWorld(NpgsqlDataSource admin, string database) => (this.admin, this.database) = (admin, database);

    public decimal Balance { get; set; } = 1000;
    public bool FailAudit { get; set; }
    public BillerOutcome? LiveOutcome { get; set; }
    public int Holds { get; private set; }
    public int Captures { get; private set; }
    public int Releases { get; private set; }
    public int Sends { get; private set; }
    public int StatusSchedules { get; private set; }
    public Guid Customer { get; } = Guid.NewGuid();

    public static async Task<PaymentWorld> CreateAsync()
    {
        var settings = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES"))
        { Pooling = false };
        var admin = NpgsqlDataSource.Create(settings.ConnectionString);
        var name = $"paylink_test_{Guid.NewGuid():N}";
        await using (var create = admin.CreateCommand($"CREATE DATABASE {name}"))
        {
            await create.ExecuteNonQueryAsync();
        }

        settings.Database = name;
        var world = new PaymentWorld(admin, name);
        world.provider = world.Build(settings.ConnectionString);
        var worker = (BackgroundService)world.provider.GetRequiredService<IHostedService>();
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!;
        return world;
    }

    public async Task<Result<PaymentResult>> ConfirmAsync(string key, decimal principal = 100)
    {
        await using var scope = provider.CreateAsyncScope();
        var meter = new BillInputValue(BillInputKind.Decimal, JsonSerializer.SerializeToElement(principal));
        var inputs = new ValidatedInputs("1", ImmutableDictionary<string, BillInputValue>.Empty.Add("amount", meter));
        var quote = new PaymentQuote(Service, "01000000000", inputs, null, new Money(principal), new Money(2),
            new Money(principal + 2), 1, 1, DateTimeOffset.UtcNow, null);
        return await scope.ServiceProvider.GetRequiredService<IPaymentsApi>().ConfirmPaymentAsync(new ConfirmRequest(
            new ActorContext(Customer, ActorRole.Customer, "test"), Service, inputs,
            new Beneficiary(null, "01000000000", new BillInputs("1", inputs.Fields)), quote, new OperationKey(key)));
    }

    public async Task<PaymentSnapshot> GetAsync(string reference)
    {
        await using var scope = provider.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IPaymentsApi>().GetPaymentAsync(
            new GetPaymentQuery(new ActorContext(Customer, ActorRole.Customer, "test"), reference));
        return result.Value!;
    }

    public async Task DispatchAsync(string reference)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PaymentDispatcher>().HandleAsync(
            new ScheduledJob<DispatchPaymentV1>($"job:{reference}", "payments.dispatch", 1, DateTimeOffset.UtcNow,
                new DispatchPaymentV1(reference), new ActorContext(null, ActorRole.System, "test"), 10,
                TimeSpan.FromSeconds(1)));
    }

    public async Task ObserveAsync(string reference, BillerOutcome outcome)
    {
        await using var scope = provider.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<BillerOutcomeHandler>();
        var evidence = Evidence(reference, outcome);
        await scope.ServiceProvider.GetRequiredService<ITransactionCoordinator>().ExecuteAsync(async (tx, ct) =>
        {
            await handler.HandleAsync(new EventEnvelope<BillerOutcomeObservedV1>(
                new EventMetadata(Guid.NewGuid(), nameof(BillerOutcomeObservedV1), 1, DateTimeOffset.UtcNow,
                    "test", "test"), new BillerOutcomeObservedV1(evidence)), tx, ct);
            return TransactionDecision<bool>.Commit(true);
        });
    }

    private static OutcomeEvidence Evidence(string reference, BillerOutcome outcome) => new(Guid.NewGuid(), reference,
        Service, outcome, outcome is BillerOutcome.Confirmed or BillerOutcome.Refused, OutcomeSource.Callback,
        DateTimeOffset.UtcNow, null, null, null, "test");

    private static Result<T> Ok<T>(T value) => Result<T>.Success(value, "test");

    private T Count<T>(Action change, T value)
    {
        lock (gate)
        {
            change();
        }

        return value;
    }

    private ServiceProvider Build(string connectionString)
    {
        var accounts = new ContractFake<IAccountsApi>();
        accounts.Respond(a => a.GetAccountAsync(default!, default, default), Task.FromResult(Ok(new AccountSnapshot(
            Customer, ActorRole.Customer, true, VerificationLevel.Basic, true, null, null, null, 1))).Result);

        var walletId = Guid.NewGuid();
        WalletSnapshot Wallet() => new(walletId, Customer, new Money(Balance), new Money(0), 1);
        var wallet = new ContractFake<IWalletApi>();
        wallet.Handle(a => a.GetWalletBalanceAsync(default!, default, default), _ => Task.FromResult(Ok(Wallet())));
        wallet.Handle(a => a.ReserveFundsAsync(default!, default!, default), call =>
        {
            var total = call.Argument<PayLink.AccountsWallet.Contracts.Commands.HoldRequest>(0).Total.Amount;
            lock (gate)
            {
                if (Balance < total)
                {
                    return Task.FromResult(Result<HoldResult>.Failure(ErrorCode.InsufficientFunds, "test"));
                }

                Balance -= total;
                Holds++;
                return Task.FromResult(Ok(new HoldResult(Guid.NewGuid(), new Money(total), Wallet())));
            }
        });
        var movement = Ok(new MovementResult(new OperationKey("m"), Guid.NewGuid(), []));
        wallet.Handle(a => a.CaptureFundsAsync(default!, default!, default),
            _ => Task.FromResult(Count(() => Captures++, movement)));
        wallet.Handle(a => a.ReleaseFundsAsync(default!, default!, default),
            _ => Task.FromResult(Count(() => Releases++, movement)));

        var audit = new ContractFake<IAuditApi>();
        audit.Handle(a => a.AppendSecurityOrLifecycleAsync(default!, default, default), _ => Task.FromResult(FailAudit
            ? Result<AuditId>.Failure(ErrorCode.TransientInfrastructureError, "test")
            : Ok(new AuditId(Guid.NewGuid()))));

        var descriptor = new PayLink.Catalog.Contracts.DTOs.ServiceDescriptor(
            Service, "Biller", "Top-up", true, true, new Money(5), new Money(10000), "1", 1);
        var catalog = new ContractFake<IBillerCatalogApi>();
        catalog.Respond(a => a.GetServiceAsync(default!, default, default), Ok(descriptor));
        catalog.Handle(a => a.ValidateInputsAsync(default!, default), call =>
        {
            var inputs = call.Argument<PayLink.Catalog.Contracts.Queries.ValidateInputsQuery>(0).Inputs;
            return Task.FromResult(Ok(new InputValidationResult(
                new ValidatedInputs(inputs.SchemaVersion, inputs.Fields), [])));
        });

        var integration = new ContractFake<IBillerIntegrationApi>();
        integration.Respond(a => a.GetAvailabilityAsync(default!, default),
            Ok(new Availability(BillerAvailabilityStatus.Available, DateTimeOffset.UtcNow)));
        integration.Respond(a => a.GetCapabilitiesAsync(default!, default),
            Ok(new IntegrationCapabilities(true, false, true, BillerCallbackMode.None)));

        var fees = new ContractFake<IFeesApi>();
        fees.Handle(a => a.CalculateQuoteAsync(default!, default, default), call =>
        {
            var principal = call.Argument<PayLink.Fees.Contracts.Queries.CalculateQuoteQuery>(0).Principal;
            return Task.FromResult(Ok(new PricingQuote(principal, new Money(2), new Money(principal.Amount + 2), null,
                null, Guid.NewGuid(), 1, null, null, 1, DateTimeOffset.UtcNow)));
        });

        var execution = new ContractFake<IBillerExecutionApi>();
        execution.Handle(a => a.ClaimExecutionAsync(default!, default!, default), call => Task.FromResult(Ok(
            ContractFixtures.NewlyAcquiredClaim(Guid.NewGuid(),
                call.Argument<PayLink.Integration.Contracts.Commands.ExecutionRequest>(0).PaymentReference))));
        execution.Handle(a => a.DispatchClaimedPaymentAsync(default!, default), call =>
        {
            var command = call.Argument<PayLink.Integration.Contracts.Commands.DispatchClaimedPaymentCommand>(0);
            var result = LiveOutcome is { } outcome
                ? new DispatchResult(command.Authorization.ClaimId, DispatchStatus.DefinitiveOutcome,
                    Evidence(command.Request.PaymentReference, outcome))
                : new DispatchResult(command.Authorization.ClaimId, DispatchStatus.Inconclusive, null);
            return Task.FromResult(Count(() => Sends++, Ok(result)));
        });
        execution.Handle(a => a.ScheduleStatusQueriesAsync(default!, default!, default), _ => Task.FromResult(
            Count(() => StatusSchedules++, Ok(new ScheduleAck("p", DateTimeOffset.UtcNow, false)))));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPayLinkInfrastructure(connectionString, options =>
        {
            options.ApplyMigrations = true;
            options.EnableWorkers = false;
        });
        services.AddSingleton(accounts.Api).AddSingleton(wallet.Api).AddSingleton(audit.Api).AddSingleton(catalog.Api)
            .AddSingleton(integration.Api).AddSingleton(execution.Api).AddSingleton(fees.Api)
            .AddSingleton(new ContractFake<ICommissionsApi>().Api);
        services.AddFraudModule().AddPaymentsModule();
        services
            .AddPayLinkEventType<BillerOutcomeObservedV1>(nameof(BillerOutcomeObservedV1), 1)
            .AddPayLinkEventType<PaymentHeldV1>(nameof(PaymentHeldV1), 1)
            .AddPayLinkEventType<PaymentUnknownV1>(nameof(PaymentUnknownV1), 1)
            .AddPayLinkEventType<PaymentOutcomeV1>(nameof(PaymentOutcomeV1), 1);
        return services.BuildServiceProvider(true);
    }

    public async ValueTask DisposeAsync()
    {
        await provider.DisposeAsync();
        await using (var drop = admin.CreateCommand($"DROP DATABASE {database} WITH (FORCE)"))
        {
            await drop.ExecuteNonQueryAsync();
        }

        await admin.DisposeAsync();
    }
}
