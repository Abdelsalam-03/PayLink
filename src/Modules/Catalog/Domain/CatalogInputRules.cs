using System.Collections.Immutable;
using System.Text.RegularExpressions;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Catalog.Contracts.DTOs;

namespace PayLink.Catalog.Domain;

internal static class CatalogInputRules
{
    private static readonly TimeSpan FormatTimeout = TimeSpan.FromMilliseconds(100);

    public static bool IsValidDefinition(InputSchemaDefinition? definition)
    {
        if (definition is null || definition.Fields.IsDefault)
        {
            return false;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in definition.Fields)
        {
            if (field is null || string.IsNullOrWhiteSpace(field.Key) || string.IsNullOrWhiteSpace(field.Label) ||
                !keys.Add(field.Key) || !Enum.IsDefined(field.Type) || !HasCompatibleConstraints(field))
            {
                return false;
            }
        }

        return true;
    }

    public static InputValidationResult Validate(InputSchema schema, BillInputs inputs)
    {
        var fields = inputs.Fields.WithComparers(StringComparer.Ordinal);
        var issues = ImmutableArray.CreateBuilder<InputValidationIssue>();
        foreach (var field in schema.Fields)
        {
            if (!fields.TryGetValue(field.Key, out var value))
            {
                if (field.IsRequired)
                {
                    issues.Add(new InputValidationIssue(field.Key, InputValidationProblem.Required));
                }

                continue;
            }

            if (ValidateField(field, value) is { } problem)
            {
                issues.Add(new InputValidationIssue(field.Key, problem));
            }
        }

        var declaredKeys = schema.Fields.Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var unexpectedKey in fields.Keys.Where(key => !declaredKeys.Contains(key)).Order(StringComparer.Ordinal))
        {
            issues.Add(new InputValidationIssue(unexpectedKey, InputValidationProblem.UnexpectedField));
        }

        return new InputValidationResult(
            issues.Count == 0 ? new ValidatedInputs(schema.Version, fields) : null,
            issues.ToImmutable());
    }

    private static bool HasCompatibleConstraints(InputFieldDescriptor field)
    {
        if (field.Constraints is not { } constraints || constraints.MinimumLength is < 0 ||
            constraints.MaximumLength is < 0 || constraints.MinimumLength > constraints.MaximumLength ||
            constraints.MinimumValue > constraints.MaximumValue)
        {
            return false;
        }

        var hasStringConstraint = constraints.MinimumLength is not null || constraints.MaximumLength is not null ||
            constraints.Format is not null;
        var hasNumberConstraint = constraints.MinimumValue is not null || constraints.MaximumValue is not null;
        if ((hasStringConstraint && field.Type != BillInputKind.String) ||
            (hasNumberConstraint && field.Type is not (BillInputKind.Decimal or BillInputKind.Integer)))
        {
            return false;
        }

        if (constraints.Format is not { } format)
        {
            return true;
        }

        try
        {
            _ = MatchPattern(format);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static InputValidationProblem? ValidateField(InputFieldDescriptor field, BillInputValue? value)
    {
        if (value is null || value.Kind != field.Type)
        {
            return InputValidationProblem.TypeMismatch;
        }

        if (field.Type == BillInputKind.String)
        {
            return ValidateString(value.Value.GetString()!, field);
        }

        if (field.Type is BillInputKind.Decimal or BillInputKind.Integer)
        {
            var number = value.Value.GetDecimal();
            if (number < field.Constraints.MinimumValue || number > field.Constraints.MaximumValue)
            {
                return InputValidationProblem.OutOfRange;
            }
        }

        return null;
    }

    private static InputValidationProblem? ValidateString(string value, InputFieldDescriptor field)
    {
        if (field.IsRequired && string.IsNullOrWhiteSpace(value))
        {
            return InputValidationProblem.Required;
        }

        if (value.Length < field.Constraints.MinimumLength || value.Length > field.Constraints.MaximumLength)
        {
            return InputValidationProblem.InvalidLength;
        }

        if (field.Constraints.Format is not { } format)
        {
            return null;
        }

        try
        {
            return MatchPattern(format).IsMatch(value) ? null : InputValidationProblem.InvalidFormat;
        }
        catch (RegexMatchTimeoutException)
        {
            return InputValidationProblem.InvalidFormat;
        }
    }

    private static Regex MatchPattern(string format) =>
        new($@"\A(?:{format})\z", RegexOptions.CultureInvariant, FormatTimeout);
}
