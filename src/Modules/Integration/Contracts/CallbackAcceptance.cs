using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.DTOs;

namespace PayLink.Integration.Contracts;

// Presentation authenticates and normalizes the callback before it reaches this port.
// Keep wire payloads, signatures and credentials inside the module's presentation boundary.
internal interface ICallbackAcceptance
{
    Task<Result<CallbackAck>> AcceptCallbackAsync(
        OutcomeEvidence evidence, CancellationToken cancellationToken = default);
}

internal sealed record CallbackAck(Guid EvidenceId, bool IsDuplicate);
