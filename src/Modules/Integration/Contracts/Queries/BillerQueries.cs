using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Integration.Contracts.Queries;

public sealed record GetCapabilitiesQuery(ServiceKey Service);

public sealed record GetAvailabilityQuery(Guid BillerId);

public sealed record BillerInquiryQuery(ServiceKey Service, ValidatedInputs Inputs, string CorrelationId);

public sealed record QueryStatusQuery(
    string PaymentReference, ServiceKey Service, string? OriginalExternalReference, string CorrelationId);

public sealed record GetEvidenceQuery(Guid EvidenceId);

// Order by ReceivedAtUtc descending, then EvidenceId descending.
public sealed record GetBillerHistoryQuery(string PaymentReference, PageRequest Page);

// Order by source row ID within the immutable import snapshot.
public sealed record GetSettlementQuery(Guid ImportId, PageRequest Page);
