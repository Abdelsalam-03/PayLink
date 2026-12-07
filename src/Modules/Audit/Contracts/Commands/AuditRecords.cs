using PayLink.Audit.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Audit.Contracts.Commands;

public sealed record FinancialAuditRecord(
    Guid FinancialTransactionId,
    Guid MovementId,
    ActorIdentity InitiatingActor,
    ActorIdentity ExecutingActor,
    FinancialAccountReference Sender,
    FinancialAccountReference Receiver,
    Money Amount,
    string Purpose,
    DateTimeOffset OccurredAtUtc,
    string? CorrelationId,
    string? PaymentReference);

public sealed record AdministrativeAuditRecord(
    ActorIdentity Actor,
    AuditTarget Target,
    string Action,
    AuditPropertySnapshot? Before,
    AuditPropertySnapshot? After,
    string Reason,
    DateTimeOffset OccurredAtUtc,
    string CorrelationId);

public sealed record SecurityOrLifecycleAuditRecord(
    ActorIdentity Actor,
    string Action,
    AuditTarget? Target,
    string? PaymentReference,
    DateTimeOffset OccurredAtUtc,
    string Reason,
    string CorrelationId);
