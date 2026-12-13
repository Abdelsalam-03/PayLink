using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Application;

internal sealed class BillerIntegrationApi(ElectroCoV1Configuration configuration, ElectroCoV1Adapter electroCo,
    AquaCoConfiguration aquaConfiguration, AquaCoAdapter aquaCo,
    IServiceProvider services)
    : IBillerIntegrationApi
{
    private ExecutionRepository Repository => services.GetRequiredService<ExecutionRepository>();
    private ITransactionCoordinator Coordinator => services.GetRequiredService<ITransactionCoordinator>();

    public Task<Result<IntegrationCapabilities>> GetCapabilitiesAsync(
        GetCapabilitiesQuery query, CancellationToken cancellationToken = default)
    {
        var registered = configuration.Service == query.Service || aquaConfiguration.Service == query.Service;
        return Task.FromResult(Result<IntegrationCapabilities>.Success(
            new IntegrationCapabilities(registered, registered, registered, BillerCallbackMode.None), NewCorrelationId()));
    }

    public async Task<Result<Availability>> GetAvailabilityAsync(
        GetAvailabilityQuery query, CancellationToken cancellationToken = default)
    {
        var status = configuration.Service?.BillerId == query.BillerId
            ? await electroCo.ProbeAsync(cancellationToken)
            : aquaConfiguration.Service?.BillerId == query.BillerId
                ? await aquaCo.ProbeAsync(cancellationToken)
                : BillerAvailabilityStatus.Unavailable;
        return Result<Availability>.Success(new Availability(status, DateTimeOffset.UtcNow), NewCorrelationId());
    }

    public Task<Result<BillerInquiryResult>> InquireAsync(
        BillerInquiryQuery query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query.CorrelationId))
        {
            return Task.FromResult(Result<BillerInquiryResult>.Failure(ErrorCode.InvalidInput, NewCorrelationId()));
        }

        if (configuration.Service == query.Service)
        {
            return electroCo.InquireAsync(query, cancellationToken);
        }

        return aquaConfiguration.Service == query.Service
            ? aquaCo.InquireAsync(query, cancellationToken)
            : Task.FromResult(Result<BillerInquiryResult>.Failure(ErrorCode.BillerUnavailable, query.CorrelationId));
    }

    public async Task<Result<OutcomeEvidence>> QueryStatusAsync(
        QueryStatusQuery query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query.CorrelationId) || string.IsNullOrWhiteSpace(query.PaymentReference))
        {
            return Result<OutcomeEvidence>.Failure(ErrorCode.InvalidInput,
                string.IsNullOrWhiteSpace(query.CorrelationId) ? NewCorrelationId() : query.CorrelationId);
        }

        if (configuration.Service != query.Service && aquaConfiguration.Service != query.Service)
        {
            return Result<OutcomeEvidence>.Failure(ErrorCode.BillerUnavailable, query.CorrelationId);
        }

        var expectedPrincipal = await Coordinator.ExecuteAsync(async (transaction, ct) =>
            TransactionDecision<Money?>.Commit(await Repository.GetExpectedPrincipalAsync(
                query.PaymentReference, query.Service, transaction, ct)), cancellationToken);
        if (expectedPrincipal is null)
        {
            return Result<OutcomeEvidence>.Failure(ErrorCode.NotFound, query.CorrelationId);
        }

        var evidence = aquaConfiguration.Service == query.Service
            ? await aquaCo.QueryStatusAsync(query, expectedPrincipal, cancellationToken)
            : await electroCo.QueryStatusAsync(query, expectedPrincipal, cancellationToken);
        return Result<OutcomeEvidence>.Success(evidence, query.CorrelationId);
    }

    public async Task<Result<OutcomeEvidence>> GetEvidenceAsync(GetEvidenceQuery query,
        CancellationToken cancellationToken = default)
    {
        var evidence = await Coordinator.ExecuteAsync(async (transaction, ct) =>
            TransactionDecision<OutcomeEvidence?>.Commit(await Repository.GetEvidenceAsync(
                query.EvidenceId, transaction, ct)), cancellationToken);
        return evidence is null
            ? Result<OutcomeEvidence>.Failure(ErrorCode.NotFound, NewCorrelationId())
            : Result<OutcomeEvidence>.Success(evidence, evidence.CorrelationId);
    }

    public Task<Result<Page<OutcomeEvidence>>> GetBillerHistoryAsync(
        GetBillerHistoryQuery query, CancellationToken cancellationToken = default) =>
        UnavailableAsync<Page<OutcomeEvidence>>();

    public Task<Result<SettlementImportResult>> ImportSettlementAsync(
        ImportSettlementCommand command, CancellationToken cancellationToken = default) =>
        UnavailableAsync<SettlementImportResult>(
            string.IsNullOrWhiteSpace(command.CorrelationId) ? NewCorrelationId() : command.CorrelationId);

    public Task<Result<SettlementPage>> GetSettlementAsync(
        GetSettlementQuery query, CancellationToken cancellationToken = default) =>
        UnavailableAsync<SettlementPage>();

    private static Task<Result<T>> UnavailableAsync<T>(string? correlationId = null) =>
        Task.FromResult(Result<T>.Failure(ErrorCode.TransientInfrastructureError, correlationId ?? NewCorrelationId()));

    private static string NewCorrelationId() => Guid.NewGuid().ToString("N");
}
