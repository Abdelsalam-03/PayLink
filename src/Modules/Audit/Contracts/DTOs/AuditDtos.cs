using System.Collections.Immutable;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Audit.Contracts.DTOs;

public readonly record struct AuditId(Guid Value);

public enum FinancialAccountType
{
    WalletAvailable,
    WalletHeld,
    BillerPayable,
    FeeRevenue,
    FundingClearing
}

public enum AuditCategory
{
    Financial,
    Administrative,
    SecurityOrLifecycle
}

public sealed record FinancialAccountReference(Guid AccountId, FinancialAccountType Type);

public sealed record AuditTarget(string Type, string Id);

// Producers supply explicitly selected and redacted display values.
public sealed record AuditPropertySnapshot(ImmutableDictionary<string, string> Properties);

public sealed record FinancialAuditView(
    Guid FinancialTransactionId,
    Guid MovementId,
    ActorIdentity InitiatingActor,
    FinancialAccountReference Sender,
    FinancialAccountReference Receiver,
    Money Amount,
    string Purpose);

public sealed record AdministrativeAuditView(AuditPropertySnapshot? Before, AuditPropertySnapshot? After);

public sealed record AuditView(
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
    AdministrativeAuditView? Administrative);
