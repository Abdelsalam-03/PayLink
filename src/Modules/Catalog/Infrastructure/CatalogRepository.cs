using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Catalog.Contracts.DTOs;

namespace PayLink.Catalog.Infrastructure;

internal enum CatalogReadLock
{
    None,
    Share,
    Update
}

internal sealed record CatalogService(ServiceDescriptor Descriptor, InputSchema Schema);

internal sealed class CatalogRepository(PostgresCommandFactory commands)
{
    private const string ServiceColumns = """
        s.biller_id, s.service_id, b.name, s.name, b.is_active, s.is_active,
        s.minimum_principal, s.maximum_principal, s.schema_version, greatest(b.version, s.version)
        """;

    private const string LockBiller = """
        SELECT biller_id, name, is_active, version
        FROM catalog.billers WHERE biller_id = @biller_id FOR SHARE
        """;

    internal async Task<List<BillerSummary>> ListBillersAsync(
        bool activeOnly, Guid? after, int limit, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT biller_id, name, is_active, version FROM catalog.billers
            WHERE (NOT @active_only OR is_active) AND (@after IS NULL OR biller_id > @after)
            ORDER BY biller_id
            LIMIT @limit
            """, transaction);
        AddPageParameters(command, activeOnly, after, limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<BillerSummary>();
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(ReadBiller(reader));
        }

        return result;
    }

    internal async Task<List<ServiceDescriptor>> ListServicesAsync(
        Guid billerId, bool activeOnly, Guid? after, int limit,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand($"""
            SELECT {ServiceColumns}
            FROM catalog.services s JOIN catalog.billers b USING (biller_id)
            WHERE s.biller_id = @biller_id AND (NOT @active_only OR (s.is_active AND b.is_active))
                AND (@after IS NULL OR s.service_id > @after)
            ORDER BY s.service_id
            LIMIT @limit
            """, transaction);
        command.Parameters.AddWithValue("biller_id", billerId);
        AddPageParameters(command, activeOnly, after, limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<ServiceDescriptor>();
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(ReadServiceDescriptor(reader));
        }

        return result;
    }

    internal async Task<BillerSummary?> GetBillerAsync(
        Guid billerId, CatalogReadLock readLock, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        var rowLock = readLock switch
        {
            CatalogReadLock.Share => "FOR SHARE",
            CatalogReadLock.Update => "FOR UPDATE",
            _ => string.Empty
        };
        await using var command = commands.CreateCommand($"""
            SELECT biller_id, name, is_active, version
            FROM catalog.billers WHERE biller_id = @biller_id {rowLock}
            """, transaction);
        command.Parameters.AddWithValue("biller_id", billerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadBiller(reader) : null;
    }

    internal async Task<CatalogService?> GetServiceAsync(
        ServiceKey service, CatalogReadLock readLock, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        // Parent first, including when the requested service is about to be created.
        if (readLock != CatalogReadLock.None
            && await GetBillerAsync(service.BillerId, CatalogReadLock.Share, transaction, cancellationToken) is null)
        {
            return null;
        }

        var rowLock = readLock switch
        {
            CatalogReadLock.Share => "FOR SHARE OF s",
            CatalogReadLock.Update => "FOR UPDATE OF s",
            _ => string.Empty
        };
        await using var command = commands.CreateCommand($"""
            SELECT {ServiceColumns}, s.input_schema::text
            FROM catalog.services s JOIN catalog.billers b USING (biller_id)
            WHERE s.biller_id = @biller_id AND s.service_id = @service_id {rowLock}
            """, transaction);
        AddServiceKeyParameters(command, service);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadService(reader) : null;
    }

    internal async Task<BillerSummary?> SaveBillerAsync(
        Guid billerId, string name, bool isActive, long? expectedVersion,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        const string insert = """
            INSERT INTO catalog.billers (biller_id, name, is_active)
            VALUES (@biller_id, @name, @is_active)
            ON CONFLICT (biller_id) DO NOTHING
            RETURNING biller_id, name, is_active, version
            """;
        const string update = """
            UPDATE catalog.billers
            SET name = @name, is_active = @is_active, version = nextval('catalog.version_sequence')
            WHERE biller_id = @biller_id AND version = @expected_version
            RETURNING biller_id, name, is_active, version
            """;
        await using var command = commands.CreateCommand(expectedVersion.HasValue ? update : insert, transaction);
        command.Parameters.AddWithValue("biller_id", billerId);
        AddWriteParameters(command, name, isActive, expectedVersion);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadBiller(reader) : null;
    }

    internal async Task<CatalogService?> SaveServiceAsync(
        ServiceKey service, string name, bool isActive, Money min, Money max, InputSchemaDefinition schema,
        long? expectedVersion, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        const string insert = """
            INSERT INTO catalog.services (biller_id, service_id, name, is_active, minimum_principal, maximum_principal, input_schema)
            SELECT biller_id, @service_id, @name, @is_active, @min, @max, @schema FROM locked_biller
            ON CONFLICT (biller_id, service_id) DO NOTHING
            RETURNING *
            """;
        const string update = """
            UPDATE catalog.services s
            SET name = @name, is_active = @is_active, minimum_principal = @min, maximum_principal = @max,
                input_schema = @schema, version = nextval('catalog.version_sequence'),
                schema_version = CASE WHEN s.input_schema = @schema THEN s.schema_version
                                      ELSE nextval('catalog.schema_version_sequence') END
            FROM locked_biller b
            WHERE s.biller_id = b.biller_id AND s.service_id = @service_id
                AND greatest(b.version, s.version) = @expected_version
            RETURNING s.*
            """;
        var mutation = expectedVersion.HasValue ? update : insert;
        await using var command = commands.CreateCommand($"""
            WITH locked_biller AS MATERIALIZED ({LockBiller}), saved AS ({mutation})
            SELECT {ServiceColumns}, s.input_schema::text
            FROM saved s JOIN locked_biller b USING (biller_id)
            """, transaction);
        AddServiceKeyParameters(command, service);
        AddWriteParameters(command, name, isActive, expectedVersion);
        command.Parameters.AddWithValue("min", min.Amount);
        command.Parameters.AddWithValue("max", max.Amount);
        command.Parameters.AddWithValue("schema", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(schema));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadService(reader) : null;
    }

    private static BillerSummary ReadBiller(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetString(1), reader.GetBoolean(2), reader.GetInt64(3));

    private static ServiceDescriptor ReadServiceDescriptor(NpgsqlDataReader reader) => new(
        new ServiceKey(reader.GetGuid(0), reader.GetGuid(1)),
        reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5),
        new Money(reader.GetDecimal(6)), new Money(reader.GetDecimal(7)),
        reader.GetInt64(8).ToString(CultureInfo.InvariantCulture), reader.GetInt64(9));

    private static CatalogService ReadService(NpgsqlDataReader reader)
    {
        var descriptor = ReadServiceDescriptor(reader);
        var schema = JsonSerializer.Deserialize<InputSchemaDefinition>(reader.GetString(10))
            ?? throw new JsonException("The stored catalog input schema is missing.");
        return new CatalogService(descriptor, new InputSchema(descriptor.Service, descriptor.SchemaVersion, schema.Fields));
    }

    private static void AddPageParameters(NpgsqlCommand command, bool activeOnly, Guid? after, int limit)
    {
        command.Parameters.AddWithValue("active_only", activeOnly);
        command.Parameters.AddWithValue("after", NpgsqlDbType.Uuid, (object?)after ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", limit);
    }

    private static void AddServiceKeyParameters(NpgsqlCommand command, ServiceKey service)
    {
        command.Parameters.AddWithValue("biller_id", service.BillerId);
        command.Parameters.AddWithValue("service_id", service.ServiceId);
    }

    private static void AddWriteParameters(NpgsqlCommand command, string name, bool isActive, long? expectedVersion)
    {
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("is_active", isActive);
        if (expectedVersion.HasValue)
        {
            command.Parameters.AddWithValue("expected_version", expectedVersion.Value);
        }
    }
}
