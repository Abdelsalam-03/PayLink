using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.AccountsWallet.Contracts.DTOs;

public enum VerificationLevel
{
    Unverified,
    Basic,
    Verified
}

public enum VerificationRequestStatus
{
    Pending,
    Approved,
    Rejected
}

public enum VerificationDecision
{
    Approve,
    Reject
}

public sealed record AccountRegistration(Guid AccountId, VerificationLevel Level, bool MobileVerified);

public sealed record VerificationResult(
    Guid AccountId,
    VerificationLevel Level,
    bool MobileVerified,
    Guid? VerificationRequestId,
    VerificationRequestStatus? RequestStatus,
    string? Reason);

public sealed record AuthSession(string AccessToken, DateTimeOffset ExpiresAtUtc, ActorRole Role)
{
    public override string ToString() => nameof(AuthSession);
}

public sealed record AccountSnapshot(
    Guid AccountId,
    ActorRole Role,
    bool IsActive,
    VerificationLevel VerificationLevel,
    bool MobileVerified,
    string? MobileNumber,
    string? PushContactReference,
    string? ProtectedContactReference,
    long Version);
