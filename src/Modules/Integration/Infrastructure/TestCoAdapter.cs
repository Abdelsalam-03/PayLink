using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;

namespace PayLink.Integration.Infrastructure;

// TestCo uses ElectroCo v1's REST/JSON wire protocol, so one protocol mapping is reused.
internal sealed class TestCoAdapter(HttpClient client) : IBillerProviderAdapter
{
    private readonly ElectroCoV1Adapter protocol = new(client);

    public Task<Result<BillerInquiryResult>> InquireAsync(BillerInquiryQuery query,
        CancellationToken cancellationToken) => protocol.InquireAsync(query, cancellationToken);

    public Task<BillerAvailabilityStatus> ProbeAsync(CancellationToken cancellationToken) =>
        protocol.ProbeAsync(cancellationToken);

    public Task<OutcomeEvidence> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken) =>
        protocol.ExecuteAsync(request, cancellationToken);

    public Task<OutcomeEvidence> QueryStatusAsync(QueryStatusQuery query, Money? expectedPrincipal,
        CancellationToken cancellationToken) => protocol.QueryStatusAsync(query, expectedPrincipal, cancellationToken);
}
