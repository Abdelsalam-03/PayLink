using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;

namespace PayLink.Integration.Module.Tests;

public sealed class TopUpNetCallbackPostgresTests
{
    private static readonly ServiceKey Service = new(
        Guid.Parse("1fd452cc-672b-48af-a82b-e362ffb4bb01"),
        Guid.Parse("947dcedd-9a54-4a77-bf59-d5814beb62de"));
    private const string Secret = "local-test-secret-for-topupnet-only";
    private const string Reference = "PL-TU-CALLBACK-1";

    [IntegrationPostgresFact]
    public async Task Two_concurrent_valid_deliveries_create_one_logical_outcome()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StartPaymentAsync();
        var body = Body("TU-EVT-1", "success", "100.00", "TU-TX-1");

        var responses = await Task.WhenAll(fixture.SendAsync(body), fixture.SendAsync(body));

        Assert.All(responses, status => Assert.Equal(HttpStatusCode.NoContent, status));
        Assert.Equal(1, await fixture.CountAsync("integration.callback_receipts"));
        Assert.Equal(2, await fixture.CountAsync("integration.outcome_evidence")); // accepted + one final callback
        Assert.Equal(2, await fixture.CountAsync("paylink_technical.outbox"));
        using var saved = JsonDocument.Parse(await fixture.ReadTextAsync("""
            SELECT observation::text FROM integration.outcome_evidence
            WHERE observation->>'Source' = '1'
            """));
        Assert.Equal(Reference, saved.RootElement.GetProperty("PaymentReference").GetString());
        Assert.Equal("original-topup-correlation", saved.RootElement.GetProperty("CorrelationId").GetString());
    }

    [IntegrationPostgresFact]
    public async Task Invalid_and_mismatched_callbacks_cannot_create_evidence()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StartPaymentAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.SendAsync(
            Body("TU-EVT-2", "success", "100.00", "TU-TX-1"), validSignature: false));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await fixture.SendAsync(
            Body("TU-EVT-2", "success", "99.00", "TU-TX-1")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await fixture.SendAsync(
            Body("TU-EVT-2", "success", "100.00", "TU-TX-WRONG")));
        Assert.Equal(HttpStatusCode.BadRequest, await fixture.SendAsync("{invalid json"));
        Assert.Equal(0, await fixture.CountAsync("integration.callback_receipts"));
        Assert.Equal(1, await fixture.CountAsync("integration.outcome_evidence"));
        Assert.Equal(1, await fixture.CountAsync("paylink_technical.outbox"));

        Assert.Equal(HttpStatusCode.NoContent, await fixture.SendAsync(
            Body("TU-EVT-2", "success", "100.00", "TU-TX-1")));
        Assert.Equal(HttpStatusCode.Conflict, await fixture.SendAsync(
            Body("TU-EVT-2", "failed", "100.00", "TU-TX-1")));
        Assert.Equal(1, await fixture.CountAsync("integration.callback_receipts"));
        Assert.Equal(2, await fixture.CountAsync("paylink_technical.outbox"));
    }

    [IntegrationPostgresFact]
    public async Task Failure_before_commit_rolls_back_receipt_evidence_and_event_then_retry_succeeds()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StartPaymentAsync();
        await fixture.ExecuteSqlAsync("""
            CREATE FUNCTION integration.fail_callback_outbox() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'controlled outbox failure'; END $$;
            CREATE TRIGGER fail_callback_outbox BEFORE INSERT ON paylink_technical.outbox
            FOR EACH ROW EXECUTE FUNCTION integration.fail_callback_outbox();
            """);
        var body = Body("TU-EVT-3", "failed", "100.00", "TU-TX-1");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await fixture.SendAsync(body));
        Assert.Equal(0, await fixture.CountAsync("integration.callback_receipts"));
        Assert.Equal(1, await fixture.CountAsync("integration.outcome_evidence"));
        Assert.Equal(1, await fixture.CountAsync("paylink_technical.outbox"));

        await fixture.ExecuteSqlAsync("DROP TRIGGER fail_callback_outbox ON paylink_technical.outbox");
        Assert.Equal(HttpStatusCode.NoContent, await fixture.SendAsync(body));
        Assert.Equal(1, await fixture.CountAsync("integration.callback_receipts"));
        Assert.Equal(2, await fixture.CountAsync("integration.outcome_evidence"));
        Assert.Equal(2, await fixture.CountAsync("paylink_technical.outbox"));
    }

    private static string Body(string eventId, string status, string amount, string providerRef) =>
        JsonSerializer.Serialize(new
        {
            eventId,
            clientRef = Reference,
            providerRef,
            status,
            amount,
            currency = "EGP",
            failureCode = status == "failed" ? "FINAL_NO_TOPUP" : null
        });

    private sealed class Fixture(NpgsqlDataSource admin, string database, WebApplication app,
        AsyncServiceScope scope, HttpClient client) : IAsyncDisposable
    {
        private readonly ITransactionCoordinator coordinator = app.Services.GetRequiredService<ITransactionCoordinator>();

        internal static async Task<Fixture> CreateAsync()
        {
            var settings = new NpgsqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES"))
            { Pooling = false };
            var admin = NpgsqlDataSource.Create(settings.ConnectionString);
            var database = $"paylink_topup_test_{Guid.NewGuid():N}";
            await using (var command = admin.CreateCommand($"CREATE DATABASE {database}"))
            {
                await command.ExecuteNonQueryAsync();
            }

            settings.Database = database;
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PayLink:Integration:Billers:topupnet:BillerId"] = Service.BillerId.ToString(),
                ["PayLink:Integration:Billers:topupnet:ServiceId"] = Service.ServiceId.ToString(),
                ["PayLink:Integration:Billers:topupnet:BaseUrl"] = "http://topupnet.test/",
                ["PayLink:Integration:Billers:topupnet:CallbackSecret"] = Secret
            });
            builder.Services.AddPayLinkInfrastructure(settings.ConnectionString,
                options => options.EnableWorkers = false);
            builder.Services.AddPayLinkEventType<BillerOutcomeObservedV1>(nameof(BillerOutcomeObservedV1), 1);
            builder.Services.ConfigureHttpClientDefaults(http =>
                http.ConfigurePrimaryHttpMessageHandler(() => new AcceptedHandler()));
            builder.Services.AddIntegrationModule();
            var app = builder.Build();
            app.MapIntegrationModule();
            await app.StartAsync();
            var worker = Assert.Single(app.Services.GetServices<IHostedService>().OfType<BackgroundService>());
            await worker.ExecuteTask!;
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features
                .Get<IServerAddressesFeature>()!.Addresses);
            return new Fixture(admin, database, app, app.Services.CreateAsyncScope(),
                new HttpClient { BaseAddress = new Uri(address) });
        }

        internal async Task StartPaymentAsync()
        {
            var request = new ExecutionRequest(Reference, Service, "TU-Q-1",
                new ValidatedInputs("1", ImmutableDictionary<string, BillInputValue>.Empty.Add("mobile",
                    new BillInputValue(BillInputKind.String, JsonSerializer.SerializeToElement("01000000000")))),
                new Money(100m), new ActorContext(null, ActorRole.System, "original-topup-correlation",
                    new ActorIdentity(Guid.NewGuid(), ActorRole.Customer)), Guid.NewGuid());
            var api = scope.ServiceProvider.GetRequiredService<IBillerExecutionApi>();
            var claim = await coordinator.ExecuteAsync(async (transaction, ct) =>
            {
                var result = await api.ClaimExecutionAsync(request, transaction, ct);
                Assert.True(result.IsSuccess);
                return TransactionDecision<ExecutionClaim>.Commit(Assert.IsType<ExecutionClaim>(result.Value));
            });
            var dispatch = await api.DispatchClaimedPaymentAsync(
                new DispatchClaimedPaymentCommand(claim.Authorization!, request));
            Assert.True(dispatch.IsSuccess);
            Assert.Equal(DispatchStatus.AcceptedPendingConfirmation, dispatch.Value?.Status);
        }

        internal async Task<HttpStatusCode> SendAsync(string body, bool validSignature = true)
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var bytes = Encoding.UTF8.GetBytes(body);
            var signed = Encoding.UTF8.GetBytes(timestamp + "\n").Concat(bytes).ToArray();
            var signature = Convert.ToHexStringLower(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(Secret), signed));
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/callbacks/topupnet")
            {
                Content = new ByteArrayContent(bytes)
            };
            request.Content.Headers.ContentType = new("application/json");
            request.Headers.Add("X-TopUpNet-Timestamp", timestamp);
            request.Headers.Add("X-TopUpNet-Signature", validSignature ? signature : new string('0', 64));
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        internal Task<long> CountAsync(string table) => coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var factory = app.Services.GetRequiredService<PostgresCommandFactory>();
            await using var command = factory.CreateCommand($"SELECT COUNT(*) FROM {table}", transaction);
            return TransactionDecision<long>.Commit((long)(await command.ExecuteScalarAsync(ct))!);
        });

        internal Task<string> ReadTextAsync(string sql) => coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var factory = app.Services.GetRequiredService<PostgresCommandFactory>();
            await using var command = factory.CreateCommand(sql, transaction);
            return TransactionDecision<string>.Commit((string)(await command.ExecuteScalarAsync(ct))!);
        });

        internal Task ExecuteSqlAsync(string sql) => coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var factory = app.Services.GetRequiredService<PostgresCommandFactory>();
            await using var command = factory.CreateCommand(sql, transaction);
            await command.ExecuteNonQueryAsync(ct);
            return TransactionDecision<bool>.Commit(true);
        });

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await scope.DisposeAsync();
            await app.DisposeAsync();
            await using var command = admin.CreateCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
            await command.ExecuteNonQueryAsync();
            await admin.DisposeAsync();
        }
    }

    private sealed class AcceptedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent(
                    """{"clientRef":"PL-TU-CALLBACK-1","providerRef":"TU-TX-1","status":"accepted","amount":"100.00","currency":"EGP"}""",
                    Encoding.UTF8, "application/json")
            });
    }
}
