using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;

namespace PayLink.Integration.Contracts.Interfaces;

public interface IBillerIntegrationApi
{
    Task<Result<IntegrationCapabilities>> GetCapabilitiesAsync(
        GetCapabilitiesQuery query, CancellationToken cancellationToken = default);

    Task<Result<Availability>> GetAvailabilityAsync(
        GetAvailabilityQuery query, CancellationToken cancellationToken = default);

    Task<Result<BillerInquiryResult>> InquireAsync(
        BillerInquiryQuery query, CancellationToken cancellationToken = default);

    Task<Result<OutcomeEvidence>> QueryStatusAsync(
        QueryStatusQuery query, CancellationToken cancellationToken = default);

    Task<Result<OutcomeEvidence>> GetEvidenceAsync(
        GetEvidenceQuery query, CancellationToken cancellationToken = default);

    Task<Result<Page<OutcomeEvidence>>> GetBillerHistoryAsync(
        GetBillerHistoryQuery query, CancellationToken cancellationToken = default);

    Task<Result<SettlementImportResult>> ImportSettlementAsync(
        ImportSettlementCommand command, CancellationToken cancellationToken = default);

    Task<Result<SettlementPage>> GetSettlementAsync(
        GetSettlementQuery query, CancellationToken cancellationToken = default);
}
