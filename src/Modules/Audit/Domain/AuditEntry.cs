using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Audit.Domain;

internal sealed record AuditEntry(
    AuditId AuditId,
    AuditCategory Category,
    ActorIdentity Actor,
    string Action,
    AuditTarget? Target,
    string? PaymentReference,
    DateTimeOffset OccurredAtUtc,
    string? Reason,
    string? CorrelationId,
    FinancialAuditView? Financial,
    AdministrativeAuditView? Administrative)
{
    public static AuditEntry CreateFinancial(FinancialAuditRecord record)
    {
        var financialView = new FinancialAuditView(
            record.FinancialTransactionId,
            record.MovementId,
            record.InitiatingActor,
            record.Sender,
            record.Receiver,
            record.Amount,
            record.Purpose);

        return new AuditEntry(
            new AuditId(Guid.NewGuid()),
            AuditCategory.Financial,
            record.ExecutingActor,
            "FinancialMovement",
            new AuditTarget("FinancialTransaction", record.FinancialTransactionId.ToString()),
            record.PaymentReference,
            record.OccurredAtUtc,
            record.Purpose,
            record.CorrelationId,
            financialView,
            null);
    }

    public static AuditEntry CreateAdministrative(AdministrativeAuditRecord record) =>
        new(
            new AuditId(Guid.NewGuid()),
            AuditCategory.Administrative,
            record.Actor,
            record.Action,
            record.Target,
            null,
            record.OccurredAtUtc,
            record.Reason,
            record.CorrelationId,
            null,
            new AdministrativeAuditView(record.Before, record.After));

    public static AuditEntry CreateSecurityOrLifecycle(SecurityOrLifecycleAuditRecord record) =>
        new(
            new AuditId(Guid.NewGuid()),
            AuditCategory.SecurityOrLifecycle,
            record.Actor,
            record.Action,
            record.Target,
            record.PaymentReference,
            record.OccurredAtUtc,
            record.Reason,
            record.CorrelationId,
            null,
            null);

    public AuditView ToView() =>
        new(AuditId, Category, Actor, Action, Target, PaymentReference, OccurredAtUtc, Reason, CorrelationId, Financial, Administrative);
}