using System.Text.Json;

namespace PayLink.NfrHarness;

internal static class CompletionAnalyzer
{
    internal static async Task AnalyzeAsync(string runPath, string completionPath, string outputPath)
    {
        var manifest = JsonSerializer.Deserialize<RunManifest>(await File.ReadAllTextAsync(runPath), Program.Json)
            ?? throw new InvalidDataException("Run metadata is empty.");
        var attempts = await ReadLinesAsync<AttemptRecord>(Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(runPath))!, "attempts.jsonl"));
        var completions = await ReadLinesAsync<CompletionRecord>(completionPath);
        var report = Analyze(manifest, attempts, completions);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(report, Program.Json));
        Console.WriteLine($"profile={report.Profile} uniqueCompleted={report.UniqueCompletionsInWindow} " +
            $"minBucket={report.CompletionBuckets.Min()} maxBucket={report.CompletionBuckets.Max()} " +
            $"targetMet={report.MeetsNfr2} invalidRows={report.InvalidCompletionRows}");
        Console.WriteLine("Each bucket is one UTC second in the 60-second measured window.");
    }

    internal static NfrReport Analyze(RunManifest manifest, IReadOnlyList<AttemptRecord> attempts,
        IReadOnlyList<CompletionRecord> completions)
    {
        if (manifest.MeasureEndUtc - manifest.MeasureStartUtc != TimeSpan.FromSeconds(60))
            throw new InvalidDataException("The measured window must contain exactly 60 seconds.");
        var unique = new Dictionary<string, CompletionRecord>(StringComparer.Ordinal);
        var referencesByOperation = new Dictionary<string, string>(StringComparer.Ordinal);
        var duplicates = 0;
        var invalid = 0;
        foreach (var row in completions)
        {
            if (row.IdempotencyKey == manifest.RunKey + "-PREFLIGHT") continue;
            if (row.RunKey != manifest.RunKey || string.IsNullOrWhiteSpace(row.IdempotencyKey) ||
                !row.IdempotencyKey.StartsWith(manifest.RunKey + "-", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(row.PaymentReference) ||
                !manifest.Config.Billers.ContainsKey(row.Biller) || !KnownStatus(row.Status) ||
                row.HeldEgp < 0 || row.ObservedAtUtc.Offset != TimeSpan.Zero ||
                row.ObservedAtUtc < manifest.DrainEndUtc ||
                row.Status == "Completed" &&
                (row.CompletedAtUtc is not { Offset: var completedOffset } ||
                 row.ConfirmedAtUtc is not { Offset: var confirmedOffset } ||
                 completedOffset != TimeSpan.Zero || confirmedOffset != TimeSpan.Zero ||
                 row.CompletedAtUtc < row.ConfirmedAtUtc || row.HeldEgp != 0 ||
                 !row.LedgerCommitted || !row.AuditCommitted) ||
                row.Status != "Completed" && row.CompletedAtUtc is not null)
            {
                invalid++;
                continue;
            }
            if (referencesByOperation.TryGetValue(row.IdempotencyKey, out var priorReference) &&
                priorReference != row.PaymentReference)
            {
                invalid++;
                continue;
            }
            referencesByOperation[row.IdempotencyKey] = row.PaymentReference;
            if (!unique.TryAdd(row.PaymentReference, row))
            {
                duplicates++;
                if (unique[row.PaymentReference].Biller != row.Biller ||
                    unique[row.PaymentReference].IdempotencyKey != row.IdempotencyKey ||
                    unique[row.PaymentReference].Status != row.Status ||
                    unique[row.PaymentReference].CompletedAtUtc != row.CompletedAtUtc ||
                    unique[row.PaymentReference].HeldEgp != row.HeldEgp)
                    invalid++;
            }
        }

        var completed = unique.Values.Where(row => row.Status == "Completed").ToArray();
        var buckets = new int[60];
        foreach (var row in completed)
        {
            if (row.CompletedAtUtc >= manifest.MeasureStartUtc && row.CompletedAtUtc < manifest.MeasureEndUtc)
            {
                var index = (int)(row.CompletedAtUtc!.Value - manifest.MeasureStartUtc).TotalSeconds;
                buckets[index]++;
            }
        }
        var perBiller = new Dictionary<string, BillerReport>(StringComparer.Ordinal);
        foreach (var name in manifest.Config.Weights.Keys.Order(StringComparer.Ordinal))
        {
            var billerAttempts = attempts.Where(item => item.Index >= 0 && item.Biller == name).ToArray();
            var billerRows = unique.Values.Where(item => item.Biller == name).ToArray();
            var billerCompletions = completed.Where(item => item.Biller == name).ToArray();
            var admission = billerAttempts.Where(item => item.ConfirmStartedAtUtc is not null &&
                item.ConfirmEndedAtUtc is not null).Select(item =>
                (item.ConfirmEndedAtUtc!.Value - item.ConfirmStartedAtUtc!.Value).TotalMilliseconds).ToArray();
            var completionLatency = billerCompletions.Where(item => item.CompletedAtUtc >=
                manifest.MeasureStartUtc && item.CompletedAtUtc < manifest.MeasureEndUtc)
                .Select(item => (item.CompletedAtUtc!.Value - item.ConfirmedAtUtc!.Value)
                    .TotalMilliseconds).ToArray();
            var completedRefsByDrain = billerCompletions.Where(item => item.CompletedAtUtc <=
                manifest.DrainEndUtc).Select(item => item.PaymentReference).ToHashSet(StringComparer.Ordinal);
            var unresolved = billerAttempts.Where(item => item.PaymentReference is not null &&
                !completedRefsByDrain.Contains(item.PaymentReference)).Select(item => item.PaymentReference)
                .Distinct(StringComparer.Ordinal).Count();
            var drainStatuses = billerRows.GroupBy(item => item.Status, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            var pendingAges = billerRows.Where(item => IsPending(item.Status) &&
                item.ConfirmedAtUtc is not null).Select(item =>
                (manifest.DrainEndUtc - item.ConfirmedAtUtc!.Value).TotalSeconds).ToArray();
            perBiller[name] = new BillerReport(billerAttempts.Length,
                billerAttempts.Count(item => item.Error is not null &&
                    item.InquiryStartedAtUtc is not null && item.ConfirmStartedAtUtc is null),
                billerAttempts.Count(item => item.Error is not null && item.ConfirmStartedAtUtc is not null),
                billerCompletions.Count(item => item.CompletedAtUtc >= manifest.MeasureStartUtc &&
                    item.CompletedAtUtc < manifest.MeasureEndUtc),
                completedRefsByDrain.Count, unresolved,
                drainStatuses, billerRows.Sum(item => item.HeldEgp),
                pendingAges.Length == 0 ? null : pendingAges.Max(),
                Percentile(admission, 0.50), Percentile(admission, 0.95), Percentile(admission, 0.99),
                Percentile(completionLatency, 0.50), Percentile(completionLatency, 0.95),
                Percentile(completionLatency, 0.99));
        }

        return new NfrReport(manifest.RunKey, manifest.Config.Name, manifest.Config.FaultedBiller,
            manifest.AccountsSha256, manifest.Config.Seed, manifest.Config.ArrivalRate,
            manifest.Config.WarmupSeconds, 60, manifest.MeasureStartUtc, manifest.MeasureEndUtc,
            manifest.DrainEndUtc, buckets, buckets.Sum(), duplicates, invalid,
            buckets.All(count => count >= 100) && invalid == 0 && manifest.GeneratorRejectedAttempts == 0,
            manifest.GeneratorRejectedAttempts, perBiller, manifest.Config.StackDescription);
    }

    internal static async Task CompareAsync(string healthyPath, string outagePath, string outputPath)
    {
        var healthy = JsonSerializer.Deserialize<NfrReport>(await File.ReadAllTextAsync(healthyPath), Program.Json)
            ?? throw new InvalidDataException("Healthy report is empty.");
        var outage = JsonSerializer.Deserialize<NfrReport>(await File.ReadAllTextAsync(outagePath), Program.Json)
            ?? throw new InvalidDataException("Outage report is empty.");
        if (healthy.FaultedBiller is not null || outage.FaultedBiller is null ||
            healthy.AccountsSha256 != outage.AccountsSha256 || healthy.Seed != outage.Seed ||
            healthy.ArrivalRate != outage.ArrivalRate || healthy.WarmupSeconds != outage.WarmupSeconds ||
            healthy.MeasureSeconds != outage.MeasureSeconds ||
            !healthy.Billers.Keys.Order(StringComparer.Ordinal).SequenceEqual(
                outage.Billers.Keys.Order(StringComparer.Ordinal)) ||
            healthy.Billers.Any(item => outage.Billers[item.Key].Planned != item.Value.Planned))
            throw new InvalidDataException("Healthy and outage runs must use the same accounts and traffic plan.");

        var healthyBillerFailures = outage.Billers.Where(item => item.Key != outage.FaultedBiller)
            .Sum(item => item.Value.InquiryFailures + item.Value.ConfirmationFailures);
        var comparison = new
        {
            healthyRun = healthy.RunKey,
            outageRun = outage.RunKey,
            outageBiller = outage.FaultedBiller,
            observedHealthyBillerHttpFailures = healthyBillerFailures,
            zeroObservedHealthyBillerHttpFailures = healthyBillerFailures == 0,
            attribution = healthyBillerFailures == 0 ? "No healthy-biller HTTP failures observed." :
                "Review healthy-biller failures before attributing them to the outage.",
            billers = healthy.Billers.Keys.Order(StringComparer.Ordinal).ToDictionary(name => name,
                name => new { healthy = healthy.Billers[name], outage = outage.Billers[name] })
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(comparison, Program.Json));
        Console.WriteLine($"faulted={outage.FaultedBiller} healthyBillerHttpFailures={healthyBillerFailures}");
    }

    internal static void SelfTest()
    {
        var start = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        var empty = JsonDocument.Parse("{}").RootElement.Clone();
        var config = new HarnessConfig("sample-only", "http://localhost/", "/health/ready", "/inquire",
            "/confirm", "/value", "/value/total/amount", "/value/paymentReference", "/value/status",
            empty, empty, new Dictionary<string, BillerConfig>
            {
                ["electroco"] = new(Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), empty, empty, 400m)
            }, new Dictionary<string, int> { ["electroco"] = 1 }, 120, 0, 60, 10, 256, 15,
            4, 7, null, "synthetic analyzer selftest");
        var manifest = new RunManifest("sample-run", config, "sample-accounts", start, start,
            start.AddSeconds(60), start.AddSeconds(70), 6000, 0, "sample", "sample", 1, 0, 0);
        var records = Enumerable.Range(0, 60).SelectMany(second => Enumerable.Range(0, 100)
            .Select(index => new CompletionRecord("sample-run", $"sample-run-{second:D2}-{index:D3}",
                $"PL-{second:D2}-{index:D3}",
                "electroco", "Completed", start.AddSeconds(second).AddMilliseconds(100),
                start.AddSeconds(second).AddMilliseconds(500), true, true, 0,
                start.AddSeconds(70)))).ToList();
        records.Add(records[0]);
        records.Add(records[0] with
        {
            PaymentReference = "PL-OUTSIDE",
            IdempotencyKey = "sample-run-outside",
            CompletedAtUtc = start.AddSeconds(60)
        });
        var pass = Analyze(manifest, [], records);
        if (!pass.MeetsNfr2 || pass.UniqueCompletionsInWindow != 6000 ||
            pass.DuplicateCompletionRows != 1 || pass.CompletionBuckets.Any(count => count != 100))
            throw new InvalidOperationException("The 60-bucket uniqueness sample failed.");
        records.RemoveAt(3_150);
        if (Analyze(manifest, [], records).MeetsNfr2)
            throw new InvalidOperationException("A missing completion did not fail the target.");
        records.Insert(3_150, records[0] with
        {
            PaymentReference = "PL-BAD-LEDGER",
            IdempotencyKey = "sample-run-bad-ledger",
            LedgerCommitted = false
        });
        if (Analyze(manifest, [], records).MeetsNfr2)
            throw new InvalidOperationException("Uncommitted financial effects were counted.");
        Console.WriteLine("SAMPLE_ONLY 60 buckets x 100 unique committed completions; " +
            "duplicate ignored, missing bucket and missing ledger fail.");
    }

    private static double? Percentile(double[] values, double quantile)
    {
        if (values.Length == 0) return null;
        Array.Sort(values);
        return values[Math.Clamp((int)Math.Ceiling(values.Length * quantile) - 1, 0, values.Length - 1)];
    }

    private static bool KnownStatus(string status) => status is "Initiated" or "FundsHeld" or
        "SentToBiller" or "Unknown" or "Completed" or "Failed" or "Refunded" or "Rejected";

    private static bool IsPending(string status) => status is "Initiated" or "FundsHeld" or
        "SentToBiller" or "Unknown";

    private static async Task<List<T>> ReadLinesAsync<T>(string path)
    {
        var rows = new List<T>();
        foreach (var line in await File.ReadAllLinesAsync(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            rows.Add(JsonSerializer.Deserialize<T>(line, Program.Json) ??
                throw new InvalidDataException($"An evidence row in {path} is empty."));
        }
        return rows;
    }
}
