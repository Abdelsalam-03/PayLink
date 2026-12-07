using PayLink.Integration.Contracts.DTOs;

namespace PayLink.Integration.Contracts.Events;

public sealed record BillerOutcomeObservedV1(OutcomeEvidence Evidence);

public sealed record SettlementReadyV1(
    Guid ImportId,
    Guid BillerId,
    DateOnly CairoDay,
    string Checksum,
    bool IsComplete,
    DateTimeOffset ReceivedAtUtc);
