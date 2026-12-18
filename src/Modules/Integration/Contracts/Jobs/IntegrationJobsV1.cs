using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Integration.Contracts.Jobs;

public sealed record StatusCheckDueV1(string PaymentReference, ServiceKey Service,
    DateTimeOffset UnknownSinceUtc, int Slot);

public sealed record ConfirmationDeadlineDueV1(string PaymentReference, ServiceKey Service);
