namespace PayLink.AccountsWallet.Contracts.Events;

public sealed record VerificationRequestedV1(
    Guid VerificationRequestId, string RecipientReference, string ProtectedTemplateDataReference);
