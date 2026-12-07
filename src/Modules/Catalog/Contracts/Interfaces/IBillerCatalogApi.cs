using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Catalog.Contracts.Commands;
using PayLink.Catalog.Contracts.DTOs;
using PayLink.Catalog.Contracts.Queries;

namespace PayLink.Catalog.Contracts.Interfaces;

public interface IBillerCatalogApi
{
    Task<Result<Page<BillerSummary>>> ListBillersAsync(
        ListBillersQuery query, CancellationToken cancellationToken = default);

    Task<Result<Page<ServiceDescriptor>>> ListServicesAsync(
        ListServicesQuery query, CancellationToken cancellationToken = default);

    // Confirmation can read the current catalog version in the caller's transaction.
    Task<Result<ServiceDescriptor>> GetServiceAsync(
        GetServiceQuery query, ITransactionContext? transaction = null, CancellationToken cancellationToken = default);

    Task<Result<InputSchema>> GetInputSchemaAsync(
        GetInputSchemaQuery query, CancellationToken cancellationToken = default);

    Task<Result<InputValidationResult>> ValidateInputsAsync(
        ValidateInputsQuery query, CancellationToken cancellationToken = default);

    Task<Result<BillerSummary>> UpsertBillerAsync(
        UpsertBillerCommand command, CancellationToken cancellationToken = default);

    Task<Result<ServiceDescriptor>> UpsertServiceAsync(
        UpsertServiceCommand command, CancellationToken cancellationToken = default);

    Task<Result<BillerSummary>> SetBillerAvailabilityAsync(
        SetBillerAvailabilityCommand command, CancellationToken cancellationToken = default);

    Task<Result<ServiceDescriptor>> SetServiceAvailabilityAsync(
        SetServiceAvailabilityCommand command, CancellationToken cancellationToken = default);
}
