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
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;

namespace PayLink.Integration.Module.Tests;

internal sealed class IntegrationPostgresFactAttribute : FactAttribute
{
    public IntegrationPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES")))
        {
            Skip = "Set PAYLINK_TEST_POSTGRES to a disposable PostgreSQL 17 role with CREATEDB.";
        }
    }
}

public sealed class ExecutionClaimPostgresTests
{
    [IntegrationPostgresFact]
    public async Task Concurrent_workers_claim_once_and_only_the_fresh_claimant_sends()
    {
        await using var fixture = await ClaimFixture.CreateAsync();
        var request = Request();
        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => fixture.ClaimAsync(request)));

        var fresh = Assert.Single(claims, claim => claim.Status == ExecutionClaimStatus.NewlyAcquired);
        Assert.All(claims.Where(claim => claim.Status == ExecutionClaimStatus.PreviouslyClaimed),
            claim => Assert.Null(claim.Authorization));
        Assert.Equal(1, await fixture.CountAsync("integration.execution_claims"));
        Assert.Equal(0, fixture.Handler.Sends);

        var dispatch = await fixture.DispatchAsync(fresh, request);
        Assert.Equal(DispatchStatus.DefinitiveOutcome, dispatch.Status);
        Assert.Equal(BillerOutcome.Confirmed, dispatch.Evidence?.Outcome);
        Assert.Equal(request.PaymentReference, dispatch.Evidence?.PaymentReference);
        Assert.Equal(1, fixture.Handler.Sends);
        Assert.Equal(1, await fixture.CountAsync("integration.outcome_evidence"));
        Assert.Equal(1, await fixture.CountAsync("paylink_technical.outbox"));
        using var actor = JsonDocument.Parse(await fixture.ReadTextAsync(
            "SELECT actor::text FROM integration.execution_claims"));
        Assert.Equal(request.Actor.OriginalInitiator?.AccountId,
            actor.RootElement.GetProperty("OriginalInitiator").GetProperty("AccountId").GetGuid());
        using var outbox = JsonDocument.Parse(await fixture.ReadTextAsync(
            "SELECT message::text FROM paylink_technical.outbox"));
        Assert.Equal(request.Actor.CorrelationId,
            outbox.RootElement.GetProperty("Metadata").GetProperty("CorrelationId").GetString());
        var saved = await fixture.Integration.GetEvidenceAsync(
            new GetEvidenceQuery(dispatch.Evidence!.EvidenceId));
        Assert.Equal(dispatch.Evidence, saved.Value);

        var replay = await fixture.Api.DispatchClaimedPaymentAsync(
            new DispatchClaimedPaymentCommand(fresh.Authorization!, request));
        Assert.Equal(ErrorCode.InvalidTransition, replay.Error);
        Assert.Equal(1, fixture.Handler.Sends);
    }

    [IntegrationPostgresFact]
    public async Task Recovery_status_uses_the_claimed_amount_without_another_execution()
    {
        await using var fixture = await ClaimFixture.CreateAsync();
        var request = Request();
        var original = await fixture.ClaimAsync(request);
        fixture.Handler.FailTransport = true;
        var inconclusive = await fixture.DispatchAsync(original, request);
        Assert.Equal(DispatchStatus.Inconclusive, inconclusive.Status);

        var recovered = await fixture.ClaimAsync(request);
        Assert.Null(recovered.Authorization);
        fixture.Handler.FailTransport = false;
        var status = await fixture.Integration.QueryStatusAsync(new QueryStatusQuery(
            request.PaymentReference, request.Service, null, request.Actor.CorrelationId));

        Assert.True(status.IsSuccess);
        Assert.Equal(BillerOutcome.Confirmed, status.Value?.Outcome);
        Assert.True(status.Value?.IsAuthoritative);
        Assert.Equal(OutcomeSource.StatusQuery, status.Value?.Source);
        Assert.Equal(1, fixture.Handler.Sends);
        Assert.Equal(1, fixture.Handler.StatusQueries);
    }

    [IntegrationPostgresFact]
    public async Task Rolled_back_claim_cannot_send_and_a_later_worker_may_claim()
    {
        await using var fixture = await ClaimFixture.CreateAsync();
        var request = Request();
        var rolledBack = await fixture.Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var claim = await fixture.Api.ClaimExecutionAsync(request, transaction, ct);
            return TransactionDecision<ExecutionClaim>.Rollback(Assert.IsType<ExecutionClaim>(claim.Value));
        });
        var rejected = await fixture.Api.DispatchClaimedPaymentAsync(
            new DispatchClaimedPaymentCommand(rolledBack.Authorization!, request));

        Assert.Equal(ErrorCode.InvalidTransition, rejected.Error);
        Assert.Equal(0, fixture.Handler.Sends);
        Assert.Equal(0, await fixture.CountAsync("integration.execution_claims"));
        Assert.Equal(ExecutionClaimStatus.NewlyAcquired, (await fixture.ClaimAsync(request)).Status);
    }

    [IntegrationPostgresFact]
    public async Task Recovered_and_ambiguous_claims_only_allow_status_recovery()
    {
        await using var fixture = await ClaimFixture.CreateAsync();
        var request = Request();
        var original = await fixture.ClaimAsync(request);
        var recovered = await fixture.ClaimAsync(request);
        Assert.Equal(ExecutionClaimStatus.PreviouslyClaimed, recovered.Status);
        Assert.Null(recovered.Authorization);
        Assert.Equal(0, fixture.Handler.Sends);

        fixture.Handler.FailTransport = true;
        var first = await fixture.DispatchAsync(original, request);
        Assert.Equal(DispatchStatus.Inconclusive, first.Status);
        Assert.Equal(BillerOutcome.Unknown, first.Evidence?.Outcome);
        Assert.Equal(1, fixture.Handler.Sends);
        Assert.Equal(1, await fixture.CountAsync("integration.outcome_evidence"));

        fixture.Handler.FailTransport = false;
        var replay = await fixture.Api.DispatchClaimedPaymentAsync(
            new DispatchClaimedPaymentCommand(original.Authorization!, request));
        Assert.Equal(ErrorCode.InvalidTransition, replay.Error);
        Assert.Equal(1, fixture.Handler.Sends);
    }

    [IntegrationPostgresFact]
    public async Task Claim_is_bound_to_original_request_and_dispatch_waits_for_commit()
    {
        await using var fixture = await ClaimFixture.CreateAsync();
        var request = Request();
        var claim = await fixture.ClaimAsync(request);
        var changed = request with { Principal = new Money(351m) };
        var conflict = await fixture.Coordinator.ExecuteAsync(async (transaction, ct) =>
            TransactionDecision<Result<ExecutionClaim>>.Commit(
                await fixture.Api.ClaimExecutionAsync(changed, transaction, ct)));
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.Error);

        var rejected = await fixture.Api.DispatchClaimedPaymentAsync(
            new DispatchClaimedPaymentCommand(claim.Authorization!, changed));
        Assert.Equal(ErrorCode.InvalidTransition, rejected.Error);
        Assert.Equal(0, fixture.Handler.Sends);

        await fixture.DispatchAsync(claim, request);
        Assert.Equal(1, fixture.Handler.Sends);
    }

    private static ExecutionRequest Request()
    {
        var input = new BillInputValue(BillInputKind.String,
            JsonSerializer.SerializeToElement("0012345678"));
        return new ExecutionRequest("PL-P06-0001",
            new ServiceKey(Guid.Parse("315ec0c4-e35f-4930-814d-1072139e0370"),
                Guid.Parse("82c67674-80c6-41ae-bbfe-76d79896f4ca")),
            "EC-BILL-2047", new ValidatedInputs("1",
                ImmutableDictionary<string, BillInputValue>.Empty.Add("meterNumber", input)),
            new Money(350m), new ActorContext(null, ActorRole.System, "p06-correlation",
                new ActorIdentity(Guid.NewGuid(), ActorRole.Customer)),
            Guid.NewGuid());
    }

    private sealed class ClaimFixture(NpgsqlDataSource admin, string database, ServiceProvider services,
        AsyncServiceScope scope, CountingHandler handler) : IAsyncDisposable
    {
        internal CountingHandler Handler { get; } = handler;
        internal IBillerExecutionApi Api => scope.ServiceProvider.GetRequiredService<IBillerExecutionApi>();
        internal IBillerIntegrationApi Integration => scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>();
        internal ITransactionCoordinator Coordinator => services.GetRequiredService<ITransactionCoordinator>();

        internal static async Task<ClaimFixture> CreateAsync()
        {
            var settings = new NpgsqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES"))
            { Pooling = false };
            var admin = NpgsqlDataSource.Create(settings.ConnectionString);
            var database = $"paylink_execution_test_{Guid.NewGuid():N}";
            await using (var create = admin.CreateCommand($"CREATE DATABASE {database}"))
            {
                await create.ExecuteNonQueryAsync();
            }

            settings.Database = database;
            var handler = new CountingHandler();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["PayLink:Integration:Billers:electroco:BillerId"] =
                        "315ec0c4-e35f-4930-814d-1072139e0370",
                    ["PayLink:Integration:Billers:electroco:ServiceId"] =
                        "82c67674-80c6-41ae-bbfe-76d79896f4ca",
                    ["PayLink:Integration:Billers:electroco:BaseUrl"] = "http://electroco.test/"
                }).Build());
            services.AddPayLinkInfrastructure(settings.ConnectionString, options => options.EnableWorkers = false);
            services.AddPayLinkEventType<BillerOutcomeObservedV1>(nameof(BillerOutcomeObservedV1), 1);
            services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(() => handler));
            services.AddIntegrationModule();
            var provider = services.BuildServiceProvider(validateScopes: true);
            var worker = Assert.Single(provider.GetServices<IHostedService>().OfType<BackgroundService>());
            await worker.StartAsync(CancellationToken.None);
            await worker.ExecuteTask!;
            await worker.StopAsync(CancellationToken.None);
            return new ClaimFixture(admin, database, provider, provider.CreateAsyncScope(), handler);
        }

        internal Task<ExecutionClaim> ClaimAsync(ExecutionRequest request) => Coordinator.ExecuteAsync(
            async (transaction, ct) =>
            {
                var result = await Api.ClaimExecutionAsync(request, transaction, ct);
                Assert.True(result.IsSuccess, $"Claim failed: {result.Error}");
                return TransactionDecision<ExecutionClaim>.Commit(Assert.IsType<ExecutionClaim>(result.Value));
            });

        internal async Task<DispatchResult> DispatchAsync(ExecutionClaim claim, ExecutionRequest request)
        {
            var result = await Api.DispatchClaimedPaymentAsync(
                new DispatchClaimedPaymentCommand(claim.Authorization!, request));
            Assert.True(result.IsSuccess, $"Dispatch failed: {result.Error}");
            return Assert.IsType<DispatchResult>(result.Value);
        }

        internal Task<long> CountAsync(string table) => Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var factory = services.GetRequiredService<PostgresCommandFactory>();
            await using var command = factory.CreateCommand($"SELECT COUNT(*) FROM {table}", transaction);
            return TransactionDecision<long>.Commit((long)(await command.ExecuteScalarAsync(ct))!);
        });

        internal Task<string> ReadTextAsync(string sql) => Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var factory = services.GetRequiredService<PostgresCommandFactory>();
            await using var command = factory.CreateCommand(sql, transaction);
            return TransactionDecision<string>.Commit((string)(await command.ExecuteScalarAsync(ct))!);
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

    private sealed class CountingHandler : HttpMessageHandler
    {
        private int sends;
        private int statusQueries;
        internal int Sends => sends;
        internal int StatusQueries => statusQueries;
        internal bool FailTransport { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/v1/payments/PL-P06-0001", request.RequestUri?.AbsolutePath);
                Interlocked.Increment(ref statusQueries);
                return Task.FromResult(Paid());
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/payments", request.RequestUri?.AbsolutePath);
            Interlocked.Increment(ref sends);
            if (FailTransport)
            {
                throw new HttpRequestException("Controlled connection loss after send.");
            }

            return Task.FromResult(Paid());
        }

        private static HttpResponseMessage Paid() => new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                    """{"paymentRef":"PL-P06-0001","receiptRef":"EC-R-1","status":"PAID","amount":"350.00","currency":"EGP"}""",
                    Encoding.UTF8, "application/json")
        };
    }
}
