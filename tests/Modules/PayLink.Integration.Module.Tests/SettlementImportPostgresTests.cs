using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class SettlementImportPostgresTests
{
    private static readonly Guid BillerId = Guid.Parse("7af5e413-6407-4125-b701-d44f427b4f70");
    private static readonly DateOnly Day = new(2026, 12, 9);

    [IntegrationPostgresFact]
    public async Task Valid_replay_conflict_and_incomplete_files_preserve_immutable_rows_and_one_event_each()
    {
        await using var fixture = await Fixture.CreateAsync();
        var command = new ImportSettlementCommand(BillerId, Day, "daily", "settlement-correlation");
        fixture.SetFile(SettlementFileParserTests.File(secondRow: true));

        var first = await fixture.Api.ImportSettlementAsync(command);
        Assert.True(first.IsSuccess);
        Assert.True(first.Value!.IsVerified);
        Assert.True(first.Value.IsComplete);
        Assert.Equal(2, first.Value.RowCount);
        Assert.Equal(1, await fixture.CountAsync("integration.settlement_imports"));
        Assert.Equal(2, await fixture.CountAsync("integration.settlement_rows"));
        Assert.Equal(1, await fixture.CountAsync("paylink_technical.outbox"));
        using (var eventBody = JsonDocument.Parse(await fixture.EventAsync()))
        {
            Assert.Equal(nameof(SettlementReadyV1), eventBody.RootElement.GetProperty("Metadata")
                .GetProperty("EventType").GetString());
            Assert.Equal("settlement-correlation", eventBody.RootElement.GetProperty("Metadata")
                .GetProperty("CorrelationId").GetString());
            Assert.True(eventBody.RootElement.GetProperty("Payload").GetProperty("IsComplete").GetBoolean());
        }

        var page1 = await fixture.Api.GetSettlementAsync(new GetSettlementQuery(first.Value.ImportId,
            new PageRequest(1)));
        Assert.True(page1.IsSuccess);
        Assert.Equal("EC-HC7-ROW-001", Assert.Single(page1.Value!.Rows.Items).SourceRowId);
        Assert.NotNull(page1.Value.Rows.NextCursor);
        var page2 = await fixture.Api.GetSettlementAsync(new GetSettlementQuery(first.Value.ImportId,
            new PageRequest(1, page1.Value.Rows.NextCursor)));
        Assert.Equal("EC-HC7-ROW-002", Assert.Single(page2.Value!.Rows.Items).SourceRowId);
        Assert.Null(page2.Value.Rows.NextCursor);

        var replay = await fixture.Api.ImportSettlementAsync(command);
        Assert.Equal(first.Value.ImportId, replay.Value?.ImportId);
        Assert.Equal(1, await fixture.CountAsync("paylink_technical.outbox"));

        fixture.SetFile(SettlementFileParserTests.File(closed: false, secondRow: true));
        var conflict = await fixture.Api.ImportSettlementAsync(command);
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.Error);
        Assert.Equal(1, await fixture.CountAsync("integration.settlement_imports"));

        fixture.SetFile(SettlementFileParserTests.File(closed: false,
            fileId: "EC-2026-12-09-FINAL-2"));
        var partial = await fixture.Api.ImportSettlementAsync(command);
        Assert.True(partial.IsSuccess);
        Assert.True(partial.Value!.IsVerified);
        Assert.False(partial.Value.IsComplete);
        Assert.Equal(2, await fixture.CountAsync("integration.settlement_imports"));
        Assert.Equal(3, await fixture.CountAsync("integration.settlement_rows"));
        Assert.Equal(2, await fixture.CountAsync("paylink_technical.outbox"));
    }

    private sealed class Fixture(NpgsqlDataSource admin, string database, ServiceProvider services,
        AsyncServiceScope scope, SettlementHandler handler) : IAsyncDisposable
    {
        internal IBillerIntegrationApi Api => scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>();

        internal static async Task<Fixture> CreateAsync()
        {
            var settings = new NpgsqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES"))
            {
                Pooling = false
            };
            var admin = NpgsqlDataSource.Create(settings.ConnectionString);
            var database = $"paylink_settlement_test_{Guid.NewGuid():N}";
            await using (var create = admin.CreateCommand($"CREATE DATABASE {database}"))
                await create.ExecuteNonQueryAsync();
            settings.Database = database;

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PayLink:Integration:Billers:electroco:BillerId"] = BillerId.ToString(),
                ["PayLink:Integration:Billers:electroco:ServiceId"] = Guid.NewGuid().ToString(),
                ["PayLink:Integration:Billers:electroco:BaseUrl"] = "http://electroco.test/",
                ["PayLink:Integration:Billers:electroco:SettlementToken"] = "fixture-token"
            }).Build();
            var clock = new FixedClock();
            var handler = new SettlementHandler();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddSingleton<IClock>(clock);
            services.AddPayLinkInfrastructure(settings.ConnectionString, options => options.EnableWorkers = false);
            services.AddPayLinkEventType<SettlementReadyV1>(nameof(SettlementReadyV1), 1);
            services.AddIntegrationModule();
            services.AddSingleton(new SettlementDownloader(new HttpClient(handler), configuration, clock,
                ElectroCoV1Configuration.Read(configuration), AquaCoConfiguration.Read(configuration),
                TopUpNetConfiguration.Read(configuration)));
            var provider = services.BuildServiceProvider(validateScopes: true);
            var worker = Assert.Single(provider.GetServices<IHostedService>().OfType<BackgroundService>());
            await worker.StartAsync(CancellationToken.None);
            await worker.ExecuteTask!;
            await worker.StopAsync(CancellationToken.None);
            return new Fixture(admin, database, provider, provider.CreateAsyncScope(), handler);
        }

        internal void SetFile((byte[] Body, string Checksum) file) => handler.File = file;

        internal Task<long> CountAsync(string table) => QueryAsync($"SELECT COUNT(*) FROM {table}",
            value => (long)value);

        internal Task<string> EventAsync() => QueryAsync(
            "SELECT message::text FROM paylink_technical.outbox ORDER BY item_key LIMIT 1",
            value => (string)value);

        private Task<T> QueryAsync<T>(string sql, Func<object, T> convert) =>
            services.GetRequiredService<ITransactionCoordinator>().ExecuteAsync(async (transaction, ct) =>
            {
                await using var command = services.GetRequiredService<PostgresCommandFactory>()
                    .CreateCommand(sql, transaction);
                return TransactionDecision<T>.Commit(convert((await command.ExecuteScalarAsync(ct))!));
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

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class SettlementHandler : HttpMessageHandler
    {
        internal (byte[] Body, string Checksum) File { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Assert.Equal("/v1/settlements/2026-12-09", request.RequestUri?.AbsolutePath);
            Assert.Equal("Bearer fixture-token", request.Headers.Authorization?.ToString());
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(File.Body)
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            response.Headers.Add("X-Content-SHA256", File.Checksum);
            return Task.FromResult(response);
        }
    }
}
