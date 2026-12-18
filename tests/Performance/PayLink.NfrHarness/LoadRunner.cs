using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PayLink.NfrHarness;

internal static class LoadRunner
{
    internal static async Task SelfTestAsync()
    {
        var inquiryBody = JsonDocument.Parse("""{"account":"$accountId","inputs":"$inputs"}""")
            .RootElement.Clone();
        var confirmBody = JsonDocument.Parse("""{"quote":"$quote","operation":"$idempotencyKey"}""")
            .RootElement.Clone();
        var inputs = JsonDocument.Parse("""{"meterNumber":"0012345678"}""").RootElement.Clone();
        var beneficiary = JsonDocument.Parse("{}").RootElement.Clone();
        var config = new HarnessConfig("sample-only", "http://example.test/", "/health/ready",
            "/inquire", "/confirm", "/value", "/value/total/amount", "/value/paymentReference",
            "/value/status", inquiryBody, confirmBody,
            new Dictionary<string, BillerConfig>
            {
                ["electroco"] = new(Guid.NewGuid().ToString(), Guid.NewGuid().ToString(),
                    inputs, beneficiary, 400m)
            }, new Dictionary<string, int> { ["electroco"] = 1 }, 100, 0, 60, 0,
            256, 15, 4, 7, null, "synthetic HTTP workflow selftest");
        var handler = new SampleHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri(config.BaseUrl) };
        var account = new AccountFixture("fixture-1", "local-sample-token", "Verified", 400m);
        var attempt = await SendPaymentAsync(client, config,
            new PlannedAttempt(0, "electroco", account, 0, "sample-operation"), DateTimeOffset.UtcNow);
        if (attempt.Error is not null || attempt.PaymentReference != "PL-SAMPLE-1" || handler.Calls != 2)
            throw new InvalidOperationException("The sample inquiry/confirmation workflow failed.");
        Console.WriteLine("SAMPLE_ONLY two HTTP workflow steps rendered and parsed with a fake handler.");
    }

    internal static async Task RunAsync(string configPath, string accountsPath, string outputDirectory)
    {
        var config = JsonSerializer.Deserialize<HarnessConfig>(await File.ReadAllTextAsync(configPath), Program.Json)
            ?? throw new InvalidDataException("The profile configuration is empty.");
        Validate(config);
        var accounts = await ReadAccountsAsync(accountsPath);
        if (accounts.Count < 2) throw new InvalidDataException("A separate preflight account is required.");
        var runKey = "NFR-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) +
            "-" + Guid.NewGuid().ToString("N")[..8];
        var plan = Plan(config, accounts.Skip(1).ToArray(), runKey);
        var accountFingerprint = string.Join('\n', accounts.OrderBy(item => item.AccountId, StringComparer.Ordinal)
            .Select(item => $"{item.AccountId}|{item.Tier}|" +
                item.AvailableEgp.ToString("0.00", CultureInfo.InvariantCulture)));
        var accountHash = Convert.ToHexStringLower(SHA256.HashData(
            Encoding.UTF8.GetBytes(accountFingerprint)));

        using var handler = new SocketsHttpHandler { MaxConnectionsPerServer = config.MaxInFlight };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(config.BaseUrl),
            Timeout = TimeSpan.FromSeconds(config.RequestTimeoutSeconds)
        };
        using var ready = await client.GetAsync(config.ReadyPath);
        if (!ready.IsSuccessStatusCode)
            throw new InvalidOperationException($"Readiness returned HTTP {(int)ready.StatusCode}; no load was sent.");

        var preflightBiller = config.Weights.Keys.Order(StringComparer.Ordinal).First();
        var preflight = await SendPaymentAsync(client, config,
            new PlannedAttempt(-1, preflightBiller, accounts[0], 0, runKey + "-PREFLIGHT"),
            DateTimeOffset.UtcNow);
        if (preflight.PaymentReference is null || preflight.Error is not null)
            throw new InvalidOperationException($"Payment preflight failed: {preflight.Error ??
                $"inquiry HTTP {preflight.InquiryHttpStatus}, confirmation HTTP {preflight.ConfirmHttpStatus}"}. " +
                "Check the Payments routes, fixture identity/funds, and admission rules.");

        var startedAt = DateTimeOffset.UtcNow;
        var measureStart = startedAt.AddSeconds(config.WarmupSeconds);
        var measureEnd = measureStart.AddSeconds(60);
        var drainEnd = measureEnd.AddSeconds(config.DrainSeconds);
        var results = new ConcurrentBag<AttemptRecord>();
        results.Add(preflight);
        var running = new List<Task>(config.MaxInFlight);
        using var permits = new SemaphoreSlim(config.MaxInFlight);
        var timer = Stopwatch.StartNew();
        var generatorRejected = 0;

        foreach (var attempt in plan)
        {
            var wait = TimeSpan.FromSeconds(attempt.DueSeconds) - timer.Elapsed;
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            if (!permits.Wait(0))
            {
                Interlocked.Increment(ref generatorRejected);
                results.Add(new AttemptRecord(attempt.Index, attempt.Biller, Hash(attempt.Account.AccountId),
                    attempt.IdempotencyKey, startedAt.AddSeconds(attempt.DueSeconds), null, null, null,
                    null, null, null, null, null, "GENERATOR_OVERLOAD"));
                continue;
            }
            running.Add(SendAndReleaseAsync(attempt));
        }
        await Task.WhenAll(running);
        var remainingDrain = drainEnd - DateTimeOffset.UtcNow;
        if (remainingDrain > TimeSpan.Zero) await Task.Delay(remainingDrain);

        var process = Process.GetCurrentProcess();
        var manifest = new RunManifest(runKey, config, accountHash, startedAt, measureStart, measureEnd,
            drainEnd, plan.Count, generatorRejected, Environment.Version.ToString(),
            RuntimeInformation.OSDescription, Environment.ProcessorCount,
            process.TotalProcessorTime.TotalSeconds, process.PeakWorkingSet64);
        Directory.CreateDirectory(outputDirectory);
        await File.WriteAllTextAsync(Path.Combine(outputDirectory, "run.json"),
            JsonSerializer.Serialize(manifest, Program.Json));
        await File.WriteAllLinesAsync(Path.Combine(outputDirectory, "attempts.jsonl"),
            results.OrderBy(item => item.Index).Select(item => JsonSerializer.Serialize(item, Program.LineJson)));
        Console.WriteLine($"runKey={runKey} profile={config.Name} planned={plan.Count} " +
            $"generatorRejected={generatorRejected} measureStart={measureStart:O} measureEnd={measureEnd:O}");
        Console.WriteLine("HTTP attempts are recorded. Export committed completions, then run analyze.");

        async Task SendAndReleaseAsync(PlannedAttempt attempt)
        {
            try
            {
                results.Add(await SendPaymentAsync(client, config, attempt,
                    startedAt.AddSeconds(attempt.DueSeconds)));
            }
            finally
            {
                permits.Release();
            }
        }
    }

    private static List<PlannedAttempt> Plan(HarnessConfig config, IReadOnlyList<AccountFixture> accounts,
        string runKey)
    {
        var count = checked(config.ArrivalRate * (config.WarmupSeconds + 60));
        var totalWeight = config.Weights.Values.Sum();
        var random = new Random(config.Seed);
        var selected = new Dictionary<string, Queue<double>>(StringComparer.Ordinal);
        var budgets = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var plan = new List<PlannedAttempt>(count);
        for (var index = 0; index < count; index++)
        {
            var account = accounts[index % accounts.Count];
            var due = (double)index / config.ArrivalRate;
            if (!selected.TryGetValue(account.AccountId, out var prior))
                selected[account.AccountId] = prior = new Queue<double>();
            while (prior.Count > 0 && prior.Peek() <= due - 60) prior.Dequeue();
            if (prior.Count >= config.MaxAccountUsesPerRollingMinute)
                throw new InvalidDataException($"Account fixture capacity is insufficient: {account.AccountId} " +
                    "would exceed its rolling-minute use cap.");
            prior.Enqueue(due);

            var draw = random.Next(totalWeight);
            string? biller = null;
            foreach (var weight in config.Weights.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                draw -= weight.Value;
                if (draw < 0) { biller = weight.Key; break; }
            }
            if (biller is null) throw new InvalidOperationException("The traffic mix has no biller.");
            budgets[account.AccountId] = budgets.GetValueOrDefault(account.AccountId) +
                config.Billers[biller].MaxQuotedTotalEgp;
            if (budgets[account.AccountId] > account.AvailableEgp)
                throw new InvalidDataException($"Account fixture {account.AccountId} lacks the declared " +
                    "balance for the planned workload.");
            plan.Add(new PlannedAttempt(index, biller, account, due, $"{runKey}-{index:D8}"));
        }
        return plan;
    }

    private static async Task<AttemptRecord> SendPaymentAsync(HttpClient client, HarnessConfig config,
        PlannedAttempt attempt, DateTimeOffset scheduled)
    {
        DateTimeOffset? inquiryStart = null, inquiryEnd = null, confirmStart = null, confirmEnd = null;
        int? inquiryStatus = null, confirmStatus = null;
        string? paymentReference = null, reportedStatus = null, error = null;
        try
        {
            var biller = config.Billers[attempt.Biller];
            var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
            {
                ["accountId"] = JsonValue.Create(attempt.Account.AccountId),
                ["billerId"] = JsonValue.Create(biller.BillerId),
                ["serviceId"] = JsonValue.Create(biller.ServiceId),
                ["idempotencyKey"] = JsonValue.Create(attempt.IdempotencyKey)
            };
            values["inputs"] = Render(biller.Inputs, values);
            values["beneficiary"] = Render(biller.Beneficiary, values);
            inquiryStart = DateTimeOffset.UtcNow;
            var inquiry = await PostAsync(client, config.InquiryPath, config.InquiryBody, values,
                attempt.Account.Token);
            inquiryEnd = DateTimeOffset.UtcNow;
            inquiryStatus = inquiry.Status;
            if (inquiry.Status is < 200 or >= 300) { error = $"INQUIRY_HTTP_{inquiry.Status}"; return Record(); }
            values["quote"] = Pointer(inquiry.Body, config.QuotePointer)?.DeepClone() ??
                throw new InvalidDataException("The inquiry response has no accepted quote.");
            var totalNode = Pointer(inquiry.Body, config.QuoteTotalPointer);
            if (!decimal.TryParse(totalNode?.ToString(), NumberStyles.Number,
                    CultureInfo.InvariantCulture, out var quotedTotal) ||
                quotedTotal <= 0 || quotedTotal > biller.MaxQuotedTotalEgp ||
                quotedTotal > attempt.Account.AvailableEgp)
                throw new InvalidDataException("The quote exceeds the fixture's declared limit or balance.");

            confirmStart = DateTimeOffset.UtcNow;
            var confirmation = await PostAsync(client, config.ConfirmPath, config.ConfirmBody, values,
                attempt.Account.Token);
            confirmEnd = DateTimeOffset.UtcNow;
            confirmStatus = confirmation.Status;
            if (confirmation.Status is < 200 or >= 300)
            {
                error = $"CONFIRM_HTTP_{confirmation.Status}";
                return Record();
            }
            paymentReference = Pointer(confirmation.Body, config.PaymentReferencePointer)?.ToString();
            reportedStatus = Pointer(confirmation.Body, config.PaymentStatusPointer)?.ToString();
            if (string.IsNullOrWhiteSpace(paymentReference)) error = "MISSING_PAYMENT_REFERENCE";
        }
        catch (HttpRequestException) { error = "HTTP_TRANSPORT"; }
        catch (TaskCanceledException) { error = "HTTP_TIMEOUT"; }
        catch (InvalidDataException) { error = "INVALID_FIXTURE_OR_RESPONSE"; }
        catch (JsonException) { error = "INVALID_JSON_RESPONSE"; }
        return Record();

        AttemptRecord Record() => new(attempt.Index, attempt.Biller, Hash(attempt.Account.AccountId),
            attempt.IdempotencyKey, scheduled, inquiryStart, inquiryEnd, inquiryStatus, confirmStart,
            confirmEnd, confirmStatus, paymentReference, reportedStatus, error);
    }

    private static async Task<(int Status, JsonNode? Body)> PostAsync(HttpClient client, string path,
        JsonElement template, IReadOnlyDictionary<string, JsonNode?> values, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent(Render(template, values)?.ToJsonString() ?? "null",
            Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode,
            !response.IsSuccessStatusCode || string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text));
    }

    private static JsonNode? Render(JsonElement element, IReadOnlyDictionary<string, JsonNode?> values) =>
        element.ValueKind switch
        {
            JsonValueKind.Object => RenderObject(element, values),
            JsonValueKind.Array => RenderArray(element, values),
            JsonValueKind.String when element.GetString() is { } text && text.StartsWith('$') =>
                values.TryGetValue(text[1..], out var value) ? value?.DeepClone() :
                    throw new InvalidDataException($"Unknown template value {text}."),
            _ => JsonNode.Parse(element.GetRawText())
        };

    private static JsonObject RenderObject(JsonElement element, IReadOnlyDictionary<string, JsonNode?> values)
    {
        var result = new JsonObject();
        foreach (var field in element.EnumerateObject()) result[field.Name] = Render(field.Value, values);
        return result;
    }

    private static JsonArray RenderArray(JsonElement element, IReadOnlyDictionary<string, JsonNode?> values)
    {
        var result = new JsonArray();
        foreach (var item in element.EnumerateArray()) result.Add(Render(item, values));
        return result;
    }

    private static JsonNode? Pointer(JsonNode? root, string pointer)
    {
        if (!pointer.StartsWith('/')) throw new InvalidDataException("JSON pointers must start with /.");
        foreach (var raw in pointer[1..].Split('/'))
        {
            var part = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            root = root switch
            {
                JsonObject obj => obj[part],
                JsonArray array when int.TryParse(part, out var index) && index >= 0 && index < array.Count =>
                    array[index],
                _ => null
            };
        }
        return root;
    }

    private static async Task<List<AccountFixture>> ReadAccountsAsync(string path)
    {
        var accounts = new List<AccountFixture>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in await File.ReadAllLinesAsync(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var account = JsonSerializer.Deserialize<AccountFixture>(line, Program.Json) ??
                throw new InvalidDataException("An account fixture row is empty.");
            if (string.IsNullOrWhiteSpace(account.AccountId) || !ids.Add(account.AccountId) ||
                string.IsNullOrWhiteSpace(account.Token) || account.Token.Contains("OWNER", StringComparison.Ordinal) ||
                account.Tier is not ("Basic" or "Verified") ||
                account.AvailableEgp <= 0)
                throw new InvalidDataException("Account fixtures need unique synthetic IDs, tokens, " +
                    "tiers, and positive available EGP.");
            accounts.Add(account);
        }
        return accounts;
    }

    private static void Validate(HarnessConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.Name) ||
            string.IsNullOrWhiteSpace(config.StackDescription) ||
            config.StackDescription.Contains("OWNER", StringComparison.Ordinal) ||
            !Uri.TryCreate(config.BaseUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") ||
            !config.ReadyPath.StartsWith('/') || !config.InquiryPath.StartsWith('/') ||
            !config.ConfirmPath.StartsWith('/') || config.InquiryPath.Contains("OWNER", StringComparison.Ordinal) ||
            config.ConfirmPath.Contains("OWNER", StringComparison.Ordinal) ||
            !config.QuotePointer.StartsWith('/') || !config.QuoteTotalPointer.StartsWith('/') ||
            !config.PaymentReferencePointer.StartsWith('/') || !config.PaymentStatusPointer.StartsWith('/') ||
            config.InquiryBody.ValueKind != JsonValueKind.Object ||
            config.ConfirmBody.ValueKind != JsonValueKind.Object ||
            config.ArrivalRate < 100 || config.MeasureSeconds != 60 || config.WarmupSeconds < 0 ||
            config.DrainSeconds < 0 || config.MaxInFlight <= 0 || config.RequestTimeoutSeconds <= 0 ||
            config.MaxAccountUsesPerRollingMinute <= 0 || config.Weights.Count == 0 ||
            config.Weights.Any(item => item.Value <= 0 || !config.Billers.ContainsKey(item.Key)) ||
            config.Billers.Values.Any(item => item.MaxQuotedTotalEgp <= 0 ||
                !Guid.TryParse(item.BillerId, out var billerId) || billerId == Guid.Empty ||
                !Guid.TryParse(item.ServiceId, out var serviceId) || serviceId == Guid.Empty ||
                item.Inputs.ValueKind != JsonValueKind.Object ||
                item.Beneficiary.ValueKind != JsonValueKind.Object ||
                item.ExpectedCallbackDelaySeconds < 0) ||
            config.FaultedBiller is not null && !config.Weights.ContainsKey(config.FaultedBiller))
            throw new InvalidDataException("The profile has invalid routes, billers, funding bounds, " +
                "traffic rate, or timing.");
        var callbackDelay = config.Weights.Keys.Max(name => config.Billers[name].ExpectedCallbackDelaySeconds);
        if (config.WarmupSeconds < callbackDelay)
            throw new InvalidDataException("Warm-up must cover the configured callback delay.");
    }

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    private sealed class SampleHandler : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            if (request.Headers.Authorization?.Parameter != "local-sample-token")
                throw new InvalidOperationException("The fixture token was not sent.");
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var path = request.RequestUri?.AbsolutePath;
            if (path == "/inquire" && body.Contains("fixture-1", StringComparison.Ordinal) &&
                body.Contains("0012345678", StringComparison.Ordinal))
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"value":{"total":{"amount":400}}}""",
                        Encoding.UTF8, "application/json")
                };
            if (path == "/confirm" && body.Contains("sample-operation", StringComparison.Ordinal) &&
                body.Contains("\"amount\":400", StringComparison.Ordinal))
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"value":{"paymentReference":"PL-SAMPLE-1","status":"Processing"}}""",
                        Encoding.UTF8, "application/json")
                };
            throw new InvalidOperationException("The sample request did not match its template.");
        }
    }
}
