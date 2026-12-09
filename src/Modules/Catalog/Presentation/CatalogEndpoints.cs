using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Catalog.Contracts.Commands;
using PayLink.Catalog.Contracts.DTOs;
using PayLink.Catalog.Contracts.Interfaces;
using PayLink.Catalog.Contracts.Queries;
using ServiceDescriptor = PayLink.Catalog.Contracts.DTOs.ServiceDescriptor;

namespace PayLink.Catalog.Presentation;

internal static class CatalogEndpoints
{
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var billers = endpoints.MapGroup("/api/v1/billers").WithTags("Biller Catalog")
            .WithDescription("Requires a customer or agent account.")
            .AddEndpointFilter(AuthorizeDiscoveryAsync);

        Document<Page<BillerSummary>>(billers.MapGet("", ListBillersAsync).WithName("ListBillers"));
        Document<Page<ServiceDescriptor>>(billers.MapGet("/{id:guid}/services", ListServicesAsync)
            .WithName("ListBillerServices"));
        Document<InputSchema>(billers.MapGet("/{id:guid}/services/{serviceId:guid}/input-schema", GetInputSchemaAsync)
            .WithName("GetBillerInputSchema"));

        var admin = endpoints.MapGroup("/api/v1/admin/billers").WithTags("Biller Catalog Admin")
            .WithDescription("Requires a product administrator account.")
            .AddEndpointFilter(AuthorizeAdministrationAsync);

        Document<BillerSummary>(admin.MapPost("", CreateBillerAsync).WithName("CreateBiller"),
            StatusCodes.Status201Created);
        Document<BillerSummary>(admin.MapPut("/{id:guid}", UpdateBillerAsync).WithName("UpdateBiller"));
        Document<BillerSummary>(admin.MapPatch("/{id:guid}/availability", SetBillerAvailabilityAsync)
            .WithName("SetBillerAvailability"));
        Document<ServiceDescriptor>(admin.MapPost("/{id:guid}/services", CreateServiceAsync)
            .WithName("CreateBillerService"), StatusCodes.Status201Created);
        Document<ServiceDescriptor>(admin.MapPut("/{id:guid}/services/{serviceId:guid}", UpdateServiceAsync)
            .WithName("UpdateBillerService"));
        Document<ServiceDescriptor>(admin.MapPatch("/{id:guid}/services/{serviceId:guid}/availability",
            SetServiceAvailabilityAsync).WithName("SetBillerServiceAvailability"));
    }

    private static ValueTask<object?> AuthorizeDiscoveryAsync(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var actor = invocation.HttpContext.RequestServices.GetRequiredService<IActorContext>().Current;
        return AuthorizeAsync(invocation, next, actor, actor.Role is ActorRole.Customer or ActorRole.Agent);
    }

    private static ValueTask<object?> AuthorizeAdministrationAsync(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var actor = invocation.HttpContext.RequestServices.GetRequiredService<IActorContext>().Current;
        return AuthorizeAsync(invocation, next, actor, actor.Role == ActorRole.Administrator);
    }

    private static ValueTask<object?> AuthorizeAsync(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next, ActorContext actor, bool allowed)
    {
        if (actor.AccountId is null || actor.AccountId == Guid.Empty)
        {
            return ValueTask.FromResult<object?>(Problem(ErrorCode.Unauthenticated, actor.CorrelationId));
        }

        return allowed
            ? next(invocation)
            : ValueTask.FromResult<object?>(Problem(ErrorCode.Forbidden, actor.CorrelationId));
    }

    private static async Task<IResult> ListBillersAsync(
        IBillerCatalogApi api, int? limit, string? cursor, CancellationToken ct) =>
        Respond(await api.ListBillersAsync(new ListBillersQuery(true, new PageRequest(limit ?? 25, cursor)), ct));

    private static async Task<IResult> ListServicesAsync(
        Guid id, IBillerCatalogApi api, int? limit, string? cursor, CancellationToken ct) =>
        Respond(await api.ListServicesAsync(new ListServicesQuery(id, true, new PageRequest(limit ?? 25, cursor)), ct));

    private static async Task<IResult> GetInputSchemaAsync(
        Guid id, Guid serviceId, IBillerCatalogApi api, CancellationToken ct) =>
        Respond(await api.GetInputSchemaAsync(new GetInputSchemaQuery(new ServiceKey(id, serviceId)), ct));

    private static Task<IResult> CreateBillerAsync(
        BillerWriteRequest body, IBillerCatalogApi api, IActorContext actor, CancellationToken ct) =>
        SaveBillerAsync(body.BillerId ?? Guid.Empty, body, api, actor.Current, true, ct);

    private static Task<IResult> UpdateBillerAsync(
        Guid id, BillerWriteRequest body, IBillerCatalogApi api, IActorContext actor, CancellationToken ct) =>
        SaveBillerAsync(id, body, api, actor.Current, false, ct);

    private static async Task<IResult> SaveBillerAsync(
        Guid id, BillerWriteRequest body, IBillerCatalogApi api, ActorContext actor, bool creating, CancellationToken ct)
    {
        if (body.IsActive is not { } active || body.BillerId is { } suppliedId && suppliedId != id ||
            !MatchesWriteOperation(creating, body.ExpectedVersion))
        {
            return Problem(ErrorCode.InvalidInput, actor.CorrelationId);
        }

        var command = new UpsertBillerCommand(actor, id, body.Name ?? string.Empty, active, body.ExpectedVersion);
        return Respond(await api.UpsertBillerAsync(command, ct),
            creating ? StatusCodes.Status201Created : StatusCodes.Status200OK);
    }

    private static Task<IResult> CreateServiceAsync(
        Guid id, ServiceWriteRequest body, IBillerCatalogApi api, IActorContext actor, CancellationToken ct) =>
        SaveServiceAsync(new ServiceKey(id, body.ServiceId ?? Guid.Empty), body, api, actor.Current, true, ct);

    private static Task<IResult> UpdateServiceAsync(
        Guid id, Guid serviceId, ServiceWriteRequest body, IBillerCatalogApi api, IActorContext actor,
        CancellationToken ct) =>
        SaveServiceAsync(new ServiceKey(id, serviceId), body, api, actor.Current, false, ct);

    private static async Task<IResult> SaveServiceAsync(
        ServiceKey key, ServiceWriteRequest body, IBillerCatalogApi api, ActorContext actor, bool creating,
        CancellationToken ct)
    {
        if (body.IsActive is not { } active || body.ServiceId is { } suppliedId && suppliedId != key.ServiceId ||
            body.Schema is null || !MatchesWriteOperation(creating, body.ExpectedVersion))
        {
            return Problem(ErrorCode.InvalidInput, actor.CorrelationId);
        }

        if (body.MinimumPrincipal is not { } minimum || minimum < 0 ||
            body.MaximumPrincipal is not { } maximum || maximum < 0)
        {
            return Problem(ErrorCode.InvalidAmount, actor.CorrelationId);
        }

        var command = new UpsertServiceCommand(actor, key, body.Name ?? string.Empty, active, new Money(minimum),
            new Money(maximum), body.Schema, body.ExpectedVersion);
        return Respond(await api.UpsertServiceAsync(command, ct),
            creating ? StatusCodes.Status201Created : StatusCodes.Status200OK);
    }

    private static async Task<IResult> SetBillerAvailabilityAsync(
        Guid id, AvailabilityRequest body, IBillerCatalogApi api, IActorContext actor, CancellationToken ct)
    {
        var current = actor.Current;
        return body.IsActive is { } active && body.ExpectedVersion is > 0
            ? Respond(await api.SetBillerAvailabilityAsync(
                new SetBillerAvailabilityCommand(current, id, active, body.Reason ?? string.Empty,
                    body.ExpectedVersion.Value), ct))
            : Problem(ErrorCode.InvalidInput, current.CorrelationId);
    }

    private static async Task<IResult> SetServiceAvailabilityAsync(
        Guid id, Guid serviceId, AvailabilityRequest body, IBillerCatalogApi api, IActorContext actor,
        CancellationToken ct)
    {
        var current = actor.Current;
        return body.IsActive is { } active && body.ExpectedVersion is > 0
            ? Respond(await api.SetServiceAvailabilityAsync(
                new SetServiceAvailabilityCommand(current, new ServiceKey(id, serviceId), active,
                    body.Reason ?? string.Empty, body.ExpectedVersion.Value), ct))
            : Problem(ErrorCode.InvalidInput, current.CorrelationId);
    }

    private static bool MatchesWriteOperation(bool creating, long? version) =>
        creating ? version is null : version is > 0;

    private static void Document<T>(RouteHandlerBuilder route, int success = StatusCodes.Status200OK)
    {
        route.Produces<T>(success)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static IResult Respond<T>(Result<T> result, int success = StatusCodes.Status200OK) =>
        result.Error is { } error
            ? Problem(error, result.CorrelationId)
            : Results.Json(result.Value, statusCode: success);

    private static IResult Problem(ErrorCode error, string correlationId) =>
        Results.Problem(statusCode: error switch
        {
            ErrorCode.Unauthenticated => StatusCodes.Status401Unauthorized,
            ErrorCode.Forbidden => StatusCodes.Status403Forbidden,
            ErrorCode.NotFound => StatusCodes.Status404NotFound,
            ErrorCode.InvalidTransition or ErrorCode.QuoteChanged or ErrorCode.ServiceDisabled =>
                StatusCodes.Status409Conflict,
            ErrorCode.BillerUnavailable or ErrorCode.TransientInfrastructureError =>
                StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest
        }, extensions: new Dictionary<string, object?>
        {
            ["code"] = error.ToString(),
            ["correlationId"] = correlationId
        });

    private sealed record BillerWriteRequest(Guid? BillerId, string? Name, bool? IsActive, long? ExpectedVersion);

    private sealed record ServiceWriteRequest(
        Guid? ServiceId, string? Name, bool? IsActive, decimal? MinimumPrincipal, decimal? MaximumPrincipal,
        InputSchemaDefinition? Schema, long? ExpectedVersion);

    private sealed record AvailabilityRequest(bool? IsActive, string? Reason, long? ExpectedVersion);
}
