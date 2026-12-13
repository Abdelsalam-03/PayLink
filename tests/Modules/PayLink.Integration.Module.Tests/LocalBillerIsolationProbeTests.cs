using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;
using Xunit.Abstractions;

namespace PayLink.Integration.Module.Tests;

internal sealed class LocalBillerProbeFactAttribute : FactAttribute
{
    public LocalBillerProbeFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYLINK_PROBE_ELECTRO_URL")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYLINK_PROBE_AQUA_URL")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYLINK_PROBE_TOPUP_URL")))
        {
            Skip = "Set all three PAYLINK_PROBE_*_URL values for the local mock probe.";
        }
    }
}

public sealed class LocalBillerIsolationProbeTests(ITestOutputHelper output)
{
    private static readonly ServiceKey Electro = new(
        Guid.Parse("21db9ef3-bb4b-4f43-8372-c73ad6380001"),
        Guid.Parse("21db9ef3-bb4b-4f43-8372-c73ad6380002"));
    private static readonly ServiceKey Aqua = new(
        Guid.Parse("21db9ef3-bb4b-4f43-8372-c73ad6380003"),
        Guid.Parse("21db9ef3-bb4b-4f43-8372-c73ad6380004"));
    private static readonly ServiceKey TopUp = new(
        Guid.Parse("21db9ef3-bb4b-4f43-8372-c73ad6380005"),
        Guid.Parse("21db9ef3-bb4b-4f43-8372-c73ad6380006"));

    [LocalBillerProbeFact]
    public async Task Local_mock_outage_probe()
    {
        var mode = Environment.GetEnvironmentVariable("PAYLINK_PROBE_FAULTED") ?? "none";
        Assert.Contains(mode, new[] { "none", "electroco", "aquaco", "topupnet" });
        var settings = new Dictionary<string, string?>
        {
            ["PayLink:Integration:Billers:electroco:BillerId"] = Electro.BillerId.ToString(),
            ["PayLink:Integration:Billers:electroco:ServiceId"] = Electro.ServiceId.ToString(),
            ["PayLink:Integration:Billers:electroco:BaseUrl"] = Environment.GetEnvironmentVariable("PAYLINK_PROBE_ELECTRO_URL"),
            ["PayLink:Integration:Billers:aquaco:BillerId"] = Aqua.BillerId.ToString(),
            ["PayLink:Integration:Billers:aquaco:ServiceId"] = Aqua.ServiceId.ToString(),
            ["PayLink:Integration:Billers:aquaco:BaseUrl"] = Environment.GetEnvironmentVariable("PAYLINK_PROBE_AQUA_URL"),
            ["PayLink:Integration:Billers:topupnet:BillerId"] = TopUp.BillerId.ToString(),
            ["PayLink:Integration:Billers:topupnet:ServiceId"] = TopUp.ServiceId.ToString(),
            ["PayLink:Integration:Billers:topupnet:BaseUrl"] = Environment.GetEnvironmentVariable("PAYLINK_PROBE_TOPUP_URL"),
            ["PayLink:Integration:Billers:topupnet:CallbackSecret"] = "local-probe-secret"
        };
        foreach (var biller in new[] { "electroco", "aquaco", "topupnet" })
        {
            var prefix = $"PayLink:Integration:Billers:{biller}";
            settings[$"{prefix}:TimeoutMilliseconds"] = "2000";
            settings[$"{prefix}:Isolation:MaxConcurrent"] = "4";
            settings[$"{prefix}:Isolation:MaxQueue"] = "64";
            settings[$"{prefix}:Isolation:QueueWaitMilliseconds"] = "5000";
            settings[$"{prefix}:Isolation:FailureThreshold"] = "3";
            settings[$"{prefix}:Isolation:BreakMilliseconds"] = "30000";
            settings[$"{prefix}:Isolation:ReadMaxAttempts"] = "2";
            settings[$"{prefix}:Isolation:RetryDelayMilliseconds"] = "10";
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        services.AddIntegrationModule();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var api = scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>();
        var isolation = provider.GetRequiredService<BillerIsolationRegistry>();
        var workloads = new[]
        {
            (Name: "electroco", Service: Electro, Inputs: Inputs("meterNumber", "0012345678"), Policy: isolation.Electro),
            (Name: "aquaco", Service: Aqua, Inputs: Inputs("accountNo", "00004127"), Policy: isolation.Aqua),
            (Name: "topupnet", Service: TopUp, Inputs: TopUpInputs(), Policy: isolation.TopUp)
        };
        var warmup = await Task.WhenAll(workloads.Select(workload => api.InquireAsync(
            new BillerInquiryQuery(workload.Service, workload.Inputs,
                $"local-probe-warmup-{mode}-{workload.Name}"))));
        for (var index = 0; index < workloads.Length; index++)
        {
            if (mode != workloads[index].Name) Assert.True(warmup[index].IsSuccess);
        }
        var before = workloads.ToDictionary(item => item.Name, item => item.Policy.Snapshot);
        const int requestsPerBiller = 30;
        var tasks = workloads.SelectMany(workload => Enumerable.Range(0, requestsPerBiller)
            .Select(async index =>
            {
                var stopwatch = Stopwatch.StartNew();
                var result = await api.InquireAsync(new BillerInquiryQuery(workload.Service,
                    workload.Inputs, $"local-probe-{mode}-{workload.Name}-{index}"));
                stopwatch.Stop();
                return new ProbeResult(workload.Name, result.IsSuccess, stopwatch.Elapsed.TotalMilliseconds);
            })).ToArray();

        var peakWaiting = workloads.ToDictionary(item => item.Name, _ => 0);
        var all = Task.WhenAll(tasks);
        while (!all.IsCompleted)
        {
            foreach (var workload in workloads)
            {
                peakWaiting[workload.Name] = Math.Max(peakWaiting[workload.Name], workload.Policy.Snapshot.Waiting);
            }
            await Task.Delay(5);
        }

        var results = await all;
        foreach (var workload in workloads)
        {
            var items = results.Where(item => item.Name == workload.Name).ToArray();
            var latency = items.Select(item => item.Milliseconds).Order().ToArray();
            var successes = items.Count(item => item.Success);
            var snapshot = workload.Policy.Snapshot;
            var line = $"NFR3_LOCAL mode={mode} biller={workload.Name} requests={items.Length} " +
                $"success={successes} failures={items.Length - successes} " +
                $"p50_ms={Percentile(latency, 0.50):F1} p95_ms={Percentile(latency, 0.95):F1} " +
                $"max_waiting={peakWaiting[workload.Name]} final_waiting={snapshot.Waiting} " +
                $"sends={snapshot.Sends - before[workload.Name].Sends} " +
                $"retries={snapshot.Retries - before[workload.Name].Retries} " +
                $"circuit_rejections={snapshot.CircuitRejections - before[workload.Name].CircuitRejections} " +
                $"queue_rejections={snapshot.QueueRejections - before[workload.Name].QueueRejections}";
            output.WriteLine(line);
            if (Environment.GetEnvironmentVariable("PAYLINK_PROBE_RESULT") is { Length: > 0 } path)
            {
                File.AppendAllText(path, line + Environment.NewLine);
            }
            if (mode == workload.Name)
            {
                Assert.True(successes < items.Length);
                Assert.True(snapshot.CircuitRejections > before[workload.Name].CircuitRejections);
            }
            else
            {
                Assert.Equal(items.Length, successes);
                Assert.Equal(before[workload.Name].QueueRejections, snapshot.QueueRejections);
                Assert.Equal(before[workload.Name].CircuitRejections, snapshot.CircuitRejections);
            }
        }

        foreach (var workload in workloads)
        {
            var availability = await api.GetAvailabilityAsync(
                new GetAvailabilityQuery(workload.Service.BillerId));
            Assert.True(availability.IsSuccess);
            Assert.Equal(mode == workload.Name ? BillerAvailabilityStatus.Unavailable :
                BillerAvailabilityStatus.Available, availability.Value!.Status);
        }
    }

    private static double Percentile(double[] sorted, double quantile) =>
        sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * quantile) - 1, 0, sorted.Length - 1)];

    private static ValidatedInputs Inputs(string field, string value) => new("1",
        ImmutableDictionary<string, BillInputValue>.Empty.Add(field,
            new BillInputValue(BillInputKind.String, JsonSerializer.SerializeToElement(value))));

    private static ValidatedInputs TopUpInputs() => new("1",
        Inputs("mobile", "01000000000").Fields.Add("amount",
            new BillInputValue(BillInputKind.Decimal, JsonSerializer.SerializeToElement(100m))));

    private sealed record ProbeResult(string Name, bool Success, double Milliseconds);
}
