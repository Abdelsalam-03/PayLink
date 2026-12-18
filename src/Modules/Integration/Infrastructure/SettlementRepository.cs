using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Integration.Contracts.DTOs;
using NpgsqlTypes;

namespace PayLink.Integration.Infrastructure;

internal sealed record SettlementCandidate(SettlementImportResult Import, string SourceReference,
    string ProviderFileId, IReadOnlyList<SettlementRow> Rows);

internal sealed class SettlementRepository(PostgresCommandFactory commands)
{
    internal async Task<bool> TryInsertAsync(SettlementCandidate candidate, ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var item = candidate.Import;
        await using var command = commands.CreateCommand("""
            INSERT INTO integration.settlement_imports (
                import_id, biller_id, cairo_day, source_reference, provider_file_id, checksum,
                is_complete, is_verified, received_at_utc, row_count)
            VALUES (@import_id, @biller_id, @cairo_day, @source_reference, @provider_file_id,
                @checksum, @is_complete, @is_verified, @received_at_utc, @row_count)
            ON CONFLICT (biller_id, cairo_day, provider_file_id) DO NOTHING
            """, transaction);
        command.Parameters.AddWithValue("import_id", item.ImportId);
        command.Parameters.AddWithValue("biller_id", item.BillerId);
        command.Parameters.AddWithValue("cairo_day", item.CairoDay);
        command.Parameters.AddWithValue("source_reference", candidate.SourceReference);
        command.Parameters.AddWithValue("provider_file_id", candidate.ProviderFileId);
        command.Parameters.AddWithValue("checksum", item.Checksum);
        command.Parameters.AddWithValue("is_complete", item.IsComplete);
        command.Parameters.AddWithValue("is_verified", item.IsVerified);
        command.Parameters.AddWithValue("received_at_utc", item.ReceivedAtUtc);
        command.Parameters.AddWithValue("row_count", item.RowCount);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1) return false;

        foreach (var row in candidate.Rows)
        {
            await using var insert = commands.CreateCommand("""
                INSERT INTO integration.settlement_rows (import_id, source_row_id, payment_reference,
                    principal, outcome, received_at_utc)
                VALUES (@import_id, @source_row_id, @payment_reference, @principal, @outcome,
                    @received_at_utc)
                """, transaction);
            insert.Parameters.AddWithValue("import_id", item.ImportId);
            insert.Parameters.AddWithValue("source_row_id", row.SourceRowId);
            insert.Parameters.AddWithValue("payment_reference", row.PaymentReference);
            insert.Parameters.AddWithValue("principal", row.Principal.Amount);
            insert.Parameters.AddWithValue("outcome", row.Outcome.ToString());
            insert.Parameters.AddWithValue("received_at_utc", row.ReceivedAtUtc);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        return true;
    }

    internal async Task<(SettlementImportResult Import, string SourceReference)?> FindIdentityAsync(
        Guid billerId, DateOnly day, string fileId, ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT import_id, biller_id, cairo_day, checksum, is_complete, is_verified,
                received_at_utc, row_count, source_reference
            FROM integration.settlement_imports
            WHERE biller_id = @biller_id AND cairo_day = @cairo_day AND provider_file_id = @file_id
            """, transaction);
        command.Parameters.AddWithValue("biller_id", billerId);
        command.Parameters.AddWithValue("cairo_day", day);
        command.Parameters.AddWithValue("file_id", fileId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? (ReadImport(reader), reader.GetString(8)) : null;
    }

    internal async Task<SettlementImportResult?> GetImportAsync(Guid importId,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT import_id, biller_id, cairo_day, checksum, is_complete, is_verified,
                received_at_utc, row_count
            FROM integration.settlement_imports WHERE import_id = @import_id
            """, transaction);
        command.Parameters.AddWithValue("import_id", importId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadImport(reader) : null;
    }

    internal async Task<List<SettlementRow>> GetRowsAsync(Guid importId, string? afterRowId, int limit,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT payment_reference, principal, outcome, received_at_utc, source_row_id
            FROM integration.settlement_rows
            WHERE import_id = @import_id AND (@after_row_id IS NULL OR source_row_id > @after_row_id)
            ORDER BY source_row_id LIMIT @limit
            """, transaction);
        command.Parameters.AddWithValue("import_id", importId);
        command.Parameters.Add("after_row_id", NpgsqlDbType.Text).Value = (object?)afterRowId ?? DBNull.Value;
        command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<SettlementRow>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new SettlementRow(reader.GetString(0), new Money(reader.GetDecimal(1)),
                Enum.Parse<BillerOutcome>(reader.GetString(2)), reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetString(4)));
        }

        return rows;
    }

    private static SettlementImportResult ReadImport(System.Data.Common.DbDataReader reader) =>
        new(reader.GetGuid(0), reader.GetGuid(1), reader.GetFieldValue<DateOnly>(2), reader.GetString(3),
            reader.GetBoolean(4), reader.GetBoolean(5), reader.GetFieldValue<DateTimeOffset>(6), reader.GetInt32(7));
}
