using System.Text.Json;
using NpgsqlTypes;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Fees.Application;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Domain;

namespace PayLink.Fees.Infrastructure;

internal sealed class PostgresFeesRepository(PostgresCommandFactory commands, IClock clock) : IFeesRepository
{
    private static readonly JsonSerializerOptions RuleJsonOptions = new()
    {
        AllowOutOfOrderMetadataProperties = true
    };
    public async Task<StoredFeeRule?> GetActiveRuleByServiceAsync(
        ServiceKey service, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            SELECT rule_id, biller_id, service_id, rule_json::text, is_active, version, revision
            FROM fees.fee_rules
            WHERE biller_id = @biller AND service_id = @service AND is_active = true
            LIMIT 1;
            """, transaction);
        cmd.Parameters.AddWithValue("biller", service.BillerId);
        cmd.Parameters.AddWithValue("service", service.ServiceId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadRule(reader) : null;
    }

    public async Task<StoredFeeRule?> GetRuleByIdAsync(
        Guid ruleId, ITransactionContext transaction, CancellationToken cancellationToken, bool forUpdate = false)
    {
        var lockClause = forUpdate ? " FOR UPDATE" : string.Empty;
        await using var cmd = commands.CreateCommand($"""
            SELECT rule_id, biller_id, service_id, rule_json::text, is_active, version, revision
            FROM fees.fee_rules
            WHERE rule_id = @id{lockClause};
            """, transaction);
        cmd.Parameters.AddWithValue("id", ruleId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadRule(reader) : null;
    }

    public async Task<StoredPromotion?> GetPromotionByBillerAsync(
        Guid billerId, ITransactionContext transaction, CancellationToken cancellationToken, bool forUpdate = false)
    {
        var lockClause = forUpdate ? " FOR UPDATE" : string.Empty;
        await using var cmd = commands.CreateCommand($"""
            SELECT promotion_id, biller_id, starts_on, ends_on_inclusive, version, revision
            FROM fees.promotions
            WHERE biller_id = @biller{lockClause};
            """, transaction);
        cmd.Parameters.AddWithValue("biller", billerId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPromotion(reader) : null;
    }

    public async Task<IReadOnlyList<StoredFeeRule>> ListRulesAsync(
        Guid? billerId,
        ServiceKey? service,
        bool activeOnly,
        Guid? afterRuleId,
        int limit,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            SELECT rule_id, biller_id, service_id, rule_json::text, is_active, version, revision
            FROM fees.fee_rules
            WHERE (@biller IS NULL OR biller_id = @biller)
              AND (@service_biller IS NULL OR (biller_id = @service_biller AND service_id = @service_id))
              AND (NOT @active_only OR is_active)
              AND (@after IS NULL OR rule_id > @after)
            ORDER BY rule_id ASC
            LIMIT @limit;
            """, transaction);
        cmd.Parameters.AddWithValue("biller", NpgsqlDbType.Uuid, (object?)billerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("service_biller", NpgsqlDbType.Uuid, (object?)service?.BillerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("service_id", NpgsqlDbType.Uuid, (object?)service?.ServiceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("active_only", activeOnly);
        cmd.Parameters.AddWithValue("after", NpgsqlDbType.Uuid, (object?)afterRuleId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("limit", limit);

        var items = new List<StoredFeeRule>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadRule(reader));
        }

        return items;
    }

    public async Task<StoredFeeRule?> TryUpsertRuleAsync(
        Guid ruleId,
        ServiceKey service,
        FeeRuleDefinition definition,
        bool isActive,
        long? expectedPreviousVersion,
        long nextVersion,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(definition, RuleJsonOptions);
        var sql = expectedPreviousVersion is null
            ? """
              INSERT INTO fees.fee_rules (rule_id, biller_id, service_id, rule_json, is_active, version, revision, updated_at)
              VALUES (@id, @biller, @service, @json, @active, @version, nextval('fees.pricing_revision_seq'), @now)
              ON CONFLICT (rule_id) DO NOTHING
              RETURNING rule_id, biller_id, service_id, rule_json::text, is_active, version, revision;
              """
            : """
              UPDATE fees.fee_rules
              SET biller_id = @biller,
                  service_id = @service,
                  rule_json = @json,
                  is_active = @active,
                  version = @version,
                  revision = nextval('fees.pricing_revision_seq'),
                  updated_at = @now
              WHERE rule_id = @id AND version = @prev_version
              RETURNING rule_id, biller_id, service_id, rule_json::text, is_active, version, revision;
              """;

        await using var cmd = commands.CreateCommand(sql, transaction);
        cmd.Parameters.AddWithValue("id", ruleId);
        cmd.Parameters.AddWithValue("biller", service.BillerId);
        cmd.Parameters.AddWithValue("service", service.ServiceId);
        cmd.Parameters.AddWithValue("json", NpgsqlDbType.Jsonb, json);
        cmd.Parameters.AddWithValue("active", isActive);
        cmd.Parameters.AddWithValue("version", nextVersion);
        cmd.Parameters.AddWithValue("now", clock.UtcNow.ToUniversalTime());
        if (expectedPreviousVersion is not null)
        {
            cmd.Parameters.AddWithValue("prev_version", expectedPreviousVersion.Value);
        }

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadRule(reader) : null;
    }

    public async Task<StoredPromotion?> TryUpsertPromotionAsync(
        Guid promotionId,
        Guid billerId,
        DateOnly startsOn,
        DateOnly endsOnInclusive,
        long? expectedPreviousVersion,
        long nextVersion,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var sql = expectedPreviousVersion is null
            ? """
              INSERT INTO fees.promotions (biller_id, promotion_id, starts_on, ends_on_inclusive, version, revision, updated_at)
              VALUES (@biller, @id, @starts, @ends, @version, nextval('fees.pricing_revision_seq'), @now)
              ON CONFLICT (biller_id) DO NOTHING
              RETURNING promotion_id, biller_id, starts_on, ends_on_inclusive, version, revision;
              """
            : """
              UPDATE fees.promotions
              SET starts_on = @starts,
                  ends_on_inclusive = @ends,
                  version = @version,
                  revision = nextval('fees.pricing_revision_seq'),
                  updated_at = @now
              WHERE biller_id = @biller AND version = @prev_version
              RETURNING promotion_id, biller_id, starts_on, ends_on_inclusive, version, revision;
              """;

        await using var cmd = commands.CreateCommand(sql, transaction);
        cmd.Parameters.AddWithValue("biller", billerId);
        cmd.Parameters.AddWithValue("id", promotionId);
        cmd.Parameters.AddWithValue("starts", startsOn);
        cmd.Parameters.AddWithValue("ends", endsOnInclusive);
        cmd.Parameters.AddWithValue("version", nextVersion);
        cmd.Parameters.AddWithValue("now", clock.UtcNow.ToUniversalTime());
        if (expectedPreviousVersion is not null)
        {
            cmd.Parameters.AddWithValue("prev_version", expectedPreviousVersion.Value);
        }

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPromotion(reader) : null;
    }

    public async Task<CommissionRecord?> GetCommissionByPaymentReferenceAsync(
        string paymentReference, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            SELECT commission_id, payment_reference, agent_account_id, fee_base, agreed_rate, amount, operation_key, recorded_at
            FROM fees.agent_commissions
            WHERE payment_reference = @ref;
            """, transaction);
        cmd.Parameters.AddWithValue("ref", paymentReference);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadCommission(reader) : null;
    }

    public async Task<CommissionRecord?> GetCommissionByOperationKeyAsync(
        string operationKey, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            SELECT commission_id, payment_reference, agent_account_id, fee_base, agreed_rate, amount, operation_key, recorded_at
            FROM fees.agent_commissions
            WHERE operation_key = @key;
            """, transaction);
        cmd.Parameters.AddWithValue("key", operationKey);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadCommission(reader) : null;
    }

    public async Task<CommissionRecord> InsertCommissionAsync(
        CommissionRecord record, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            INSERT INTO fees.agent_commissions
                (commission_id, payment_reference, agent_account_id, fee_base, agreed_rate, amount, operation_key, recorded_at)
            VALUES (@id, @ref, @agent, @fee_base, @rate, @amount, @key, @recorded_at)
            RETURNING commission_id, payment_reference, agent_account_id, fee_base, agreed_rate, amount, operation_key, recorded_at;
            """, transaction);
        cmd.Parameters.AddWithValue("id", record.CommissionId);
        cmd.Parameters.AddWithValue("ref", record.PaymentReference);
        cmd.Parameters.AddWithValue("agent", record.AgentAccountId);
        cmd.Parameters.AddWithValue("fee_base", record.FeeBase.Amount);
        cmd.Parameters.AddWithValue("rate", record.AgreedRate);
        cmd.Parameters.AddWithValue("amount", record.Amount.Amount);
        cmd.Parameters.AddWithValue("key", record.OperationKey.Value);
        cmd.Parameters.AddWithValue("recorded_at", record.RecordedAtUtc.ToUniversalTime());

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return ReadCommission(reader);
    }

    internal static FeeRuleDefinition DeserializeRuleDefinition(string json) =>
        JsonSerializer.Deserialize<FeeRuleDefinition>(json, RuleJsonOptions)
            ?? throw new InvalidOperationException("Stored fee rule JSON is invalid.");

    private static StoredFeeRule ReadRule(Npgsql.NpgsqlDataReader reader) =>
        new(reader.GetGuid(0),
            new ServiceKey(reader.GetGuid(1), reader.GetGuid(2)),
            DeserializeRuleDefinition(reader.GetString(3)),
            reader.GetBoolean(4),
            reader.GetInt64(5),
            reader.GetInt64(6));

    private static StoredPromotion ReadPromotion(Npgsql.NpgsqlDataReader reader) =>
        new(reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetFieldValue<DateOnly>(2),
            reader.GetFieldValue<DateOnly>(3),
            reader.GetInt64(4),
            reader.GetInt64(5));

    private static CommissionRecord ReadCommission(Npgsql.NpgsqlDataReader reader) =>
        new(reader.GetGuid(0),
            reader.GetString(1),
            reader.GetGuid(2),
            new Money(reader.GetDecimal(3)),
            reader.GetDecimal(4),
            new Money(reader.GetDecimal(5)),
            new OperationKey(reader.GetString(6)),
            reader.GetFieldValue<DateTimeOffset>(7));
}
