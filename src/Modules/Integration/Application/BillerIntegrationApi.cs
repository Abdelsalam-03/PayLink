using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Application;

internal sealed class BillerIntegrationApi(ElectroCoV1Configuration configuration, ElectroCoV1Adapter electroCo,
    AquaCoConfiguration aquaConfiguration, AquaCoAdapter aquaCo,
    TopUpNetConfiguration topupConfiguration, TopUpNetAdapter topup,
    BillerIsolationRegistry isolation,
    IServiceProvider services)
    : IBillerIntegrationApi
{
    private ExecutionRepository Repository => services.GetRequiredService<ExecutionRepository>();
    private ITransactionCoordinator Coordinator => services.GetRequiredService<ITransactionCoordinator>();

    public Task<Result<IntegrationCapabilities>> GetCapabilitiesAsync(
        GetCapabilitiesQuery query, CancellationToken cancellationToken = default)
    {
        var registered = configuration.Service == query.Service || aquaConfiguration.Service == query.Service ||
            topupConfiguration.Service == query.Service;
        return Task.FromResult(Result<IntegrationCapabilities>.Success(
            new IntegrationCapabilities(registered, registered, registered,
                topupConfiguration.Service == query.Service ? BillerCallbackMode.Asynchronous : BillerCallbackMode.None),
            NewCorrelationId()));
    }

    public async Task<Result<Availability>> GetAvailabilityAsync(
        GetAvailabilityQuery query, CancellationToken cancellationToken = default)
    {
        var policy = configuration.Service?.BillerId == query.BillerId ? isolation.Electro :
            aquaConfiguration.Service?.BillerId == query.BillerId ? isolation.Aqua :
            topupConfiguration.Service?.BillerId == query.BillerId ? isolation.TopUp : null;
        if (policy?.IsUnavailable == true)
        {
            return Result<Availability>.Success(
                new Availability(BillerAvailabilityStatus.Unavailable, DateTimeOffset.UtcNow), NewCorrelationId());
        }

        var status = configuration.Service?.BillerId == query.BillerId
            ? await electroCo.ProbeAsync(cancellationToken)
            : aquaConfiguration.Service?.BillerId == query.BillerId
                ? await aquaCo.ProbeAsync(cancellationToken)
                : topupConfiguration.Service?.BillerId == query.BillerId
                    ? await topup.ProbeAsync(cancellationToken)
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

        if (aquaConfiguration.Service == query.Service)
        {
            return aquaCo.InquireAsync(query, cancellationToken);
        }

        return topupConfiguration.Service == query.Service
            ? topup.InquireAsync(query, cancellationToken)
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

        if (configuration.Service != query.Service && aquaConfiguration.Service != query.Service &&
            topupConfiguration.Service != query.Service)
        {
            return Result<OutcomeEvidence>.Failure(ErrorCode.BillerUnavailable, query.CorrelationId);
        }

        var expected = await Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var principal = await Repository.GetExpectedPrincipalAsync(
                query.PaymentReference, query.Service, transaction, ct);
            var external = principal is null ? null : await Repository.GetBoundExternalReferenceAsync(
                query.PaymentReference, transaction, ct);
            return TransactionDecision<(Money? Principal, string? External)>.Commit((principal, external));
        }, cancellationToken);
        if (expected.Principal is null)
        {
            return Result<OutcomeEvidence>.Failure(ErrorCode.NotFound, query.CorrelationId);
        }

        // A bound reference from the original execution/callback overrides an untrusted
        // caller hint, including for recovery after an initial timeout.
        var verifiedQuery = query with { OriginalExternalReference = expected.External ?? query.OriginalExternalReference };
        var evidence = aquaConfiguration.Service == query.Service
            ? await aquaCo.QueryStatusAsync(verifiedQuery, expected.Principal, cancellationToken)
            : topupConfiguration.Service == query.Service
                ? await topup.QueryStatusAsync(verifiedQuery, expected.Principal, cancellationToken)
                : await electroCo.QueryStatusAsync(verifiedQuery, expected.Principal, cancellationToken);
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

    public async Task<Result<Page<OutcomeEvidence>>> GetBillerHistoryAsync(
        GetBillerHistoryQuery query, CancellationToken cancellationToken = default)
    {
        var correlation = NewCorrelationId();
        if (string.IsNullOrWhiteSpace(query.PaymentReference) || query.Page is null ||
            query.Page.Limit is < 1 or > 100)
        {
            return Result<Page<OutcomeEvidence>>.Failure(ErrorCode.InvalidInput, correlation);
        }

        HistoryCursor? cursor = null;
        if (query.Page.Cursor is { } text)
        {
            try
            {
                cursor = JsonSerializer.Deserialize<HistoryCursor>(Convert.FromBase64String(text));
                if (cursor is null || cursor.EvidenceId == Guid.Empty)
                {
                    return Result<Page<OutcomeEvidence>>.Failure(ErrorCode.InvalidInput, correlation);
                }
            }
            catch (Exception error) when (error is FormatException or JsonException)
            {
                return Result<Page<OutcomeEvidence>>.Failure(ErrorCode.InvalidInput, correlation);
            }
        }

        var result = await Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var claim = await Repository.GetClaimAsync(query.PaymentReference, transaction, ct);
            var items = claim is null ? null : await Repository.GetHistoryAsync(query.PaymentReference,
                query.Page.Limit + 1, cursor?.ReceivedAtUtc, cursor?.EvidenceId, transaction, ct);
            return TransactionDecision<List<StoredHistoryRow>?>.Commit(items);
        }, cancellationToken);
        if (result is null)
        {
            return Result<Page<OutcomeEvidence>>.Failure(ErrorCode.NotFound, correlation);
        }

        var hasMore = result.Count > query.Page.Limit;
        var pageItems = result.Take(query.Page.Limit).Select(row => row.Evidence).ToImmutableArray();
        var last = hasMore ? result[query.Page.Limit - 1] : null;
        var next = last is null ? null : Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
            new HistoryCursor(last.StoredAtUtc, last.Evidence.EvidenceId)));
        return Result<Page<OutcomeEvidence>>.Success(new Page<OutcomeEvidence>(pageItems,
            query.Page, next), correlation);
    }

    public async Task<Result<SettlementImportResult>> ImportSettlementAsync(
        ImportSettlementCommand command, CancellationToken cancellationToken = default)
    {
        var correlation = string.IsNullOrWhiteSpace(command?.CorrelationId)
            ? NewCorrelationId() : command.CorrelationId;
        if (command is null || command.BillerId == Guid.Empty || command.CairoDay == default ||
            string.IsNullOrWhiteSpace(command.SourceReference) ||
            string.IsNullOrWhiteSpace(command.CorrelationId))
            return Result<SettlementImportResult>.Failure(ErrorCode.InvalidInput, correlation);

        SettlementCandidate candidate;
        try
        {
            // The provider download and all file validation happen before opening a DB transaction.
            candidate = await services.GetRequiredService<SettlementDownloader>()
                .DownloadAsync(command, cancellationToken);
        }
        catch (Exception error) when (error is SettlementFileException or HttpRequestException or
            JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return Result<SettlementImportResult>.Failure(ErrorCode.TransientInfrastructureError, correlation);
        }

        return await Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var repository = services.GetRequiredService<SettlementRepository>();
            if (await repository.TryInsertAsync(candidate, transaction, ct))
            {
                var imported = candidate.Import;
                await services.GetRequiredService<IEventPublisher>().EnqueueAsync(
                    new EventEnvelope<SettlementReadyV1>(
                        new EventMetadata(imported.ImportId, nameof(SettlementReadyV1), 1,
                            imported.ReceivedAtUtc, "integration", correlation,
                            AggregateReference: imported.ImportId.ToString("N")),
                        new SettlementReadyV1(imported.ImportId, imported.BillerId, imported.CairoDay,
                            imported.Checksum, imported.IsComplete, imported.ReceivedAtUtc)), transaction, ct);
                return TransactionDecision<Result<SettlementImportResult>>.Commit(
                    Result<SettlementImportResult>.Success(imported, correlation));
            }

            var existing = await repository.FindIdentityAsync(command.BillerId, command.CairoDay,
                candidate.ProviderFileId, transaction, ct)
                ?? throw new InvalidOperationException("The conflicting settlement import disappeared.");
            var result = existing.Import.Checksum == candidate.Import.Checksum &&
                existing.SourceReference == command.SourceReference
                ? Result<SettlementImportResult>.Success(existing.Import, correlation)
                : Result<SettlementImportResult>.Failure(ErrorCode.IdempotencyConflict, correlation);
            return TransactionDecision<Result<SettlementImportResult>>.Commit(result);
        }, cancellationToken);
    }

    public async Task<Result<SettlementPage>> GetSettlementAsync(
        GetSettlementQuery query, CancellationToken cancellationToken = default)
    {
        var correlation = NewCorrelationId();
        if (query is null || query.ImportId == Guid.Empty || query.Page is null ||
            query.Page.Limit is < 1 or > 100)
            return Result<SettlementPage>.Failure(ErrorCode.InvalidInput, correlation);

        string? after = null;
        if (query.Page.Cursor is { } cursor)
        {
            try
            {
                after = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(cursor));
                if (string.IsNullOrWhiteSpace(after) || after.Length > 256)
                    return Result<SettlementPage>.Failure(ErrorCode.InvalidInput, correlation);
            }
            catch (Exception error) when (error is FormatException or DecoderFallbackException)
            {
                return Result<SettlementPage>.Failure(ErrorCode.InvalidInput, correlation);
            }
        }

        var stored = await Coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var repository = services.GetRequiredService<SettlementRepository>();
            var import = await repository.GetImportAsync(query.ImportId, transaction, ct);
            var rows = import is null ? null : await repository.GetRowsAsync(query.ImportId, after,
                query.Page.Limit + 1, transaction, ct);
            return TransactionDecision<(SettlementImportResult? Import, List<SettlementRow>? Rows)>
                .Commit((import, rows));
        }, cancellationToken);
        if (stored.Import is null || stored.Rows is null)
            return Result<SettlementPage>.Failure(ErrorCode.NotFound, correlation);
        var more = stored.Rows.Count > query.Page.Limit;
        var items = stored.Rows.Take(query.Page.Limit).ToImmutableArray();
        var next = more ? Convert.ToBase64String(Encoding.UTF8.GetBytes(items[^1].SourceRowId)) : null;
        return Result<SettlementPage>.Success(new SettlementPage(stored.Import,
            new Page<SettlementRow>(items, query.Page, next)), correlation);
    }

    private static Task<Result<T>> UnavailableAsync<T>(string? correlationId = null) =>
        Task.FromResult(Result<T>.Failure(ErrorCode.TransientInfrastructureError, correlationId ?? NewCorrelationId()));

    private static string NewCorrelationId() => Guid.NewGuid().ToString("N");

    private sealed record HistoryCursor(DateTimeOffset ReceivedAtUtc, Guid EvidenceId);
}
