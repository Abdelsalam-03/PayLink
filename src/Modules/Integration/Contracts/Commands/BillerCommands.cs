using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Integration.Contracts.DTOs;

namespace PayLink.Integration.Contracts.Commands;

public sealed record ExecutionRequest(
    string PaymentReference,
    ServiceKey Service,
    string BillReference,
    ValidatedInputs Inputs,
    Money Principal,
    ActorContext Actor,
    Guid IntentId);

public sealed record DispatchClaimedPaymentCommand(NewlyAcquiredExecutionClaim Authorization, ExecutionRequest Request);

public sealed record ScheduleStatusQueriesCommand(
    string PaymentReference, ServiceKey Service, DateTimeOffset UnknownSinceUtc, ActorContext Actor);

public sealed record ImportSettlementCommand(
    Guid BillerId, DateOnly CairoDay, string SourceReference, string CorrelationId);
