using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.AccountsWallet.Contracts.Commands;

public sealed record RegisterCustomerCommand(string Name, string MobileNumber, string Password)
{
    public override string ToString() => nameof(RegisterCustomerCommand);
}

public sealed record VerifyMobileCommand(Guid AccountId, string Code)
{
    public override string ToString() => nameof(VerifyMobileCommand);
}

public sealed record ResendCodeCommand(Guid AccountId);

public sealed record LoginCommand(string MobileNumber, string Password)
{
    public override string ToString() => nameof(LoginCommand);
}

public sealed record RequestVerificationCommand(
    ActorContext Actor, Guid AccountId, string ProtectedDocumentReference);

public sealed record ReviewVerificationCommand(
    ActorContext Actor, Guid VerificationRequestId, VerificationDecision Decision, string Reason);
