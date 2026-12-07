using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Catalog.Contracts.Queries;

// Order by BillerId ascending across pages.
public sealed record ListBillersQuery(bool ActiveOnly, PageRequest Page);

// With a fixed BillerId, order by ServiceId ascending across pages.
public sealed record ListServicesQuery(Guid BillerId, bool ActiveOnly, PageRequest Page);

public sealed record GetServiceQuery(ServiceKey Service);

public sealed record GetInputSchemaQuery(ServiceKey Service);

public sealed record ValidateInputsQuery(ServiceKey Service, BillInputs Inputs, string SchemaVersion);
