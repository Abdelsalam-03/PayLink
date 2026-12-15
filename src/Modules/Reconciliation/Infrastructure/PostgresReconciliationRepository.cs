using Npgsql;
using NpgsqlTypes;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Reconciliation.Application;
using PayLink.Reconciliation.Contracts.DTOs;
using PayLink.Reconciliation.Domain;

namespace PayLink.Reconciliation.Infrastructure;

internal sealed class PostgresReconciliationRepository(PostgresCommandFactory commands) : IReconciliationRepository
{
    public async Task UpsertPaymentProjectionAsync(
        PaymentProjectionRecord projection, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            INSERT INTO reconciliation.payment_projections
                (payment_reference, biller_id, service_id, principal, status, aggregate_version, updated_at)
            VALUES (@ref, @biller, @service, @principal, @status, @version, @updated_at)
            ON CONFLICT (payment_reference) DO UPDATE
            SET biller_id = EXCLUDED.biller_id,
                service_id = EXCLUDED.service_id,
                principal = EXCLUDED.principal,
                status = EXCLUDED.status,
                aggregate_version = EXCLUDED.aggregate_version,
                updated_at = EXCLUDED.updated_at
            WHERE reconciliation.payment_projections.aggregate_version < EXCLUDED.aggregate_version;
            """, transaction);
        cmd.Parameters.AddWithValue("ref", projection.PaymentReference);
        cmd.Parameters.AddWithValue("biller", projection.Service.BillerId);
        cmd.Parameters.AddWithValue("service", projection.Service.ServiceId);
        cmd.Parameters.AddWithValue("principal", projection.Principal.Amount);
        cmd.Parameters.AddWithValue("status", (short)projection.Status);
        cmd.Parameters.AddWithValue("version", projection.AggregateVersion);
        cmd.Parameters.AddWithValue("updated_at", projection.UpdatedAtUtc.ToUniversalTime());
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task UpsertSettlementImportAsync(
        SettlementImportRecord import, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            INSERT INTO reconciliation.settlement_imports
                (import_id, biller_id, cairo_day, checksum, is_complete, received_at, compared_run_id)
            VALUES (@id, @biller, @day, @checksum, @complete, @received, @run_id)
            ON CONFLICT (import_id) DO NOTHING;
            """, transaction);
        cmd.Parameters.AddWithValue("id", import.ImportId);
        cmd.Parameters.AddWithValue("biller", import.BillerId);
        cmd.Parameters.AddWithValue("day", import.CairoDay);
        cmd.Parameters.AddWithValue("checksum", import.Checksum);
        cmd.Parameters.AddWithValue("complete", import.IsComplete);
        cmd.Parameters.AddWithValue("received", import.ReceivedAtUtc.ToUniversalTime());
        cmd.Parameters.AddWithValue("run_id", NpgsqlDbType.Uuid, (object?)import.ComparedRunId ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SettlementImportRecord>> ListUncomparedImportsForDayAsync(
        DateOnly cairoDay, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            SELECT import_id, biller_id, cairo_day, checksum, is_complete, received_at, compared_run_id
            FROM reconciliation.settlement_imports
            WHERE cairo_day = @day AND compared_run_id IS NULL
            ORDER BY received_at ASC, import_id ASC;
            """, transaction);
        cmd.Parameters.AddWithValue("day", cairoDay);

        var list = new List<SettlementImportRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new SettlementImportRecord(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetFieldValue<DateOnly>(2),
                reader.GetString(3),
                reader.GetBoolean(4),
                reader.GetFieldValue<DateTimeOffset>(5),
                reader.IsDBNull(6) ? null : reader.GetGuid(6)));
        }
        return list;
    }

    public async Task<ReconciliationRun?> GetRunByImportAndCutoffAsync(
        Guid importId, DateTimeOffset cutoffUtc, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            SELECT run_id, import_id, biller_id, cairo_day, cutoff_utc, completed_at, is_evidence_complete, discrepancy_count
            FROM reconciliation.runs
            WHERE import_id = @import_id AND cutoff_utc = @cutoff;
            """, transaction);
        cmd.Parameters.AddWithValue("import_id", importId);
        cmd.Parameters.AddWithValue("cutoff", cutoffUtc.ToUniversalTime());

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadRun(reader) : null;
    }

    public async Task<ReconciliationRun?> GetRunByIdAsync(
        Guid runId, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            SELECT run_id, import_id, biller_id, cairo_day, cutoff_utc, completed_at, is_evidence_complete, discrepancy_count
            FROM reconciliation.runs
            WHERE run_id = @run_id;
            """, transaction);
        cmd.Parameters.AddWithValue("run_id", runId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadRun(reader) : null;
    }

    public async Task<ReconciliationRun> InsertRunAndDiscrepanciesAsync(
        ReconciliationRun run,
        IReadOnlyList<DiscrepancyRecord> discrepancies,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var insertRun = commands.CreateCommand("""
            INSERT INTO reconciliation.runs
                (run_id, import_id, biller_id, cairo_day, cutoff_utc, completed_at, is_evidence_complete, discrepancy_count)
            VALUES (@run_id, @import_id, @biller_id, @day, @cutoff, @completed, @complete, @count);
            """, transaction);
        insertRun.Parameters.AddWithValue("run_id", run.RunId);
        insertRun.Parameters.AddWithValue("import_id", run.ImportId);
        insertRun.Parameters.AddWithValue("biller_id", run.BillerId);
        insertRun.Parameters.AddWithValue("day", run.CairoDay);
        insertRun.Parameters.AddWithValue("cutoff", run.CutoffUtc.ToUniversalTime());
        insertRun.Parameters.AddWithValue("completed", run.CompletedAtUtc.ToUniversalTime());
        insertRun.Parameters.AddWithValue("complete", run.IsEvidenceComplete);
        insertRun.Parameters.AddWithValue("count", run.DiscrepancyCount);
        await insertRun.ExecuteNonQueryAsync(cancellationToken);

        foreach (var d in discrepancies)
        {
            await using var insertDiscrepancy = commands.CreateCommand("""
                INSERT INTO reconciliation.discrepancies
                    (discrepancy_id, run_id, biller_id, cairo_day, payment_reference,
                     paylink_status, paylink_principal, biller_status, biller_principal,
                     discrepancy_type, evidence_id, is_evidence_complete, review_state,
                     reviewer_account_id, review_reason, reviewed_at)
                VALUES
                    (@id, @run_id, @biller_id, @day, @ref,
                     @pl_status, @pl_principal, @b_status, @b_principal,
                     @type, @evidence_id, @complete, @review_state,
                     @reviewer, @reason, @reviewed_at);
                """, transaction);
            insertDiscrepancy.Parameters.AddWithValue("id", d.DiscrepancyId);
            insertDiscrepancy.Parameters.AddWithValue("run_id", d.RunId);
            insertDiscrepancy.Parameters.AddWithValue("biller_id", d.BillerId);
            insertDiscrepancy.Parameters.AddWithValue("day", d.CairoDay);
            insertDiscrepancy.Parameters.AddWithValue("ref", d.PaymentReference);
            insertDiscrepancy.Parameters.AddWithValue("pl_status", NpgsqlDbType.Smallint, (object?)(d.PayLinkStatus is null ? null : (short)d.PayLinkStatus.Value) ?? DBNull.Value);
            insertDiscrepancy.Parameters.AddWithValue("pl_principal", NpgsqlDbType.Numeric, (object?)d.PayLinkPrincipal?.Amount ?? DBNull.Value);
            insertDiscrepancy.Parameters.AddWithValue("b_status", NpgsqlDbType.Smallint, (object?)(d.BillerStatus is null ? null : (short)d.BillerStatus.Value) ?? DBNull.Value);
            insertDiscrepancy.Parameters.AddWithValue("b_principal", NpgsqlDbType.Numeric, (object?)d.BillerPrincipal?.Amount ?? DBNull.Value);
            insertDiscrepancy.Parameters.AddWithValue("type", (short)d.Type);
            insertDiscrepancy.Parameters.AddWithValue("evidence_id", NpgsqlDbType.Uuid, (object?)d.EvidenceId ?? DBNull.Value);
            insertDiscrepancy.Parameters.AddWithValue("complete", d.IsEvidenceComplete);
            insertDiscrepancy.Parameters.AddWithValue("review_state", (short)d.ReviewState);
            insertDiscrepancy.Parameters.AddWithValue("reviewer", NpgsqlDbType.Uuid, (object?)d.ReviewerAccountId ?? DBNull.Value);
            insertDiscrepancy.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)d.ReviewReason ?? DBNull.Value);
            insertDiscrepancy.Parameters.AddWithValue("reviewed_at", NpgsqlDbType.TimestampTz, (object?)d.ReviewedAtUtc?.ToUniversalTime() ?? DBNull.Value);
            await insertDiscrepancy.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var markImport = commands.CreateCommand("""
            UPDATE reconciliation.settlement_imports
            SET compared_run_id = COALESCE(compared_run_id, @run_id)
            WHERE import_id = @import_id;
            """, transaction);
        markImport.Parameters.AddWithValue("run_id", run.RunId);
        markImport.Parameters.AddWithValue("import_id", run.ImportId);
        await markImport.ExecuteNonQueryAsync(cancellationToken);

        return run;
    }

    public async Task<IReadOnlyList<ReconciliationRun>> ListRunsAsync(
        DateOnly? cairoDay,
        Guid? billerId,
        bool? isEvidenceComplete,
        (DateTimeOffset CompletedAtUtc, Guid RunId)? cursor,
        int limit,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var cursorClause = cursor.HasValue
            ? " AND (completed_at, run_id) < (@cursor_time, @cursor_id)"
            : string.Empty;
        await using var cmd = commands.CreateCommand($"""
            SELECT run_id, import_id, biller_id, cairo_day, cutoff_utc, completed_at, is_evidence_complete, discrepancy_count
            FROM reconciliation.runs
            WHERE (@day IS NULL OR cairo_day = @day)
              AND (@biller IS NULL OR biller_id = @biller)
              AND (@complete IS NULL OR is_evidence_complete = @complete){cursorClause}
            ORDER BY completed_at DESC, run_id DESC
            LIMIT @limit;
            """, transaction);
        cmd.Parameters.AddWithValue("day", NpgsqlDbType.Date, (object?)cairoDay ?? DBNull.Value);
        cmd.Parameters.AddWithValue("biller", NpgsqlDbType.Uuid, (object?)billerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("complete", NpgsqlDbType.Boolean, (object?)isEvidenceComplete ?? DBNull.Value);
        if (cursor.HasValue)
        {
            cmd.Parameters.AddWithValue("cursor_time", cursor.Value.CompletedAtUtc.ToUniversalTime());
            cmd.Parameters.AddWithValue("cursor_id", cursor.Value.RunId);
        }
        cmd.Parameters.AddWithValue("limit", limit);

        var list = new List<ReconciliationRun>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadRun(reader));
        }
        return list;
    }

    public async Task<IReadOnlyList<DiscrepancyRecord>> ListDiscrepanciesAsync(
        DateOnly? cairoDay,
        Guid? billerId,
        Guid? runId,
        DiscrepancyReviewState? reviewState,
        string? paymentReference,
        Guid? afterDiscrepancyId,
        int limit,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            SELECT discrepancy_id, run_id, biller_id, cairo_day, payment_reference,
                   paylink_status, paylink_principal, biller_status, biller_principal,
                   discrepancy_type, evidence_id, is_evidence_complete, review_state,
                   reviewer_account_id, review_reason, reviewed_at
            FROM reconciliation.discrepancies
            WHERE (@day IS NULL OR cairo_day = @day)
              AND (@biller IS NULL OR biller_id = @biller)
              AND (@run_id IS NULL OR run_id = @run_id)
              AND (@review_state IS NULL OR review_state = @review_state)
              AND (@ref IS NULL OR payment_reference = @ref)
              AND (@after IS NULL OR discrepancy_id > @after)
            ORDER BY discrepancy_id ASC
            LIMIT @limit;
            """, transaction);
        cmd.Parameters.AddWithValue("day", NpgsqlDbType.Date, (object?)cairoDay ?? DBNull.Value);
        cmd.Parameters.AddWithValue("biller", NpgsqlDbType.Uuid, (object?)billerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("run_id", NpgsqlDbType.Uuid, (object?)runId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("review_state", NpgsqlDbType.Smallint, (object?)(reviewState is null ? null : (short)reviewState.Value) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("ref", NpgsqlDbType.Text, string.IsNullOrWhiteSpace(paymentReference) ? DBNull.Value : paymentReference);
        cmd.Parameters.AddWithValue("after", NpgsqlDbType.Uuid, (object?)afterDiscrepancyId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("limit", limit);

        var list = new List<DiscrepancyRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadDiscrepancy(reader));
        }
        return list;
    }

    public async Task<DiscrepancyRecord?> GetDiscrepancyByIdAsync(
        Guid discrepancyId, ITransactionContext transaction, CancellationToken cancellationToken, bool forUpdate = false)
    {
        var lockClause = forUpdate ? " FOR UPDATE" : string.Empty;
        await using var cmd = commands.CreateCommand($"""
            SELECT discrepancy_id, run_id, biller_id, cairo_day, payment_reference,
                   paylink_status, paylink_principal, biller_status, biller_principal,
                   discrepancy_type, evidence_id, is_evidence_complete, review_state,
                   reviewer_account_id, review_reason, reviewed_at
            FROM reconciliation.discrepancies
            WHERE discrepancy_id = @id{lockClause};
            """, transaction);
        cmd.Parameters.AddWithValue("id", discrepancyId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadDiscrepancy(reader) : null;
    }

    public async Task<bool> TryMarkDiscrepancyReviewedAsync(
        DiscrepancyRecord updated, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            UPDATE reconciliation.discrepancies
            SET review_state = @state,
                reviewer_account_id = @reviewer,
                review_reason = @reason,
                reviewed_at = @reviewed_at
            WHERE discrepancy_id = @id AND review_state = 0;
            """, transaction);
        cmd.Parameters.AddWithValue("id", updated.DiscrepancyId);
        cmd.Parameters.AddWithValue("state", (short)updated.ReviewState);
        cmd.Parameters.AddWithValue("reviewer", NpgsqlDbType.Uuid, (object?)updated.ReviewerAccountId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)updated.ReviewReason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("reviewed_at", NpgsqlDbType.TimestampTz, (object?)updated.ReviewedAtUtc?.ToUniversalTime() ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static ReconciliationRun ReadRun(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetGuid(2),
            reader.GetFieldValue<DateOnly>(3),
            reader.GetFieldValue<DateTimeOffset>(4),
            reader.GetFieldValue<DateTimeOffset>(5),
            reader.GetBoolean(6),
            reader.GetInt32(7));

    private static DiscrepancyRecord ReadDiscrepancy(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetGuid(2),
            reader.GetFieldValue<DateOnly>(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : (PaymentStatus)reader.GetInt16(5),
            reader.IsDBNull(6) ? null : new Money(reader.GetDecimal(6)),
            reader.IsDBNull(7) ? null : (BillerOutcome)reader.GetInt16(7),
            reader.IsDBNull(8) ? null : new Money(reader.GetDecimal(8)),
            (DiscrepancyType)reader.GetInt16(9),
            reader.IsDBNull(10) ? null : reader.GetGuid(10),
            reader.GetBoolean(11),
            (DiscrepancyReviewState)reader.GetInt16(12),
            reader.IsDBNull(13) ? null : reader.GetGuid(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15));
}
