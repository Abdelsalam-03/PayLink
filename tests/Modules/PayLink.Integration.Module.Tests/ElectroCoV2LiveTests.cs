using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.Integration;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

internal sealed class ElectroCoV2LiveFactAttribute : FactAttribute
{
    public ElectroCoV2LiveFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYLINK_ELECTROCO_V2_URL")))
            Skip = "Run tests/Fixtures/Run-ElectroCoV2.ps1 for the live v2 mock.";
    }
}

public sealed class ElectroCoV2LiveTests
{
    private const string Key = "local-electroco-v2-fixture-key";

    [ElectroCoV2LiveFact]
    public async Task V2_mock_enforces_signatures_and_exact_amounts_without_changing_canonical_contracts()
    {
        var baseUrl = new Uri(Environment.GetEnvironmentVariable("PAYLINK_ELECTROCO_V2_URL")!);
        var service = new ServiceKey(Guid.NewGuid(), Guid.NewGuid());
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PayLink:Integration:Billers:electroco:BillerId"] = service.BillerId.ToString(),
            ["PayLink:Integration:Billers:electroco:ServiceId"] = service.ServiceId.ToString(),
            ["PayLink:Integration:Billers:electroco:BaseUrl"] = baseUrl.AbsoluteUri,
            ["PayLink:Integration:Billers:electroco:ApiVersion"] = "2",
            ["PayLink:Integration:Billers:electroco:SigningKey"] = Key,
            ["PayLink:Integration:Billers:electroco:SettlementToken"] = "local-mock-settlement-token"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IClock>(new WallClock());
        services.AddIntegrationModule();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<BillerAdapterRegistry>();
        Assert.IsType<ElectroCoV2Adapter>(registry.ForService(service)?.Adapter);
        var api = scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>();
        Assert.Equal(BillerAvailabilityStatus.Available,
            (await api.GetAvailabilityAsync(new GetAvailabilityQuery(service.BillerId))).Value?.Status);

        var inputs = new ValidatedInputs("1", ImmutableDictionary<string, BillInputValue>.Empty.Add(
            "meterNumber", new BillInputValue(BillInputKind.String,
                JsonSerializer.SerializeToElement("0012345678"))));
        var inquiry = await api.InquireAsync(new BillerInquiryQuery(service, inputs, "v2-live-inquiry"));
        Assert.True(inquiry.IsSuccess);
        Assert.Equal(new Money(350m), inquiry.Value?.Principal);
        Assert.Equal("EC-BILL-2047", inquiry.Value?.BillReference);

        var reference = "PL-V2-LIVE-" + Guid.NewGuid().ToString("N");
        var execution = new ExecutionRequest(reference, service, "EC-BILL-2047", inputs, new Money(350m),
            new ActorContext(null, ActorRole.System, "v2-live-execution"), Guid.NewGuid());
        var adapter = registry.ForService(service)!.Adapter;
        var live = await adapter.ExecuteAsync(execution, CancellationToken.None);
        Assert.Equal(BillerOutcome.Confirmed, live.Outcome);
        Assert.True(live.IsAuthoritative);
        var status = await adapter.QueryStatusAsync(new QueryStatusQuery(reference, service,
            live.ExternalReference, "v2-live-status"), execution.Principal, CancellationToken.None);
        Assert.Equal(BillerOutcome.Confirmed, status.Outcome);
        Assert.True(status.IsAuthoritative);

        var settlement = await scope.ServiceProvider.GetRequiredService<SettlementDownloader>()
            .DownloadAsync(new ImportSettlementCommand(service.BillerId, new DateOnly(2026, 12, 9),
                "daily", "v2-live-settlement"), CancellationToken.None);
        Assert.True(settlement.Import.IsVerified);
        Assert.Single(settlement.Rows);

        using var client = new HttpClient { BaseAddress = baseUrl };
        using var unsigned = await client.GetAsync("health");
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);

        using var badSignatureRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUrl, "health"));
        badSignatureRequest.Headers.Add("X-ElectroCo-Timestamp",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
        badSignatureRequest.Headers.Add("X-ElectroCo-Signature", new string('0', 64));
        using var badSignature = await client.SendAsync(badSignatureRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, badSignature.StatusCode);

        using var fractional = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUrl, "v2/charges"))
        {
            Content = new StringContent(
                """{"clientTxnId":"PL-BAD-PRECISION","invoiceId":"EC-BILL-2047","chargePiasters":35000.1,"currency":"EGP"}""",
                Encoding.UTF8, "application/json")
        };
        await ElectroCoV2Signer.SignAsync(fractional, Key, DateTimeOffset.UtcNow, CancellationToken.None);
        using var fractionalResponse = await client.SendAsync(fractional);
        Assert.Equal(HttpStatusCode.BadRequest, fractionalResponse.StatusCode);

        using var negative = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUrl, "v2/charges"))
        {
            Content = new StringContent(
                """{"clientTxnId":"PL-BAD-AMOUNT","invoiceId":"EC-BILL-2047","chargePiasters":-1,"currency":"EGP"}""",
                Encoding.UTF8, "application/json")
        };
        await ElectroCoV2Signer.SignAsync(negative, Key, DateTimeOffset.UtcNow, CancellationToken.None);
        using var negativeResponse = await client.SendAsync(negative);
        Assert.Equal(HttpStatusCode.BadRequest, negativeResponse.StatusCode);
    }

    private sealed class WallClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }
}
