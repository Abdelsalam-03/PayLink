using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Payments.Contracts.DTOs;

namespace PayLink.Payments.Contracts.Commands;

public sealed record ConfirmRequest(
    ActorContext Actor,
    ServiceKey Service,
    ValidatedInputs Inputs,
    Beneficiary Beneficiary,
    PaymentQuote AcceptedQuote,
    OperationKey IdempotencyKey);

public sealed record ResolveUnknownRequest(
    ActorContext Actor, string PaymentReference, Guid AuthoritativeEvidenceId, string Reason);
