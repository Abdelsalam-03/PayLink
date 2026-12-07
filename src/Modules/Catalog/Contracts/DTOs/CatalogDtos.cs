using System.Collections.Immutable;
using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Catalog.Contracts.DTOs;

public sealed record BillerSummary(Guid BillerId, string Name, bool IsActive, long CatalogVersion);

public sealed record ServiceDescriptor(
    ServiceKey Service,
    string BillerName,
    string ServiceName,
    bool IsBillerActive,
    bool IsServiceActive,
    Money MinimumPrincipal,
    Money MaximumPrincipal,
    string SchemaVersion,
    long CatalogVersion);

public sealed record InputSchema(ServiceKey Service, string Version, ImmutableArray<InputFieldDescriptor> Fields);

public sealed record InputSchemaDefinition(ImmutableArray<InputFieldDescriptor> Fields);

public sealed record InputFieldDescriptor(
    string Key, string Label, BillInputKind Type, bool IsRequired, InputFieldConstraints Constraints);

public sealed record InputFieldConstraints(
    int? MinimumLength = null,
    int? MaximumLength = null,
    decimal? MinimumValue = null,
    decimal? MaximumValue = null,
    string? Format = null);

public enum InputValidationProblem
{
    Required,
    UnexpectedField,
    TypeMismatch,
    InvalidLength,
    OutOfRange,
    InvalidFormat
}

public sealed record InputValidationIssue(string FieldKey, InputValidationProblem Problem);

public sealed record InputValidationResult(ValidatedInputs? Inputs, ImmutableArray<InputValidationIssue> Issues);
