using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Integration.Application;
using PayLink.Integration.Contracts;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Jobs;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class RecoveryTimelineTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly ServiceKey ElectroService = new(
        Guid.Parse("f0c31529-c13b-4147-b682-70b543010001"),
        Guid.Parse("f0c31529-c13b-4147-b682-70b543010002"));
    private static readonly ServiceKey TopUpService = new(
        Guid.Parse("f0c31529-c13b-4147-b682-70b543010003"),
        Guid.Parse("f0c31529-c13b-4147-b682-70b543010004"));

    [Fact]
    public void Unknown_slots_are_stable_at_one_five_and_fifteen_minutes()
    {
        Assert.Equal(Start.AddMinutes(1), RecoverySchedule.StatusDue(Start, 1));
        Assert.Equal(Start.AddMinutes(5), RecoverySchedule.StatusDue(Start, 2));
        Assert.Equal(Start.AddMinutes(15), RecoverySchedule.StatusDue(Start, 3));
        Assert.Equal(RecoverySchedule.StatusKey("PL-REC-1", Start, 2),
            RecoverySchedule.StatusKey("PL-REC-1", Start, 2));
        Assert.NotEqual(RecoverySchedule.StatusKey("PL-REC-1", Start, 2),
            RecoverySchedule.StatusKey("PL-REC-1", Start, 3));
    }

    [Fact]
    public void Topup_confirmation_deadline_has_separate_ten_minute_default_and_override()
    {
        var settings = new Dictionary<string, string?>
        {
            ["PayLink:Integration:Billers:topupnet:BillerId"] = TopUpService.BillerId.ToString(),
            ["PayLink:Integration:Billers:topupnet:ServiceId"] = TopUpService.ServiceId.ToString(),
            ["PayLink:Integration:Billers:topupnet:BaseUrl"] = "http://topupnet.test/",
            ["PayLink:Integration:Billers:topupnet:CallbackSecret"] = "local-test-only"
        };
        var defaults = TopUpNetConfiguration.Read(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        Assert.Equal(TimeSpan.FromMinutes(10), defaults.ConfirmationDeadline);
        Assert.Equal(TimeSpan.FromSeconds(10), defaults.Timeout);
        settings["PayLink:Integration:Billers:topupnet:ConfirmationDeadlineMilliseconds"] = "90000";
        var custom = TopUpNetConfiguration.Read(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        Assert.Equal(TimeSpan.FromSeconds(90), custom.ConfirmationDeadline);
        Assert.Equal(TimeSpan.FromSeconds(10), custom.Timeout);
    }

    [IntegrationPostgresFact]
    public async Task Ambiguous_send_schedules_three_slots_and_never_resends_execution()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = Request("PL-REC-ELECTRO", ElectroService);
        var dispatch = await fixture.DispatchAsync(request);
        Assert.Equal(DispatchStatus.Inconclusive, dispatch.Status);
        Assert.Equal(BillerOutcome.Unknown, dispatch.Evidence?.Outcome);
        Assert.Equal(1, fixture.Wire.ExecutionSends);

        var unknownSince = fixture.Clock.UtcNow;
        var schedule = await fixture.ScheduleAsync(request, unknownSince);
        Assert.True(schedule.IsSuccess);
        Assert.False(schedule.Value?.AlreadyScheduled);
        Assert.Equal(3, await fixture.CountAsync("paylink_technical.jobs"));
        Assert.True((await fixture.ScheduleAsync(request, unknownSince)).Value?.AlreadyScheduled);
        Assert.Equal(3, await fixture.CountAsync("paylink_technical.jobs"));

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        await fixture.RunStatusAsync(request, unknownSince, 1);
        await fixture.RunStatusAsync(request, unknownSince, 1); // duplicate/stale delivery
        Assert.Equal(1, fixture.Wire.StatusQueries);
        fixture.Clock.Advance(TimeSpan.FromMinutes(4));
        await fixture.RunStatusAsync(request, unknownSince, 2);
        fixture.Clock.Advance(TimeSpan.FromMinutes(10));
        await fixture.RunStatusAsync(request, unknownSince, 3);
        await fixture.RunStatusAsync(request, unknownSince, 3);

        Assert.Equal(1, fixture.Wire.ExecutionSends);
        Assert.Equal(3, fixture.Wire.StatusQueries);
        Assert.Equal(3, await fixture.CountAsync("integration.status_attempts"));
        Assert.Equal(4, await fixture.CountAsync("integration.outcome_evidence"));
        Assert.Equal(4, await fixture.CountAsync("paylink_technical.outbox"));
        Assert.Equal("false", await fixture.TextAsync("""
            SELECT active::text FROM integration.recovery_episodes
            WHERE payment_reference = 'PL-REC-ELECTRO'
            """));

        var history = fixture.Integration;
        var first = await history.GetBillerHistoryAsync(new GetBillerHistoryQuery(
            request.PaymentReference, new PageRequest(2)));
        Assert.True(first.IsSuccess);
        Assert.Equal(2, first.Value?.Items.Length);
        Assert.NotNull(first.Value?.NextCursor);
        var second = await history.GetBillerHistoryAsync(new GetBillerHistoryQuery(
            request.PaymentReference, new PageRequest(2, first.Value!.NextCursor)));
        Assert.Equal(2, second.Value?.Items.Length);
        Assert.Null(second.Value?.NextCursor);
        Assert.Equal(4, first.Value!.Items.Concat(second.Value!.Items)
            .Select(item => item.EvidenceId).Distinct().Count());
    }

    [IntegrationPostgresFact]
    public async Task Rolled_back_schedule_has_no_jobs_or_episode()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = Request("PL-REC-ROLLBACK", ElectroService);
        await fixture.DispatchAsync(request);
        await fixture.Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var result = await fixture.Api.ScheduleStatusQueriesAsync(
                new ScheduleStatusQueriesCommand(request.PaymentReference, request.Service,
                    fixture.Clock.UtcNow, request.Actor), transaction, ct);
            Assert.True(result.IsSuccess);
            return TransactionDecision<bool>.Rollback(true);
        });
        Assert.Equal(0, await fixture.CountAsync("paylink_technical.jobs"));
        Assert.Equal(0, await fixture.CountAsync("integration.recovery_episodes"));
    }

    [IntegrationPostgresFact]
    public async Task Status_jobs_cannot_be_scheduled_before_an_ambiguous_send()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = Request("PL-REC-NOT-SENT", ElectroService);
        var claim = await fixture.Coordinator.ExecuteAsync(async (transaction, ct) =>
            TransactionDecision<Result<ExecutionClaim>>.Commit(await fixture.Api.ClaimExecutionAsync(
                request, transaction, ct)));
        Assert.Equal(ExecutionClaimStatus.NewlyAcquired, claim.Value?.Status);
        var schedule = await fixture.ScheduleAsync(request, fixture.Clock.UtcNow);
        Assert.Equal(ErrorCode.InvalidTransition, schedule.Error);
        Assert.Equal(0, fixture.Wire.ExecutionSends);
        Assert.Equal(0, fixture.Wire.StatusQueries);
        Assert.Equal(0, await fixture.CountAsync("paylink_technical.jobs"));
    }

    [IntegrationPostgresFact]
    public async Task Accepted_topup_has_separate_deadline_then_Unknown_can_schedule_status()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = Request("PL-REC-TOPUP", TopUpService);
        var dispatch = await fixture.DispatchAsync(request);
        Assert.Equal(DispatchStatus.AcceptedPendingConfirmation, dispatch.Status);
        Assert.Equal(1, fixture.Wire.TopUpSends);
        Assert.Equal(1, await fixture.CountAsync("paylink_technical.jobs"));
        Assert.Equal(Start.AddMinutes(10), await fixture.JobDueAsync(RecoverySchedule.ConfirmationKey(request.PaymentReference)));

        fixture.Clock.Advance(TimeSpan.FromMinutes(10));
        await fixture.RunDeadlineAsync(request);
        await fixture.RunDeadlineAsync(request);
        Assert.Equal(1, await fixture.CountAsync("integration.confirmation_deadline_observations"));
        Assert.Equal(2, await fixture.CountAsync("integration.outcome_evidence"));
        Assert.Equal(2, await fixture.CountAsync("paylink_technical.outbox"));
        Assert.Equal(1, fixture.Wire.TopUpSends);
        var schedule = await fixture.ScheduleAsync(request, fixture.Clock.UtcNow);
        Assert.True(schedule.IsSuccess);
        Assert.Equal(4, await fixture.CountAsync("paylink_technical.jobs"));
    }

    [IntegrationPostgresFact]
    public async Task Final_callback_before_deadline_makes_deadline_job_stale()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = Request("PL-REC-TOPUP", TopUpService);
        await fixture.DispatchAsync(request);
        var callback = fixture.Scope.ServiceProvider.GetRequiredService<ICallbackAcceptance>();
        Assert.Equal(CallbackDecision.Accepted, await callback.AcceptCallbackAsync(new TopUpNetCallback(
            "TU-EVT-REC", request.PaymentReference, "TU-TX-REC", BillerOutcome.Confirmed,
            request.Principal, null, "test-body-hash")));
        fixture.Clock.Advance(TimeSpan.FromMinutes(10));
        await fixture.RunDeadlineAsync(request);
        Assert.Equal(0, await fixture.CountAsync("integration.confirmation_deadline_observations"));
        Assert.Equal(2, await fixture.CountAsync("integration.outcome_evidence"));
        Assert.Equal(2, await fixture.CountAsync("paylink_technical.outbox"));
    }

    [IntegrationPostgresFact]
    public async Task Final_callback_after_Unknown_stops_all_status_jobs()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = Request("PL-REC-TOPUP", TopUpService);
        await fixture.DispatchAsync(request);
        fixture.Clock.Advance(TimeSpan.FromMinutes(10));
        await fixture.RunDeadlineAsync(request);
        var unknownSince = fixture.Clock.UtcNow;
        Assert.True((await fixture.ScheduleAsync(request, unknownSince)).IsSuccess);
        var callback = fixture.Scope.ServiceProvider.GetRequiredService<ICallbackAcceptance>();
        Assert.Equal(CallbackDecision.Accepted, await callback.AcceptCallbackAsync(new TopUpNetCallback(
            "TU-EVT-REC-LATE", request.PaymentReference, "TU-TX-REC", BillerOutcome.Confirmed,
            request.Principal, null, "late-test-body-hash")));

        fixture.Clock.Advance(TimeSpan.FromMinutes(15));
        for (var slot = 1; slot <= 3; slot++)
        {
            await fixture.RunStatusAsync(request, unknownSince, slot);
        }

        Assert.Equal(1, fixture.Wire.TopUpSends);
        Assert.Equal(0, fixture.Wire.StatusQueries);
        Assert.Equal(0, await fixture.CountAsync("integration.status_attempts"));
        Assert.Equal(3, await fixture.CountAsync("integration.outcome_evidence"));
        Assert.Equal(3, await fixture.CountAsync("paylink_technical.outbox"));
    }

    private static ExecutionRequest Request(string reference, ServiceKey service)
    {
        var field = service == ElectroService ? "meterNumber" : "mobile";
        var inputs = new ValidatedInputs("1", ImmutableDictionary<string, BillInputValue>.Empty
            .Add(field, new BillInputValue(BillInputKind.String, JsonSerializer.SerializeToElement("01000000000"))));
        return new ExecutionRequest(reference, service, service == ElectroService ? "EC-BILL-REC" : "TU-Q-REC",
            inputs, new Money(service == ElectroService ? 350m : 100m),
            new ActorContext(null, ActorRole.System, "original-recovery-correlation",
                new ActorIdentity(Guid.NewGuid(), ActorRole.Customer)), Guid.NewGuid());
    }

    private sealed class Fixture(NpgsqlDataSource admin, string database, ServiceProvider services,
        AsyncServiceScope scope, MutableClock clock, RecoveryWire wire) : IAsyncDisposable
    {
        internal AsyncServiceScope Scope => scope;
        internal MutableClock Clock => clock;
        internal RecoveryWire Wire => wire;
        internal IBillerExecutionApi Api => scope.ServiceProvider.GetRequiredService<IBillerExecutionApi>();
        internal IBillerIntegrationApi Integration => scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>();
        internal ITransactionCoordinator Coordinator => services.GetRequiredService<ITransactionCoordinator>();

        internal static async Task<Fixture> CreateAsync()
        {
            var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES"))
            { Pooling = false };
            var admin = NpgsqlDataSource.Create(settings.ConnectionString);
            var database = $"paylink_recovery_test_{Guid.NewGuid():N}";
            await using (var create = admin.CreateCommand($"CREATE DATABASE {database}"))
            {
                await create.ExecuteNonQueryAsync();
            }

            settings.Database = database;
            var clock = new MutableClock(Start);
            var wire = new RecoveryWire();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IClock>(clock);
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["PayLink:Integration:Billers:electroco:BillerId"] = ElectroService.BillerId.ToString(),
                    ["PayLink:Integration:Billers:electroco:ServiceId"] = ElectroService.ServiceId.ToString(),
                    ["PayLink:Integration:Billers:electroco:BaseUrl"] = "http://electroco.test/",
                    ["PayLink:Integration:Billers:topupnet:BillerId"] = TopUpService.BillerId.ToString(),
                    ["PayLink:Integration:Billers:topupnet:ServiceId"] = TopUpService.ServiceId.ToString(),
                    ["PayLink:Integration:Billers:topupnet:BaseUrl"] = "http://topupnet.test/",
                    ["PayLink:Integration:Billers:topupnet:CallbackSecret"] = "local-recovery-test-only"
                }).Build());
            services.AddPayLinkInfrastructure(settings.ConnectionString, options => options.EnableWorkers = false);
            services.AddPayLinkEventType<BillerOutcomeObservedV1>(nameof(BillerOutcomeObservedV1), 1);
            services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => wire));
            services.AddIntegrationModule();
            var provider = services.BuildServiceProvider(validateScopes: true);
            var worker = Assert.Single(provider.GetServices<IHostedService>().OfType<BackgroundService>());
            await worker.StartAsync(CancellationToken.None);
            await worker.ExecuteTask!;
            await worker.StopAsync(CancellationToken.None);
            return new Fixture(admin, database, provider, provider.CreateAsyncScope(), clock, wire);
        }

        internal async Task<DispatchResult> DispatchAsync(ExecutionRequest request)
        {
            var claim = await Coordinator.ExecuteAsync(async (transaction, ct) =>
            {
                var result = await Api.ClaimExecutionAsync(request, transaction, ct);
                Assert.True(result.IsSuccess);
                return TransactionDecision<ExecutionClaim>.Commit(Assert.IsType<ExecutionClaim>(result.Value));
            });
            var result = await Api.DispatchClaimedPaymentAsync(new DispatchClaimedPaymentCommand(
                claim.Authorization!, request));
            Assert.True(result.IsSuccess);
            return Assert.IsType<DispatchResult>(result.Value);
        }

        internal Task<Result<ScheduleAck>> ScheduleAsync(ExecutionRequest request, DateTimeOffset since) =>
            Coordinator.ExecuteAsync(async (transaction, ct) =>
                TransactionDecision<Result<ScheduleAck>>.Commit(await Api.ScheduleStatusQueriesAsync(
                    new ScheduleStatusQueriesCommand(request.PaymentReference, request.Service, since, request.Actor),
                    transaction, ct)));

        internal Task RunStatusAsync(ExecutionRequest request, DateTimeOffset since, int slot) =>
            scope.ServiceProvider.GetRequiredService<StatusCheckJobHandler>().HandleAsync(
                new ScheduledJob<StatusCheckDueV1>(RecoverySchedule.StatusKey(request.PaymentReference, since, slot),
                    nameof(StatusCheckDueV1), 1, RecoverySchedule.StatusDue(since, slot),
                    new StatusCheckDueV1(request.PaymentReference, request.Service, since, slot),
                    request.Actor, 3, TimeSpan.FromSeconds(10)));

        internal Task RunDeadlineAsync(ExecutionRequest request) =>
            scope.ServiceProvider.GetRequiredService<ConfirmationDeadlineJobHandler>().HandleAsync(
                new ScheduledJob<ConfirmationDeadlineDueV1>(RecoverySchedule.ConfirmationKey(request.PaymentReference),
                    nameof(ConfirmationDeadlineDueV1), 1, Start.AddMinutes(10),
                    new ConfirmationDeadlineDueV1(request.PaymentReference, request.Service),
                    request.Actor, 3, TimeSpan.FromSeconds(10)));

        internal Task<long> CountAsync(string table) => Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            await using var command = services.GetRequiredService<PostgresCommandFactory>()
                .CreateCommand($"SELECT COUNT(*) FROM {table}", transaction);
            return TransactionDecision<long>.Commit((long)(await command.ExecuteScalarAsync(ct))!);
        });

        internal Task<string> TextAsync(string sql) => Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            await using var command = services.GetRequiredService<PostgresCommandFactory>()
                .CreateCommand(sql, transaction);
            return TransactionDecision<string>.Commit((string)(await command.ExecuteScalarAsync(ct))!);
        });

        internal Task<DateTimeOffset> JobDueAsync(string key) => Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            await using var command = services.GetRequiredService<PostgresCommandFactory>()
                .CreateCommand("SELECT available_at FROM paylink_technical.jobs WHERE item_key = @key", transaction);
            command.Parameters.AddWithValue("key", key);
            var due = (DateTime)(await command.ExecuteScalarAsync(ct))!;
            return TransactionDecision<DateTimeOffset>.Commit(new DateTimeOffset(
                DateTime.SpecifyKind(due, DateTimeKind.Utc)));
        });

        public async ValueTask DisposeAsync()
        {
            await scope.DisposeAsync();
            await services.DisposeAsync();
            await using var drop = admin.CreateCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
            await drop.ExecuteNonQueryAsync();
            await admin.DisposeAsync();
        }
    }

    private sealed class MutableClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; private set; } = now;
        internal void Advance(TimeSpan duration) => UtcNow += duration;
    }

    private sealed class RecoveryWire : HttpMessageHandler
    {
        private int executionSends;
        private int topUpSends;
        private int statusQueries;
        internal int ExecutionSends => executionSends;
        internal int TopUpSends => topUpSends;
        internal int StatusQueries => statusQueries;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host == "topupnet.test")
            {
                Assert.Equal("/v1/topups", request.RequestUri.AbsolutePath);
                Interlocked.Increment(ref topUpSends);
                return Task.FromResult(Json(HttpStatusCode.Accepted,
                    """{"clientRef":"PL-REC-TOPUP","providerRef":"TU-TX-REC","status":"accepted","amount":"100.00","currency":"EGP"}"""));
            }

            if (request.Method == HttpMethod.Post)
            {
                Interlocked.Increment(ref executionSends);
                return Task.FromResult(Json(HttpStatusCode.GatewayTimeout, "{}"));
            }

            var count = Interlocked.Increment(ref statusQueries);
            return Task.FromResult(count < 3
                ? Json(HttpStatusCode.NotFound,
                    """{"paymentRef":"PL-REC-ELECTRO","status":"NOT_FOUND"}""")
                : Json(HttpStatusCode.OK,
                    """{"paymentRef":"PL-REC-ELECTRO","receiptRef":"EC-R-REC","status":"PAID","amount":"350.00","currency":"EGP"}"""));
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }
}
