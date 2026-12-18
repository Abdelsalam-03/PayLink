using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Integration.Contracts;

// Presentation authenticates and normalizes the callback before it reaches this port.
// Keep wire payloads, signatures and credentials inside the module's presentation boundary.
internal enum CallbackDecision { Accepted, Duplicate, Conflict, Unmatched }

internal sealed record TopUpNetCallback(string EventId, string ClientRef, string ProviderRef,
    BillerOutcome Outcome, Money Principal, string? FailureCode, string BodyHash);

internal interface ICallbackAcceptance
{
    Task<CallbackDecision> AcceptCallbackAsync(
        TopUpNetCallback callback, CancellationToken cancellationToken = default);
}
