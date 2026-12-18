using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;

namespace PayLink.Integration.Module.Tests;

public sealed class AquaCoDispatchPostgresTests
{
    [IntegrationPostgresFact]
    public async Task Hc3_refusal_uses_the_shared_claim_and_durable_evidence()
    {
        await using var fixture = await AquaFixture.CreateAsync();
        var request = AquaCoAdapterTests.Execution();
        var claimed = await fixture.Coordinator.ExecuteAsync(async (transaction, ct) =>
            TransactionDecision<Result<ExecutionClaim>>.Commit(
                await fixture.Execution.ClaimExecutionAsync(request, transaction, ct)));
        var claim = Assert.IsType<ExecutionClaim>(claimed.Value);
        Assert.Equal(ExecutionClaimStatus.NewlyAcquired, claim.Status);
        Assert.Equal(0, fixture.Handler.Sends);

        var sent = await fixture.Execution.DispatchClaimedPaymentAsync(
            new DispatchClaimedPaymentCommand(claim.Authorization!, request));
        Assert.True(sent.IsSuccess);
        Assert.Equal(DispatchStatus.DefinitiveOutcome, sent.Value?.Status);
        Assert.Equal(BillerOutcome.Refused, sent.Value?.Evidence?.Outcome);
        Assert.Equal("ABOVE_BILL_AMOUNT", sent.Value?.Evidence?.ReasonCode);
        Assert.Equal(new Money(150m), sent.Value?.Evidence?.Principal);
        Assert.Equal(1, fixture.Handler.Sends);
        Assert.Equal(1, await fixture.CountAsync("integration.outcome_evidence"));
        Assert.Equal(1, await fixture.CountAsync("paylink_technical.outbox"));

        var recovered = await fixture.Coordinator.ExecuteAsync(async (transaction, ct) =>
            TransactionDecision<Result<ExecutionClaim>>.Commit(
                await fixture.Execution.ClaimExecutionAsync(request, transaction, ct)));
        Assert.Equal(ExecutionClaimStatus.PreviouslyClaimed, recovered.Value?.Status);
        Assert.Null(recovered.Value?.Authorization);
        var replay = await fixture.Execution.DispatchClaimedPaymentAsync(
            new DispatchClaimedPaymentCommand(claim.Authorization!, request));
        Assert.Equal(ErrorCode.InvalidTransition, replay.Error);
        Assert.Equal(1, fixture.Handler.Sends);

        var status = await fixture.Integration.QueryStatusAsync(AquaCoAdapterTests.Status());
        Assert.True(status.IsSuccess);
        Assert.Equal(BillerOutcome.Refused, status.Value?.Outcome);
        Assert.True(status.Value?.IsAuthoritative);
        Assert.Equal(1, fixture.Handler.Sends);
        Assert.Equal(1, fixture.Handler.StatusQueries);
    }

    private sealed class AquaFixture(NpgsqlDataSource admin, string database, ServiceProvider services,
        AsyncServiceScope scope, AquaReplyHandler handler) : IAsyncDisposable
    {
        internal AquaReplyHandler Handler { get; } = handler;
        internal ITransactionCoordinator Coordinator => services.GetRequiredService<ITransactionCoordinator>();
        internal IBillerExecutionApi Execution => scope.ServiceProvider.GetRequiredService<IBillerExecutionApi>();
        internal IBillerIntegrationApi Integration => scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>();

        internal static async Task<AquaFixture> CreateAsync()
        {
            var settings = new NpgsqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES"))
            { Pooling = false };
            var admin = NpgsqlDataSource.Create(settings.ConnectionString);
            var database = $"paylink_aquaco_test_{Guid.NewGuid():N}";
            await using (var create = admin.CreateCommand($"CREATE DATABASE {database}"))
            {
                await create.ExecuteNonQueryAsync();
            }

            settings.Database = database;
            var handler = new AquaReplyHandler();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["PayLink:Integration:Billers:aquaco:BillerId"] = AquaCoAdapterTests.Service.BillerId.ToString("D"),
                    ["PayLink:Integration:Billers:aquaco:ServiceId"] = AquaCoAdapterTests.Service.ServiceId.ToString("D"),
                    ["PayLink:Integration:Billers:aquaco:BaseUrl"] = "http://aquaco.test/"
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
            return new AquaFixture(admin, database, provider, provider.CreateAsyncScope(), handler);
        }

        internal Task<long> CountAsync(string table) => Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var factory = services.GetRequiredService<PostgresCommandFactory>();
            await using var command = factory.CreateCommand($"SELECT COUNT(*) FROM {table}", transaction);
            return TransactionDecision<long>.Commit((long)(await command.ExecuteScalarAsync(ct))!);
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

    private sealed class AquaReplyHandler : HttpMessageHandler
    {
        private int sends;
        private int statusQueries;
        internal int Sends => sends;
        internal int StatusQueries => statusQueries;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var action = Assert.Single(request.Headers.GetValues("SOAPAction"));
            var operation = action.EndsWith("/PayBill\"", StringComparison.Ordinal)
                ? "PayBill"
                : "GetPaymentStatus";
            if (operation == "PayBill")
            {
                Interlocked.Increment(ref sends);
            }
            else
            {
                Interlocked.Increment(ref statusQueries);
            }

            var body = $"""
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:a="urn:paylink:aquaco:v1"><s:Body><a:{operation}Response><a:ClientTxnId>PL-AQ-HC3-0001</a:ClientTxnId><a:ResultCode>AQ-102</a:ResultCode><a:AttemptedAmount>150.00</a:AttemptedAmount><a:Currency>EGP</a:Currency></a:{operation}Response></s:Body></s:Envelope>
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/xml")
            });
        }
    }
}
