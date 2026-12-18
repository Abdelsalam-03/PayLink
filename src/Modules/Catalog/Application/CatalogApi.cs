using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Catalog.Contracts.Commands;
using PayLink.Catalog.Contracts.DTOs;
using PayLink.Catalog.Contracts.Interfaces;
using PayLink.Catalog.Contracts.Queries;
using PayLink.Catalog.Domain;
using PayLink.Catalog.Infrastructure;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;

namespace PayLink.Catalog.Application;

internal sealed class CatalogApi(
    CatalogRepository repository,
    ITransactionCoordinator transactions,
    IActorContext actorContext,
    IClock clock,
    IAuditApi? audit = null,
    IBillerIntegrationApi? integration = null) : IBillerCatalogApi
{
    private const int MaximumPageSize = 100;

    public Task<Result<Page<BillerSummary>>> ListBillersAsync(
        ListBillersQuery query, CancellationToken cancellationToken = default)
    {
        var correlation = CorrelationId(actorContext.Current);
        if (!TryReadCursor(query.Page, out var after))
        {
            return Task.FromResult(Result<Page<BillerSummary>>.Failure(ErrorCode.InvalidInput, correlation));
        }

        return ReadAsync(async (tx, ct) =>
        {
            var rows = await repository.ListBillersAsync(query.ActiveOnly, after, query.Page.Limit + 1, tx, ct);
            return Result<Page<BillerSummary>>.Success(Page(rows, query.Page, item => item.BillerId), correlation);
        }, cancellationToken);
    }

    public Task<Result<Page<ServiceDescriptor>>> ListServicesAsync(
        ListServicesQuery query, CancellationToken cancellationToken = default)
    {
        var correlation = CorrelationId(actorContext.Current);
        if (query.BillerId == Guid.Empty || !TryReadCursor(query.Page, out var after))
        {
            return Task.FromResult(Result<Page<ServiceDescriptor>>.Failure(ErrorCode.InvalidInput, correlation));
        }

        return ReadAsync(async (tx, ct) =>
        {
            var biller = await repository.GetBillerAsync(query.BillerId, CatalogReadLock.None, tx, ct);
            if (biller is null)
            {
                return Result<Page<ServiceDescriptor>>.Failure(ErrorCode.NotFound, correlation);
            }

            var rows = await repository.ListServicesAsync(
                query.BillerId, query.ActiveOnly, after, query.Page.Limit + 1, tx, ct);
            return Result<Page<ServiceDescriptor>>.Success(Page(rows, query.Page, item => item.Service.ServiceId), correlation);
        }, cancellationToken);
    }

    public Task<Result<ServiceDescriptor>> GetServiceAsync(
        GetServiceQuery query, ITransactionContext? transaction = null, CancellationToken cancellationToken = default)
    {
        var correlation = CorrelationId(actorContext.Current);
        if (!IsValid(query.Service))
        {
            return Task.FromResult(Result<ServiceDescriptor>.Failure(ErrorCode.InvalidInput, correlation));
        }

        async Task<Result<ServiceDescriptor>> Read(ITransactionContext tx, CancellationToken ct)
        {
            var readLock = transaction is null ? CatalogReadLock.None : CatalogReadLock.Share;
            var service = await repository.GetServiceAsync(query.Service, readLock, tx, ct);
            return service is null
                ? Result<ServiceDescriptor>.Failure(ErrorCode.NotFound, correlation)
                : Result<ServiceDescriptor>.Success(service.Descriptor, correlation);
        }

        return transaction is null ? ReadAsync(Read, cancellationToken) : Read(transaction, cancellationToken);
    }

    public async Task<Result<InputSchema>> GetInputSchemaAsync(
        GetInputSchemaQuery query, CancellationToken cancellationToken = default)
    {
        var service = await ReadActiveServiceAsync(query.Service, CorrelationId(actorContext.Current), cancellationToken);
        return service.Value is { } active
            ? Result<InputSchema>.Success(active.Schema, service.CorrelationId)
            : Result<InputSchema>.Failure(service.Error!.Value, service.CorrelationId);
    }

    public async Task<Result<InputValidationResult>> ValidateInputsAsync(
        ValidateInputsQuery query, CancellationToken cancellationToken = default)
    {
        var correlation = CorrelationId(actorContext.Current);
        if (query.Inputs?.Fields is null || string.IsNullOrWhiteSpace(query.SchemaVersion) ||
            string.IsNullOrWhiteSpace(query.Inputs.SchemaVersion))
        {
            return Result<InputValidationResult>.Failure(ErrorCode.InvalidInput, correlation);
        }

        var service = await ReadActiveServiceAsync(query.Service, correlation, cancellationToken);
        if (service.Value is not { } active)
        {
            return Result<InputValidationResult>.Failure(service.Error!.Value, correlation);
        }

        var schema = active.Schema;
        if (schema.Version != query.SchemaVersion || schema.Version != query.Inputs.SchemaVersion)
        {
            return Result<InputValidationResult>.Failure(ErrorCode.QuoteChanged, correlation);
        }

        return Result<InputValidationResult>.Success(CatalogInputRules.Validate(schema, query.Inputs), correlation);
    }

    public Task<Result<BillerSummary>> UpsertBillerAsync(
        UpsertBillerCommand command, CancellationToken cancellationToken = default) =>
        WriteBillerAsync(command.Actor, command.BillerId, command.Name ?? string.Empty, command.IsActive, command.ExpectedVersion,
            command.ExpectedVersion is null ? "Create biller" : "Update biller", "Catalog configuration change",
            cancellationToken);

    public Task<Result<ServiceDescriptor>> UpsertServiceAsync(
        UpsertServiceCommand command, CancellationToken cancellationToken = default) =>
        WriteServiceAsync(command.Actor, command.Service, command, command.IsActive, command.ExpectedVersion,
            command.ExpectedVersion is null ? "Create service" : "Update service", "Catalog configuration change",
            cancellationToken);

    public Task<Result<BillerSummary>> SetBillerAvailabilityAsync(
        SetBillerAvailabilityCommand command, CancellationToken cancellationToken = default) =>
        WriteBillerAsync(command.Actor, command.BillerId, null, command.IsActive, command.ExpectedVersion,
            command.IsActive ? "Enable biller" : "Disable biller", command.Reason, cancellationToken);

    public Task<Result<ServiceDescriptor>> SetServiceAvailabilityAsync(
        SetServiceAvailabilityCommand command, CancellationToken cancellationToken = default) =>
        WriteServiceAsync(command.Actor, command.Service, null, command.IsActive, command.ExpectedVersion,
            command.IsActive ? "Enable service" : "Disable service", command.Reason, cancellationToken);

    private Task<Result<BillerSummary>> WriteBillerAsync(
        ActorContext actor, Guid billerId, string? name, bool isActive, long? expectedVersion, string action,
        string reason, CancellationToken cancellationToken)
    {
        var correlation = CorrelationId(actor);
        if (CheckAdmin(actor) is { } authError)
        {
            return Task.FromResult(Result<BillerSummary>.Failure(authError, correlation));
        }

        if (billerId == Guid.Empty || expectedVersion is <= 0 || string.IsNullOrWhiteSpace(reason) ||
            (name is not null && string.IsNullOrWhiteSpace(name)) || (name is null && expectedVersion is null))
        {
            return Task.FromResult(Result<BillerSummary>.Failure(ErrorCode.InvalidInput, correlation));
        }

        if (audit is not { } auditApi)
        {
            return Task.FromResult(Result<BillerSummary>.Failure(ErrorCode.TransientInfrastructureError, correlation));
        }

        return transactions.ExecuteAsync(async (tx, ct) =>
        {
            var before = await repository.GetBillerAsync(billerId, CatalogReadLock.Update, tx, ct);
            if (CheckVersion(before?.CatalogVersion, expectedVersion) is { } error)
            {
                return Rollback<BillerSummary>(error, correlation);
            }

            var after = await repository.SaveBillerAsync(
                billerId, name?.Trim() ?? before!.Name, isActive, expectedVersion, tx, ct);
            if (after is null)
            {
                return Rollback<BillerSummary>(ErrorCode.InvalidTransition, correlation);
            }

            var record = new AdministrativeAuditRecord(
                new ActorIdentity(actor.AccountId, actor.Role), new AuditTarget("Biller", billerId.ToString("D")),
                action, before is null ? null : Snapshot(before), Snapshot(after), reason.Trim(), clock.UtcNow, correlation);
            return await CommitAuditedAsync(auditApi, record, after, tx, ct);
        }, cancellationToken);
    }

    private async Task<Result<ServiceDescriptor>> WriteServiceAsync(
        ActorContext actor, ServiceKey service, UpsertServiceCommand? definition, bool isActive,
        long? expectedVersion, string action, string reason, CancellationToken cancellationToken)
    {
        var correlation = CorrelationId(actor);
        if (CheckAdmin(actor) is { } authError)
        {
            return Result<ServiceDescriptor>.Failure(authError, correlation);
        }

        if (!IsValid(service) || expectedVersion is <= 0 || string.IsNullOrWhiteSpace(reason) ||
            (definition is null && expectedVersion is null))
        {
            return Result<ServiceDescriptor>.Failure(ErrorCode.InvalidInput, correlation);
        }

        if (definition is not null)
        {
            if (string.IsNullOrWhiteSpace(definition.Name) || !CatalogInputRules.IsValidDefinition(definition.Schema))
            {
                return Result<ServiceDescriptor>.Failure(ErrorCode.InvalidInput, correlation);
            }

            if (!ValidBounds(definition.MinimumPrincipal, definition.MaximumPrincipal))
            {
                return Result<ServiceDescriptor>.Failure(ErrorCode.InvalidAmount, correlation);
            }
        }

        if (audit is not { } auditApi)
        {
            return Result<ServiceDescriptor>.Failure(ErrorCode.TransientInfrastructureError, correlation);
        }

        if (isActive && await CheckCapabilityAsync(service, cancellationToken) is { } capabilityError)
        {
            return Result<ServiceDescriptor>.Failure(capabilityError, correlation);
        }

        return await transactions.ExecuteAsync(async (tx, ct) =>
        {
            var before = await repository.GetServiceAsync(service, CatalogReadLock.Update, tx, ct);
            if (CheckVersion(before?.Descriptor.CatalogVersion, expectedVersion) is { } error)
            {
                return Rollback<ServiceDescriptor>(error, correlation);
            }

            if (before is null &&
                await repository.GetBillerAsync(service.BillerId, CatalogReadLock.Share, tx, ct) is null)
            {
                return Rollback<ServiceDescriptor>(ErrorCode.NotFound, correlation);
            }

            var name = definition?.Name.Trim() ?? before!.Descriptor.ServiceName;
            var minimum = definition?.MinimumPrincipal ?? before!.Descriptor.MinimumPrincipal;
            var maximum = definition?.MaximumPrincipal ?? before!.Descriptor.MaximumPrincipal;
            var schema = definition?.Schema ?? new InputSchemaDefinition(before!.Schema.Fields);
            var after = await repository.SaveServiceAsync(service, name, isActive, minimum, maximum, schema,
                expectedVersion, tx, ct);
            if (after is null)
            {
                return Rollback<ServiceDescriptor>(ErrorCode.InvalidTransition, correlation);
            }

            var target = new AuditTarget("BillerService", $"{service.BillerId:D}/{service.ServiceId:D}");
            var record = new AdministrativeAuditRecord(
                new ActorIdentity(actor.AccountId, actor.Role), target, action,
                before is null ? null : Snapshot(before), Snapshot(after), reason.Trim(),
                clock.UtcNow, correlation);
            return await CommitAuditedAsync(auditApi, record, after.Descriptor, tx, ct);
        }, cancellationToken);
    }

    private Task<Result<CatalogService>> ReadActiveServiceAsync(
        ServiceKey key, string correlation, CancellationToken cancellationToken)
    {
        if (!IsValid(key))
        {
            return Task.FromResult(Result<CatalogService>.Failure(ErrorCode.InvalidInput, correlation));
        }

        return ReadAsync(async (tx, ct) =>
        {
            var service = await repository.GetServiceAsync(key, CatalogReadLock.None, tx, ct);
            if (service is null)
            {
                return Result<CatalogService>.Failure(ErrorCode.NotFound, correlation);
            }

            return service.Descriptor is { IsBillerActive: true, IsServiceActive: true }
                ? Result<CatalogService>.Success(service, correlation)
                : Result<CatalogService>.Failure(ErrorCode.ServiceDisabled, correlation);
        }, cancellationToken);
    }

    private Task<Result<T>> ReadAsync<T>(
        Func<ITransactionContext, CancellationToken, Task<Result<T>>> read, CancellationToken cancellationToken) =>
        transactions.ExecuteAsync(async (tx, ct) =>
            TransactionDecision<Result<T>>.Commit(await read(tx, ct)), cancellationToken);

    private async Task<ErrorCode?> CheckCapabilityAsync(ServiceKey service, CancellationToken cancellationToken)
    {
        if (integration is null)
        {
            return ErrorCode.TransientInfrastructureError;
        }

        var result = await integration.GetCapabilitiesAsync(new GetCapabilitiesQuery(service), cancellationToken);
        if (result.IsSuccess && result.Value is { IsRegistered: true })
        {
            return null;
        }

        return result.Error is null or ErrorCode.NotFound ? ErrorCode.BillerUnavailable : result.Error;
    }

    private static async Task<TransactionDecision<Result<T>>> CommitAuditedAsync<T>(
        IAuditApi auditApi, AdministrativeAuditRecord record, T value, ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var result = await auditApi.AppendAdministrativeAsync(record, transaction, cancellationToken);
        return result.IsSuccess
            ? TransactionDecision<Result<T>>.Commit(Result<T>.Success(value, record.CorrelationId))
            : Rollback<T>(result.Error!.Value, record.CorrelationId);
    }

    private static TransactionDecision<Result<T>> Rollback<T>(ErrorCode error, string correlation) =>
        TransactionDecision<Result<T>>.Rollback(Result<T>.Failure(error, correlation));

    private static ErrorCode? CheckVersion(long? actual, long? expected)
    {
        if (actual == expected)
        {
            return null;
        }

        return actual is null ? ErrorCode.NotFound : ErrorCode.InvalidTransition;
    }

    private static ErrorCode? CheckAdmin(ActorContext actor)
    {
        if (actor.AccountId is null || actor.AccountId == Guid.Empty || actor.Role == ActorRole.Anonymous)
        {
            return ErrorCode.Unauthenticated;
        }

        return actor.Role == ActorRole.Administrator ? null : ErrorCode.Forbidden;
    }

    private static bool ValidBounds(Money minimum, Money maximum) =>
        minimum.Amount <= maximum.Amount && decimal.Round(minimum.Amount, 2) == minimum.Amount &&
        decimal.Round(maximum.Amount, 2) == maximum.Amount;

    private static bool IsValid(ServiceKey key) => key.BillerId != Guid.Empty && key.ServiceId != Guid.Empty;

    private static string CorrelationId(ActorContext actor) =>
        string.IsNullOrWhiteSpace(actor.CorrelationId) ? Guid.NewGuid().ToString("N") : actor.CorrelationId;

    private static bool TryReadCursor(PageRequest? page, out Guid? after)
    {
        after = null;
        if (page is null || page.Limit is <= 0 or > MaximumPageSize)
        {
            return false;
        }

        if (page.Cursor is null)
        {
            return true;
        }

        if (!Guid.TryParseExact(page.Cursor, "D", out var cursor) || cursor == Guid.Empty)
        {
            return false;
        }

        after = cursor;
        return true;
    }

    private static Page<T> Page<T>(List<T> rows, PageRequest request, Func<T, Guid> getId)
    {
        var items = rows.Take(request.Limit).ToImmutableArray();
        var next = rows.Count > request.Limit ? getId(items[^1]).ToString("D") : null;
        return new Page<T>(items, request, next);
    }

    private static AuditPropertySnapshot Snapshot(BillerSummary biller) =>
        new(ImmutableDictionary<string, string>.Empty
            .Add("name", biller.Name)
            .Add("active", biller.IsActive.ToString())
            .Add("catalogVersion", biller.CatalogVersion.ToString(CultureInfo.InvariantCulture)));

    private static AuditPropertySnapshot Snapshot(CatalogService service)
    {
        var descriptor = service.Descriptor;
        return new AuditPropertySnapshot(ImmutableDictionary<string, string>.Empty
            .Add("name", descriptor.ServiceName)
            .Add("active", descriptor.IsServiceActive.ToString())
            .Add("minimumPrincipalEgp", descriptor.MinimumPrincipal.Amount.ToString(CultureInfo.InvariantCulture))
            .Add("maximumPrincipalEgp", descriptor.MaximumPrincipal.Amount.ToString(CultureInfo.InvariantCulture))
            .Add("schemaVersion", descriptor.SchemaVersion)
            .Add("inputSchema", JsonSerializer.Serialize(service.Schema.Fields))
            .Add("catalogVersion", descriptor.CatalogVersion.ToString(CultureInfo.InvariantCulture)));
    }
}
