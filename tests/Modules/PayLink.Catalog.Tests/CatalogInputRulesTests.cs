using System.Collections.Immutable;
using System.Text.Json;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Catalog.Contracts.DTOs;
using PayLink.Catalog.Domain;
using PayLink.Testing.Fixtures;

namespace PayLink.Catalog.Tests;

public sealed class CatalogInputRulesTests
{
    [Fact]
    public void Meter_number_preserves_leading_zeroes()
    {
        var schema = ContractFixtures.MeterInputSchema();
        var fields = ImmutableDictionary<string, BillInputValue>.Empty
            .Add("meterNumber", Scalar(BillInputKind.String, "0012345678"));

        var result = CatalogInputRules.Validate(schema, new BillInputs(schema.Version, fields));

        Assert.Empty(result.Issues);
        var validated = Assert.IsType<ValidatedInputs>(result.Inputs);
        Assert.Equal(schema.Version, validated.SchemaVersion);
        Assert.Equal("0012345678", validated.Fields["meterNumber"].Value.GetString());
    }

    [Fact]
    public void Wrong_format_kind_and_range_and_missing_field_each_report_an_issue()
    {
        var meterSchema = ContractFixtures.MeterInputSchema();
        var meter = Assert.Single(meterSchema.Fields);
        var schema = meterSchema with
        {
            Fields =
            [
                meter with { Constraints = meter.Constraints with { Format = "[0-9]{10}" } },
                new("account", "Account", BillInputKind.String, true, new()),
                new("amount", "Amount", BillInputKind.Decimal, true, new(MinimumValue: 5m)),
                new("serviceCode", "Service code", BillInputKind.Integer, true, new())
            ]
        };
        var fields = ImmutableDictionary<string, BillInputValue>.Empty
            .Add("meterNumber", Scalar(BillInputKind.String, "001234567x"))
            .Add("account", Scalar(BillInputKind.Integer, 12345))
            .Add("amount", Scalar(BillInputKind.Decimal, 4.99m));

        var result = CatalogInputRules.Validate(schema, new BillInputs(schema.Version, fields));

        Assert.Null(result.Inputs);
        Assert.Equal(4, result.Issues.Length);
        Assert.Contains(new InputValidationIssue("meterNumber", InputValidationProblem.InvalidFormat), result.Issues);
        Assert.Contains(new InputValidationIssue("account", InputValidationProblem.TypeMismatch), result.Issues);
        Assert.Contains(new InputValidationIssue("amount", InputValidationProblem.OutOfRange), result.Issues);
        Assert.Contains(new InputValidationIssue("serviceCode", InputValidationProblem.Required), result.Issues);
    }

    private static BillInputValue Scalar<T>(BillInputKind kind, T value) =>
        new(kind, JsonSerializer.SerializeToElement(value));
}
