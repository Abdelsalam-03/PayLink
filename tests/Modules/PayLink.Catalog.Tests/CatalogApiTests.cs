using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Catalog.Contracts.Commands;
using PayLink.Catalog.Contracts.DTOs;
using PayLink.Catalog.Contracts.Interfaces;
using PayLink.Catalog.Contracts.Queries;
using PayLink.Testing.Fixtures;

namespace PayLink.Catalog.Tests;

public sealed class CatalogApiTests
{
    private static readonly ActorContext Administrator = new(Guid.NewGuid(), ActorRole.Administrator, "catalog-admin-test");
    private static readonly Guid FirstBiller = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid SecondBiller = Guid.Parse("10000000-0000-0000-0000-000000000002");
    private static readonly Guid FirstService = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid SecondService = Guid.Parse("20000000-0000-0000-0000-000000000002");

    [Fact]
    public async Task Customer_cannot_write_catalog()
    {
        await using var services = CatalogPostgresFixture.RegisterCatalog(null).BuildServiceProvider(validateScopes: true);
        await using var scope = services.CreateAsyncScope();
        var api = scope.ServiceProvider.GetRequiredService<IBillerCatalogApi>();
        var customer = new ActorContext(Guid.NewGuid(), ActorRole.Customer, "catalog-customer-test");

        var result = await api.UpsertBillerAsync(new(customer, FirstBiller, "Electricity provider", true, null));

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        Assert.Equal(customer.CorrelationId, result.CorrelationId);
    }

    [Fact]
    public async Task Inverted_amount_bounds_are_invalid()
    {
        await using var services = CatalogPostgresFixture.RegisterCatalog(null).BuildServiceProvider(validateScopes: true);
        await using var scope = services.CreateAsyncScope();
        var api = scope.ServiceProvider.GetRequiredService<IBillerCatalogApi>();
        var command = MeterServiceCommand(FirstService) with
        {
            MinimumPrincipal = new Money(100m),
            MaximumPrincipal = new Money(90m)
        };

        Assert.Equal(ErrorCode.InvalidAmount, (await api.UpsertServiceAsync(command)).Error);
    }

    [CatalogPostgresFact]
    public async Task Typed_meter_inputs_preserve_zeroes_and_require_the_current_schema()
    {
        await using var database = await CatalogPostgresFixture.CreateAsync();
        await using var scope = database.CreateScope();
        var api = scope.ServiceProvider.GetRequiredService<IBillerCatalogApi>();
        AssertSuccess(await api.UpsertBillerAsync(BillerCommand(FirstBiller)));
        var command = MeterServiceCommand(FirstService);
        var created = AssertSuccess(await api.UpsertServiceAsync(command));
        var schema = AssertSuccess(await api.GetInputSchemaAsync(new(command.Service)));
        Assert.Equal(created.SchemaVersion, schema.Version);

        var input = Input(schema.Version, ("meterNumber", BillInputKind.String, "0012345678"));
        var valid = AssertSuccess(await api.ValidateInputsAsync(new(command.Service, input, schema.Version)));
        Assert.Empty(valid.Issues);
        var normalized = Assert.IsType<ValidatedInputs>(valid.Inputs);
        Assert.Equal("0012345678", normalized.Fields["meterNumber"].Value.GetString());

        var wrong = Input(schema.Version, ("meterNumber", BillInputKind.Integer, 12345678),
            ("unexpected", BillInputKind.Boolean, true));
        var invalid = AssertSuccess(await api.ValidateInputsAsync(new(command.Service, wrong, schema.Version)));
        Assert.Null(invalid.Inputs);
        Assert.Contains(new InputValidationIssue("meterNumber", InputValidationProblem.TypeMismatch), invalid.Issues);
        Assert.Contains(new InputValidationIssue("unexpected", InputValidationProblem.UnexpectedField), invalid.Issues);

        var missing = AssertSuccess(await api.ValidateInputsAsync(new(command.Service, Input(schema.Version), schema.Version)));
        Assert.Contains(new InputValidationIssue("meterNumber", InputValidationProblem.Required), missing.Issues);

        var shortInput = Input(schema.Version, ("meterNumber", BillInputKind.String, "0012"));
        var tooShort = AssertSuccess(await api.ValidateInputsAsync(new(command.Service, shortInput, schema.Version)));
        Assert.Contains(new InputValidationIssue("meterNumber", InputValidationProblem.InvalidLength), tooShort.Issues);

        var malformed = Input(schema.Version, ("meterNumber", BillInputKind.String, "001234567x"));
        var invalidFormat = AssertSuccess(await api.ValidateInputsAsync(new(command.Service, malformed, schema.Version)));
        Assert.Contains(new InputValidationIssue("meterNumber", InputValidationProblem.InvalidFormat), invalidFormat.Issues);

        var field = Assert.Single(command.Schema.Fields);
        var updated = AssertSuccess(await api.UpsertServiceAsync(command with
        {
            ExpectedVersion = created.CatalogVersion,
            Schema = new InputSchemaDefinition([field with
            {
                Constraints = new InputFieldConstraints(MinimumLength: 11, MaximumLength: 11)
            }])
        }));
        Assert.NotEqual(created.SchemaVersion, updated.SchemaVersion);
        Assert.Equal(ErrorCode.QuoteChanged,
            (await api.ValidateInputsAsync(new(command.Service, input, schema.Version))).Error);
    }

    [CatalogPostgresFact]
    public async Task Browse_paginates_and_hides_disabled_catalog_entries()
    {
        await using var database = await CatalogPostgresFixture.CreateAsync();
        await using var scope = database.CreateScope();
        var api = scope.ServiceProvider.GetRequiredService<IBillerCatalogApi>();
        var biller = AssertSuccess(await api.UpsertBillerAsync(BillerCommand(FirstBiller)));
        AssertSuccess(await api.UpsertBillerAsync(BillerCommand(SecondBiller)));
        var firstService = AssertSuccess(await api.UpsertServiceAsync(MeterServiceCommand(FirstService)));
        var secondService = AssertSuccess(await api.UpsertServiceAsync(MeterServiceCommand(SecondService)));

        var firstPage = AssertSuccess(await api.ListServicesAsync(new(FirstBiller, true, new PageRequest(1))));
        Assert.Equal(firstService.Service, Assert.Single(firstPage.Items).Service);
        Assert.NotNull(firstPage.NextCursor);
        var nextPage = AssertSuccess(await api.ListServicesAsync(new(FirstBiller, true, new PageRequest(1, firstPage.NextCursor))));
        Assert.Equal(secondService.Service, Assert.Single(nextPage.Items).Service);
        Assert.Null(nextPage.NextCursor);

        var disabled = AssertSuccess(await api.SetServiceAvailabilityAsync(
            new(Administrator, secondService.Service, false, "Maintenance", secondService.CatalogVersion)));
        Assert.False(disabled.IsServiceActive);
        Assert.Equal(firstService.Service,
            Assert.Single(AssertSuccess(await api.ListServicesAsync(new(FirstBiller, true, new PageRequest(10)))).Items).Service);

        AssertSuccess(await api.SetBillerAvailabilityAsync(
            new(Administrator, FirstBiller, false, "Maintenance", biller.CatalogVersion)));
        Assert.Equal(SecondBiller,
            Assert.Single(AssertSuccess(await api.ListBillersAsync(new(true, new PageRequest(10)))).Items).BillerId);
        Assert.Empty(AssertSuccess(await api.ListServicesAsync(new(FirstBiller, true, new PageRequest(10)))).Items);
        Assert.False(AssertSuccess(await api.GetServiceAsync(new(firstService.Service))).IsBillerActive);
        Assert.Equal(ErrorCode.ServiceDisabled, (await api.GetInputSchemaAsync(new(firstService.Service))).Error);
    }

    [CatalogPostgresFact]
    public async Task Concurrent_updates_with_the_same_version_allow_one_winner()
    {
        await using var database = await CatalogPostgresFixture.CreateAsync();
        await using var scope = database.CreateScope();
        await using var otherScope = database.CreateScope();
        var firstApi = scope.ServiceProvider.GetRequiredService<IBillerCatalogApi>();
        var otherApi = otherScope.ServiceProvider.GetRequiredService<IBillerCatalogApi>();
        var command = BillerCommand(FirstBiller);
        var created = AssertSuccess(await firstApi.UpsertBillerAsync(command));
        var change = command with { ExpectedVersion = created.CatalogVersion };

        var writes = await Task.WhenAll(firstApi.UpsertBillerAsync(change with { Name = "First edit" }),
            otherApi.UpsertBillerAsync(change with { Name = "Second edit" }));

        var winner = Assert.Single(writes, result => result.IsSuccess).Value!;
        Assert.Equal(ErrorCode.InvalidTransition, Assert.Single(writes, result => !result.IsSuccess).Error);
        Assert.True(winner.CatalogVersion > created.CatalogVersion);
        Assert.Equal(winner, Assert.Single(AssertSuccess(await firstApi.ListBillersAsync(new(true, new PageRequest(10)))).Items));
        Assert.Equal(2L, await database.CountAuditRowsAsync());
    }

    [CatalogPostgresFact]
    public async Task Audit_failure_rolls_back_the_catalog_write_and_the_audit_row()
    {
        await using var database = await CatalogPostgresFixture.CreateAsync();
        await using var scope = database.CreateScope();
        var api = scope.ServiceProvider.GetRequiredService<IBillerCatalogApi>();
        var command = BillerCommand(FirstBiller);
        database.Audit.RejectWrites = true;

        var rejected = await api.UpsertBillerAsync(command);

        Assert.Equal(ErrorCode.TransientInfrastructureError, rejected.Error);
        Assert.Empty(AssertSuccess(await api.ListBillersAsync(new(false, new PageRequest(10)))).Items);
        Assert.Equal(0L, await database.CountAuditRowsAsync());

        database.Audit.RejectWrites = false;
        AssertSuccess(await api.UpsertBillerAsync(command));
        Assert.Equal(1L, await database.CountAuditRowsAsync());
    }

    [CatalogPostgresFact]
    public async Task Active_service_requires_a_registered_integration()
    {
        await using var database = await CatalogPostgresFixture.CreateAsync(integrationRegistered: false);
        await using var scope = database.CreateScope();
        var api = scope.ServiceProvider.GetRequiredService<IBillerCatalogApi>();
        AssertSuccess(await api.UpsertBillerAsync(BillerCommand(FirstBiller)));

        var rejected = await api.UpsertServiceAsync(MeterServiceCommand(FirstService));

        Assert.Equal(ErrorCode.BillerUnavailable, rejected.Error);
        Assert.Empty(AssertSuccess(await api.ListServicesAsync(new(FirstBiller, false, new PageRequest(10)))).Items);
        Assert.Equal(1L, await database.CountAuditRowsAsync());
    }

    private static UpsertBillerCommand BillerCommand(Guid billerId) =>
        new(Administrator, billerId, "Electricity provider", true, null);

    private static UpsertServiceCommand MeterServiceCommand(Guid serviceId)
    {
        var meterField = Assert.Single(ContractFixtures.MeterInputSchema().Fields) with
        {
            Constraints = new InputFieldConstraints(MinimumLength: 10, MaximumLength: 10, Format: "[0-9]{10}")
        };
        return new UpsertServiceCommand(Administrator, new ServiceKey(FirstBiller, serviceId),
            $"Electricity {serviceId}", true, new Money(5m), new Money(1_000m), new InputSchemaDefinition([meterField]), null);
    }

    private static BillInputs Input(string version, params (string Key, BillInputKind Kind, object Value)[] fields) =>
        new(version, fields.ToImmutableDictionary(field => field.Key,
            field => new BillInputValue(field.Kind, JsonSerializer.SerializeToElement(field.Value)), StringComparer.Ordinal));

    private static T AssertSuccess<T>(Result<T> result) where T : class
    {
        Assert.True(result.IsSuccess, $"Unexpected result {result.Error} ({result.CorrelationId}).");
        return Assert.IsType<T>(result.Value);
    }
}
