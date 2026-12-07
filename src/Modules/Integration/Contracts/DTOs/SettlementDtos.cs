using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Integration.Contracts.DTOs;

public sealed record SettlementRow(
    string PaymentReference,
    Money Principal,
    BillerOutcome Outcome,
    DateTimeOffset ReceivedAtUtc,
    string SourceRowId);

public sealed record SettlementImportResult(
    Guid ImportId,
    Guid BillerId,
    DateOnly CairoDay,
    string Checksum,
    bool IsComplete,
    bool IsVerified,
    DateTimeOffset ReceivedAtUtc,
    int RowCount);

public sealed record SettlementPage(SettlementImportResult Import, Page<SettlementRow> Rows);
