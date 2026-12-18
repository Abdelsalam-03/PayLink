using System.Text.Json;

namespace PayLink.NfrHarness;

internal sealed record HarnessConfig(
    string Name,
    string BaseUrl,
    string ReadyPath,
    string InquiryPath,
    string ConfirmPath,
    string QuotePointer,
    string QuoteTotalPointer,
    string PaymentReferencePointer,
    string PaymentStatusPointer,
    JsonElement InquiryBody,
    JsonElement ConfirmBody,
    Dictionary<string, BillerConfig> Billers,
    Dictionary<string, int> Weights,
    int ArrivalRate,
    int WarmupSeconds,
    int MeasureSeconds,
    int DrainSeconds,
    int MaxInFlight,
    int RequestTimeoutSeconds,
    int MaxAccountUsesPerRollingMinute,
    int Seed,
    string? FaultedBiller,
    string? StackDescription);

internal sealed record BillerConfig(string BillerId, string ServiceId, JsonElement Inputs,
    JsonElement Beneficiary, decimal MaxQuotedTotalEgp, int ExpectedCallbackDelaySeconds = 0);

internal sealed record AccountFixture(string AccountId, string Token, string Tier, decimal AvailableEgp);

internal sealed record PlannedAttempt(int Index, string Biller, AccountFixture Account, double DueSeconds,
    string IdempotencyKey);

internal sealed record AttemptRecord(int Index, string Biller, string AccountHash, string IdempotencyKey,
    DateTimeOffset ScheduledAtUtc, DateTimeOffset? InquiryStartedAtUtc,
    DateTimeOffset? InquiryEndedAtUtc, int? InquiryHttpStatus,
    DateTimeOffset? ConfirmStartedAtUtc, DateTimeOffset? ConfirmEndedAtUtc,
    int? ConfirmHttpStatus, string? PaymentReference, string? ReportedStatus,
    string? Error);

internal sealed record RunManifest(string RunKey, HarnessConfig Config, string AccountsSha256,
    DateTimeOffset StartedAtUtc, DateTimeOffset MeasureStartUtc, DateTimeOffset MeasureEndUtc,
    DateTimeOffset DrainEndUtc, int PlannedAttempts, int GeneratorRejectedAttempts,
    string RuntimeVersion, string OsDescription, int LogicalProcessors,
    double GeneratorCpuSeconds, long GeneratorPeakBytes);

// The Payments owner supplies this JSONL from a read-only query over committed state and ledger/audit joins.
internal sealed record CompletionRecord(string RunKey, string IdempotencyKey, string PaymentReference, string Biller,
    string Status, DateTimeOffset? ConfirmedAtUtc, DateTimeOffset? CompletedAtUtc,
    bool LedgerCommitted, bool AuditCommitted, decimal HeldEgp, DateTimeOffset ObservedAtUtc);

internal sealed record BillerReport(int Planned, int InquiryFailures, int ConfirmationFailures,
    int CompletionsInWindow, int CompletionsByDrain, int NotCompletedReferences,
    Dictionary<string, int> DrainStatuses, decimal HeldEgpByDrain, double? OldestPendingSeconds,
    double? AdmissionP50Ms, double? AdmissionP95Ms, double? AdmissionP99Ms,
    double? CompletionP50Ms, double? CompletionP95Ms, double? CompletionP99Ms);

internal sealed record NfrReport(string RunKey, string Profile, string? FaultedBiller,
    string AccountsSha256, int Seed, int ArrivalRate, int WarmupSeconds, int MeasureSeconds,
    DateTimeOffset MeasureStartUtc, DateTimeOffset MeasureEndUtc, DateTimeOffset DrainEndUtc,
    int[] CompletionBuckets, int UniqueCompletionsInWindow, int DuplicateCompletionRows,
    int InvalidCompletionRows, bool MeetsNfr2, int GeneratorRejectedAttempts,
    Dictionary<string, BillerReport> Billers, string? StackDescription);
