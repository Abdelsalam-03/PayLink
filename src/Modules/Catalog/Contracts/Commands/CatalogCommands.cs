using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Catalog.Contracts.DTOs;

namespace PayLink.Catalog.Contracts.Commands;

public sealed record UpsertBillerCommand(
    ActorContext Actor, Guid BillerId, string Name, bool IsActive, long? ExpectedVersion);

public sealed record UpsertServiceCommand(
    ActorContext Actor,
    ServiceKey Service,
    string Name,
    bool IsActive,
    Money MinimumPrincipal,
    Money MaximumPrincipal,
    InputSchemaDefinition Schema,
    long? ExpectedVersion);

public sealed record SetBillerAvailabilityCommand(
    ActorContext Actor, Guid BillerId, bool IsActive, string Reason, long ExpectedVersion);

public sealed record SetServiceAvailabilityCommand(
    ActorContext Actor, ServiceKey Service, bool IsActive, string Reason, long ExpectedVersion);
