using System.Collections.Immutable;
using System.Text.Json;
using Npgsql;
using PayLink.AccountsWallet.Application;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Domain;
using PayLink.Audit.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.AccountsWallet.Infrastructure;

internal sealed class PostgresAccountsWalletRepository(PostgresCommandFactory commands)
    : IAccountsWalletRepository
{
    private const string AccountColumns = """
        account_id, role, display_name, mobile_number, password_hash, is_active, is_blocked,
        verification_level, mobile_verified, daily_limit, push_contact_reference,
        protected_contact_reference, mobile_code_hash, mobile_code_expires_at_utc,
        mobile_code_attempts, version, created_at_utc
        """;

    public async Task<bool> CreateAccountAsync(
        AccountRecord account,
        Guid walletId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var accountCommand = commands.CreateCommand("""
            INSERT INTO accounts_wallet.accounts (
                account_id, role, display_name, mobile_number, password_hash, is_active, is_blocked,
                verification_level, mobile_verified, daily_limit, push_contact_reference,
                protected_contact_reference, mobile_code_hash, mobile_code_expires_at_utc,
                mobile_code_attempts, version, created_at_utc
            )
            VALUES (
                @account_id, @role, @display_name, @mobile_number, @password_hash, @is_active, @is_blocked,
                @verification_level, @mobile_verified, @daily_limit, @push_contact_reference,
                @protected_contact_reference, @mobile_code_hash, @mobile_code_expires_at_utc,
                @mobile_code_attempts, @version, @created_at_utc
            )
            ON CONFLICT (mobile_number) DO NOTHING
            RETURNING account_id;
            """, transaction);
        AddAccountParameters(accountCommand, account);
        if (await accountCommand.ExecuteScalarAsync(cancellationToken) is null)
        {
            return false;
        }

        await using var walletCommand = commands.CreateCommand("""
            INSERT INTO accounts_wallet.wallets (wallet_id, owner_account_id)
            VALUES (@wallet_id, @account_id);
            """, transaction);
        Add(walletCommand, "wallet_id", walletId);
        Add(walletCommand, "account_id", account.AccountId);
        await walletCommand.ExecuteNonQueryAsync(cancellationToken);
        return true;
    }

    public async Task<AccountRecord?> GetAccountAsync(
        Guid accountId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand(
            $"SELECT {AccountColumns} FROM accounts_wallet.accounts WHERE account_id = @account_id;",
            transaction);
        Add(command, "account_id", accountId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadAccount(reader) : null;
    }

    public async Task<AccountRecord?> GetAccountByMobileAsync(
        string mobileNumber,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand(
            $"SELECT {AccountColumns} FROM accounts_wallet.accounts WHERE mobile_number = @mobile_number;",
            transaction);
        Add(command, "mobile_number", mobileNumber);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadAccount(reader) : null;
    }

    public async Task UpdateMobileChallengeAsync(
        Guid accountId,
        string codeHash,
        DateTimeOffset expiresAtUtc,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            UPDATE accounts_wallet.accounts
            SET mobile_code_hash = @code_hash,
                mobile_code_expires_at_utc = @expires_at_utc,
                mobile_code_attempts = 0,
                version = version + 1
            WHERE account_id = @account_id AND mobile_verified = false;
            """, transaction);
        Add(command, "code_hash", codeHash);
        Add(command, "expires_at_utc", expiresAtUtc.UtcDateTime);
        Add(command, "account_id", accountId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<int> IncrementMobileCodeAttemptsAsync(
        Guid accountId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            UPDATE accounts_wallet.accounts
            SET mobile_code_attempts = mobile_code_attempts + 1,
                mobile_code_hash = CASE
                    WHEN mobile_code_attempts + 1 >= @maximum_attempts THEN NULL
                    ELSE mobile_code_hash
                END,
                mobile_code_expires_at_utc = CASE
                    WHEN mobile_code_attempts + 1 >= @maximum_attempts THEN NULL
                    ELSE mobile_code_expires_at_utc
                END,
                version = version + 1
            WHERE account_id = @account_id AND mobile_code_hash IS NOT NULL
            RETURNING mobile_code_attempts;
            """, transaction);
        Add(command, "maximum_attempts", AccountLimits.MaximumMobileCodeAttempts);
        Add(command, "account_id", accountId);
        return await command.ExecuteScalarAsync(cancellationToken) is int attempts ? attempts : 0;
    }

    public async Task<AccountRecord?> CompleteMobileVerificationAsync(
        Guid accountId,
        DateTimeOffset verifiedAtUtc,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            UPDATE accounts_wallet.accounts
            SET mobile_verified = true,
                is_active = true,
                verification_level = 'Basic',
                daily_limit = @daily_limit,
                mobile_code_hash = NULL,
                mobile_code_expires_at_utc = NULL,
                mobile_code_attempts = 0,
                version = version + 1
            WHERE account_id = @account_id
                AND mobile_code_hash IS NOT NULL
                AND mobile_code_expires_at_utc > @verified_at_utc
            RETURNING account_id;
            """, transaction);
        Add(command, "daily_limit", AccountLimits.BasicDaily);
        Add(command, "account_id", accountId);
        Add(command, "verified_at_utc", verifiedAtUtc.UtcDateTime);
        if (await command.ExecuteScalarAsync(cancellationToken) is null)
        {
            return null;
        }

        return await GetAccountAsync(accountId, transaction, cancellationToken);
    }

    public async Task<VerificationRequestRecord?> GetVerificationRequestAsync(
        Guid verificationRequestId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT verification_request_id, account_id, protected_document_reference, status,
                reason, created_at_utc
            FROM accounts_wallet.verification_requests
            WHERE verification_request_id = @verification_request_id;
            """, transaction);
        Add(command, "verification_request_id", verificationRequestId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadVerificationRequest(reader) : null;
    }

    public async Task<VerificationRequestRecord?> GetPendingVerificationRequestAsync(
        Guid accountId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT verification_request_id, account_id, protected_document_reference, status,
                reason, created_at_utc
            FROM accounts_wallet.verification_requests
            WHERE account_id = @account_id AND status = 'Pending';
            """, transaction);
        Add(command, "account_id", accountId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadVerificationRequest(reader) : null;
    }

    public async Task CreateVerificationRequestAsync(
        VerificationRequestRecord request,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO accounts_wallet.verification_requests (
                verification_request_id, account_id, protected_document_reference, status, reason, created_at_utc
            )
            VALUES (
                @verification_request_id, @account_id, @protected_document_reference, @status, @reason, @created_at_utc
            );
            """, transaction);
        Add(command, "verification_request_id", request.VerificationRequestId);
        Add(command, "account_id", request.AccountId);
        Add(command, "protected_document_reference", request.ProtectedDocumentReference);
        Add(command, "status", request.Status.ToString());
        Add(command, "reason", request.Reason);
        Add(command, "created_at_utc", request.CreatedAtUtc.UtcDateTime);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<AccountRecord?> CompleteVerificationReviewAsync(
        VerificationRequestRecord request,
        ActorIdentity reviewer,
        DateTimeOffset reviewedAtUtc,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var requestCommand = commands.CreateCommand("""
            UPDATE accounts_wallet.verification_requests
            SET status = @status,
                reason = @reason,
                reviewed_at_utc = @reviewed_at_utc,
                reviewed_by_account_id = @reviewed_by_account_id
            WHERE verification_request_id = @verification_request_id AND status = 'Pending';
            """, transaction);
        Add(requestCommand, "status", request.Status.ToString());
        Add(requestCommand, "reason", request.Reason);
        Add(requestCommand, "reviewed_at_utc", reviewedAtUtc.UtcDateTime);
        Add(requestCommand, "reviewed_by_account_id", reviewer.AccountId);
        Add(requestCommand, "verification_request_id", request.VerificationRequestId);
        if (await requestCommand.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            return null;
        }

        if (request.Status == VerificationRequestStatus.Approved)
        {
            await using var accountCommand = commands.CreateCommand("""
                UPDATE accounts_wallet.accounts
                SET verification_level = 'Verified',
                    daily_limit = @daily_limit,
                    version = version + 1
                WHERE account_id = @account_id;
                """, transaction);
            Add(accountCommand, "daily_limit", AccountLimits.VerifiedDaily);
            Add(accountCommand, "account_id", request.AccountId);
            await accountCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        return await GetAccountAsync(request.AccountId, transaction, cancellationToken);
    }

    public async Task<AccountRecord?> SetAccountBlockedAsync(
        Guid accountId,
        bool blocked,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            UPDATE accounts_wallet.accounts
            SET is_blocked = @blocked, version = version + 1
            WHERE account_id = @account_id
            RETURNING account_id;
            """, transaction);
        Add(command, "blocked", blocked);
        Add(command, "account_id", accountId);
        if (await command.ExecuteScalarAsync(cancellationToken) is null)
        {
            return null;
        }

        return await GetAccountAsync(accountId, transaction, cancellationToken);
    }

    public async Task InsertAccessSessionAsync(
        string tokenHash,
        Guid accountId,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset createdAtUtc,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO accounts_wallet.access_sessions (token_hash, account_id, expires_at_utc, created_at_utc)
            VALUES (@token_hash, @account_id, @expires_at_utc, @created_at_utc);
            """, transaction);
        Add(command, "token_hash", tokenHash);
        Add(command, "account_id", accountId);
        Add(command, "expires_at_utc", expiresAtUtc.UtcDateTime);
        Add(command, "created_at_utc", createdAtUtc.UtcDateTime);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<WalletRecord?> GetWalletByOwnerAsync(
        Guid ownerAccountId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT wallet_id, owner_account_id, version
            FROM accounts_wallet.wallets WHERE owner_account_id = @owner_account_id;
            """, transaction);
        Add(command, "owner_account_id", ownerAccountId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadWallet(reader) : null;
    }

    public async Task<WalletRecord?> GetWalletAsync(
        Guid walletId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT wallet_id, owner_account_id, version
            FROM accounts_wallet.wallets WHERE wallet_id = @wallet_id;
            """, transaction);
        Add(command, "wallet_id", walletId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadWallet(reader) : null;
    }

    public async Task<IReadOnlyList<WalletRecord>> LockWalletsAsync(
        IReadOnlyCollection<Guid> walletIds,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var ids = walletIds.Distinct().Order().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        await using var command = commands.CreateCommand("""
            SELECT wallet_id, owner_account_id, version
            FROM accounts_wallet.wallets
            WHERE wallet_id = ANY(@wallet_ids)
            ORDER BY wallet_id
            FOR UPDATE;
            """, transaction);
        Add(command, "wallet_ids", ids);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var wallets = new List<WalletRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            wallets.Add(ReadWallet(reader));
        }

        return wallets;
    }

    public async Task<WalletSnapshot?> GetWalletSnapshotAsync(
        Guid walletId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT w.wallet_id, w.owner_account_id, w.version,
                COALESCE(SUM(l.credit_amount - l.debit_amount)
                    FILTER (WHERE l.account_type = 'WalletAvailable'), 0),
                COALESCE(SUM(l.credit_amount - l.debit_amount)
                    FILTER (WHERE l.account_type = 'WalletHeld'), 0)
            FROM accounts_wallet.wallets w
            LEFT JOIN accounts_wallet.ledger_entries l ON l.wallet_id = w.wallet_id
            WHERE w.wallet_id = @wallet_id
            GROUP BY w.wallet_id, w.owner_account_id, w.version;
            """, transaction);
        Add(command, "wallet_id", walletId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new WalletSnapshot(
                reader.GetGuid(0),
                reader.GetGuid(1),
                new Money(reader.GetDecimal(3)),
                new Money(reader.GetDecimal(4)),
                reader.GetInt64(2))
            : null;
    }

    public async Task<decimal> GetDailyUsageAsync(
        Guid walletId,
        DateTimeOffset dayStartUtc,
        DateTimeOffset dayEndUtc,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT COALESCE(SUM(amount), 0)
            FROM accounts_wallet.wallet_holds
            WHERE wallet_id = @wallet_id
                AND created_at_utc >= @day_start_utc
                AND created_at_utc < @day_end_utc
                AND status IN ('Held', 'Captured');
            """, transaction);
        Add(command, "wallet_id", walletId);
        Add(command, "day_start_utc", dayStartUtc.UtcDateTime);
        Add(command, "day_end_utc", dayEndUtc.UtcDateTime);
        return (decimal)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("The daily usage query returned no value."));
    }

    public async Task InsertTransfersAsync(
        Guid transactionId,
        string operationKey,
        IReadOnlyList<LedgerTransfer> transfers,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        short sequence = 0;
        var affectedWalletIds = new HashSet<Guid>();
        foreach (var transfer in transfers)
        {
            if (transfer.Amount <= 0m)
            {
                throw new ArgumentOutOfRangeException(nameof(transfers), "Ledger transfers must be positive.");
            }

            await InsertPostingAsync(transfer, transfer.Sender, transfer.SenderWalletId,
                transfer.Amount, 0m, sequence++, transactionId, operationKey, transaction, cancellationToken);
            await InsertPostingAsync(transfer, transfer.Receiver, transfer.ReceiverWalletId,
                0m, transfer.Amount, sequence++, transactionId, operationKey, transaction, cancellationToken);
            if (transfer.SenderWalletId is Guid senderWalletId)
            {
                affectedWalletIds.Add(senderWalletId);
            }
            if (transfer.ReceiverWalletId is Guid receiverWalletId)
            {
                affectedWalletIds.Add(receiverWalletId);
            }
        }

        if (affectedWalletIds.Count > 0)
        {
            await using var versionCommand = commands.CreateCommand("""
                UPDATE accounts_wallet.wallets
                SET version = version + 1
                WHERE wallet_id = ANY(@wallet_ids);
                """, transaction);
            Add(versionCommand, "wallet_ids", affectedWalletIds.ToArray());
            await versionCommand.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task CreateHoldAsync(
        HoldRecord hold,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO accounts_wallet.wallet_holds (
                hold_id, payment_reference, wallet_id, amount, status, operation_key, created_at_utc, version
            )
            VALUES (
                @hold_id, @payment_reference, @wallet_id, @amount, @status, @operation_key, @created_at_utc, @version
            );
            """, transaction);
        Add(command, "hold_id", hold.HoldId);
        Add(command, "payment_reference", hold.PaymentReference);
        Add(command, "wallet_id", hold.WalletId);
        Add(command, "amount", hold.Amount);
        Add(command, "status", hold.Status.ToString());
        Add(command, "operation_key", hold.OperationKey);
        Add(command, "created_at_utc", hold.CreatedAtUtc.UtcDateTime);
        Add(command, "version", hold.Version);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<HoldRecord?> GetHoldByIdAsync(
        Guid holdId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT hold_id, payment_reference, wallet_id, amount, status, created_at_utc, version, operation_key
            FROM accounts_wallet.wallet_holds WHERE hold_id = @hold_id;
            """, transaction);
        Add(command, "hold_id", holdId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadHold(reader) : null;
    }

    public async Task<HoldRecord?> GetHoldByPaymentReferenceAsync(
        string paymentReference,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT hold_id, payment_reference, wallet_id, amount, status, created_at_utc, version, operation_key
            FROM accounts_wallet.wallet_holds WHERE payment_reference = @payment_reference;
            """, transaction);
        Add(command, "payment_reference", paymentReference);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadHold(reader) : null;
    }

    public async Task<bool> SetHoldStatusAsync(
        Guid holdId,
        HoldStatus expected,
        HoldStatus status,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            UPDATE accounts_wallet.wallet_holds
            SET status = @status, version = version + 1
            WHERE hold_id = @hold_id AND status = @expected;
            """, transaction);
        Add(command, "status", status.ToString());
        Add(command, "hold_id", holdId);
        Add(command, "expected", expected.ToString());
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<WalletOperationRecord?> GetOperationAsync(
        string operationKey,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT operation_key, operation_type, request_hash, transaction_id, correlation_id, result::text
            FROM accounts_wallet.wallet_operations WHERE operation_key = @operation_key;
            """, transaction);
        Add(command, "operation_key", operationKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new WalletOperationRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetGuid(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5))
            : null;
    }

    public async Task<bool> TryStartOperationAsync(
        WalletOperationRecord operation,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO accounts_wallet.wallet_operations (
                operation_key, operation_type, request_hash, transaction_id, correlation_id, created_at_utc
            )
            VALUES (
                @operation_key, @operation_type, @request_hash, @transaction_id, @correlation_id, @created_at_utc
            )
            ON CONFLICT (operation_key) DO NOTHING;
            """, transaction);
        Add(command, "operation_key", operation.OperationKey);
        Add(command, "operation_type", operation.OperationType);
        Add(command, "request_hash", operation.RequestHash);
        Add(command, "transaction_id", operation.TransactionId);
        Add(command, "correlation_id", operation.CorrelationId);
        Add(command, "created_at_utc", DateTimeOffset.UtcNow);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task CompleteOperationAsync(
        string operationKey,
        string resultJson,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            UPDATE accounts_wallet.wallet_operations
            SET result = CAST(@result AS jsonb)
            WHERE operation_key = @operation_key AND result IS NULL;
            """, transaction);
        Add(command, "result", resultJson);
        Add(command, "operation_key", operationKey);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException("The wallet operation result could not be recorded.");
        }
    }

    public async Task<Page<MovementView>> GetWalletHistoryAsync(
        Guid walletId,
        PageRequest page,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        if (!MovementHistoryCursorCodec.TryDecode(page.Cursor, out var cursor))
        {
            throw new ArgumentException("The wallet history cursor is invalid.", nameof(page));
        }

        await using var command = commands.CreateCommand("""
            SELECT transaction_id, movement_id, payment_reference, sender_financial_account_id,
                receiver_financial_account_id, amount, purpose, occurred_at_utc, actor_account_id,
                actor_role, actor_correlation_id, actor_original_initiator_account_id,
                actor_original_initiator_role, resulting_status
            FROM (
                SELECT DISTINCT ON (movement_id)
                    transaction_id, movement_id, payment_reference, sender_financial_account_id,
                    receiver_financial_account_id, amount, purpose, occurred_at_utc, actor_account_id,
                    actor_role, actor_correlation_id, actor_original_initiator_account_id,
                    actor_original_initiator_role, resulting_status
                FROM accounts_wallet.ledger_entries
                WHERE wallet_id = @wallet_id
                ORDER BY movement_id, entry_sequence
            ) movements
            WHERE (@cursor_time IS NULL OR (occurred_at_utc, movement_id)
                < (@cursor_time::timestamptz, @cursor_movement_id::uuid))
            ORDER BY occurred_at_utc DESC, movement_id DESC
            LIMIT @limit;
            """, transaction);
        Add(command, "wallet_id", walletId);
        Add(command, "cursor_time", cursor is null ? DBNull.Value : cursor.Value.OccurredAtUtc.UtcDateTime);
        Add(command, "cursor_movement_id", cursor is null ? DBNull.Value : cursor.Value.MovementId);
        Add(command, "limit", page.Limit + 1);
        var movements = await ReadMovementsAsync(command, cancellationToken);
        var hasMore = movements.Count > page.Limit;
        if (hasMore)
        {
            movements.RemoveAt(movements.Count - 1);
        }

        var nextCursor = hasMore
            ? MovementHistoryCursorCodec.Encode(movements[^1].OccurredAtUtc, movements[^1].MovementId)
            : null;
        return new Page<MovementView>(movements.ToImmutableArray(), page, nextCursor);
    }

    public async Task<ImmutableArray<MovementView>> GetPaymentMovementsAsync(
        string paymentReference,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT DISTINCT ON (movement_id)
                transaction_id, movement_id, payment_reference, sender_financial_account_id,
                receiver_financial_account_id, amount, purpose, occurred_at_utc, actor_account_id,
                actor_role, actor_correlation_id, actor_original_initiator_account_id,
                actor_original_initiator_role, resulting_status
            FROM accounts_wallet.ledger_entries
            WHERE payment_reference = @payment_reference
            ORDER BY movement_id, entry_sequence;
            """, transaction);
        Add(command, "payment_reference", paymentReference);
        var movements = await ReadMovementsAsync(command, cancellationToken);
        return movements
            .OrderByDescending(movement => movement.OccurredAtUtc)
            .ThenByDescending(movement => movement.MovementId)
            .ToImmutableArray();
    }

    public async Task<HoldSnapshot?> GetHoldSnapshotAsync(
        string paymentReference,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var hold = await GetHoldByPaymentReferenceAsync(paymentReference, transaction, cancellationToken);
        return hold is null
            ? null
            : new HoldSnapshot(
                hold.HoldId,
                hold.PaymentReference,
                hold.WalletId,
                new Money(hold.Amount),
                hold.Status,
                hold.CreatedAtUtc,
                hold.Version);
    }

    private async Task<List<MovementView>> ReadMovementsAsync(
        NpgsqlCommand command,
        CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var movements = new List<MovementView>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var originalInitiator = reader.IsDBNull(11) || reader.IsDBNull(12)
                ? null
                : new ActorIdentity(
                    reader.GetGuid(11),
                    Enum.Parse<ActorRole>(reader.GetString(12)));
            var actor = new ActorContext(
                reader.IsDBNull(8) ? null : reader.GetGuid(8),
                Enum.Parse<ActorRole>(reader.GetString(9)),
                reader.GetString(10),
                originalInitiator);
            movements.Add(new MovementView(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetGuid(3),
                reader.GetGuid(4),
                new Money(reader.GetDecimal(5)),
                reader.GetString(6),
                ToUtc(reader.GetDateTime(7)),
                actor,
                reader.GetString(13)));
        }

        return movements;
    }

    private async Task InsertPostingAsync(
        LedgerTransfer transfer,
        FinancialAccountReference account,
        Guid? walletId,
        decimal debit,
        decimal credit,
        short sequence,
        Guid transactionId,
        string operationKey,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO accounts_wallet.ledger_entries (
                entry_id, transaction_id, movement_id, operation_key, entry_sequence, wallet_id,
                financial_account_id, account_type, debit_amount, credit_amount, payment_reference,
                purpose, occurred_at_utc, actor_account_id, actor_role, actor_correlation_id,
                actor_original_initiator_account_id, actor_original_initiator_role,
                sender_financial_account_id, sender_financial_account_type,
                receiver_financial_account_id, receiver_financial_account_type, amount, resulting_status
            )
            VALUES (
                @entry_id, @transaction_id, @movement_id, @operation_key, @entry_sequence, @wallet_id,
                @financial_account_id, @account_type, @debit_amount, @credit_amount, @payment_reference,
                @purpose, @occurred_at_utc, @actor_account_id, @actor_role, @actor_correlation_id,
                @actor_original_initiator_account_id, @actor_original_initiator_role,
                @sender_financial_account_id, @sender_financial_account_type,
                @receiver_financial_account_id, @receiver_financial_account_type, @amount, @resulting_status
            );
            """, transaction);
        Add(command, "entry_id", Guid.NewGuid());
        Add(command, "transaction_id", transactionId);
        Add(command, "movement_id", transfer.MovementId);
        Add(command, "operation_key", operationKey);
        Add(command, "entry_sequence", sequence);
        Add(command, "wallet_id", walletId);
        Add(command, "financial_account_id", account.AccountId);
        Add(command, "account_type", account.Type.ToString());
        Add(command, "debit_amount", debit);
        Add(command, "credit_amount", credit);
        Add(command, "payment_reference", transfer.PaymentReference);
        Add(command, "purpose", transfer.Purpose);
        Add(command, "occurred_at_utc", transfer.OccurredAtUtc.UtcDateTime);
        Add(command, "actor_account_id", transfer.Actor.AccountId);
        Add(command, "actor_role", transfer.Actor.Role.ToString());
        Add(command, "actor_correlation_id", GetCorrelationId(transfer.Actor));
        Add(command, "actor_original_initiator_account_id", transfer.Actor.OriginalInitiator?.AccountId);
        Add(command, "actor_original_initiator_role", transfer.Actor.OriginalInitiator?.Role.ToString());
        Add(command, "sender_financial_account_id", transfer.Sender.AccountId);
        Add(command, "sender_financial_account_type", transfer.Sender.Type.ToString());
        Add(command, "receiver_financial_account_id", transfer.Receiver.AccountId);
        Add(command, "receiver_financial_account_type", transfer.Receiver.Type.ToString());
        Add(command, "amount", transfer.Amount);
        Add(command, "resulting_status", transfer.ResultingStatus);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddAccountParameters(NpgsqlCommand command, AccountRecord account)
    {
        Add(command, "account_id", account.AccountId);
        Add(command, "role", account.Role.ToString());
        Add(command, "display_name", account.Name);
        Add(command, "mobile_number", account.MobileNumber);
        Add(command, "password_hash", account.PasswordHash);
        Add(command, "is_active", account.IsActive);
        Add(command, "is_blocked", account.IsBlocked);
        Add(command, "verification_level", account.VerificationLevel.ToString());
        Add(command, "mobile_verified", account.MobileVerified);
        Add(command, "daily_limit", account.DailyLimit);
        Add(command, "push_contact_reference", account.PushContactReference);
        Add(command, "protected_contact_reference", account.ProtectedContactReference);
        Add(command, "mobile_code_hash", account.MobileCodeHash);
        Add(command, "mobile_code_expires_at_utc",
            account.MobileCodeExpiresAtUtc?.UtcDateTime);
        Add(command, "mobile_code_attempts", account.MobileCodeAttempts);
        Add(command, "version", account.Version);
        Add(command, "created_at_utc", account.CreatedAtUtc.UtcDateTime);
    }

    private static AccountRecord ReadAccount(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            Enum.Parse<ActorRole>(reader.GetString(1)),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetBoolean(5),
            reader.GetBoolean(6),
            Enum.Parse<VerificationLevel>(reader.GetString(7)),
            reader.GetBoolean(8),
            reader.GetDecimal(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.IsDBNull(13) ? null : ToUtc(reader.GetDateTime(13)),
            reader.GetInt32(14),
            reader.GetInt64(15),
            ToUtc(reader.GetDateTime(16)));

    private static WalletRecord ReadWallet(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2));

    private static VerificationRequestRecord ReadVerificationRequest(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            Enum.Parse<VerificationRequestStatus>(reader.GetString(3)),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            ToUtc(reader.GetDateTime(5)));

    private static HoldRecord ReadHold(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetGuid(2),
            reader.GetDecimal(3),
            Enum.Parse<HoldStatus>(reader.GetString(4)),
            ToUtc(reader.GetDateTime(5)),
            reader.GetInt64(6),
            reader.GetString(7));

    private static DateTimeOffset ToUtc(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static string GetCorrelationId(ActorContext actor) =>
        string.IsNullOrWhiteSpace(actor.CorrelationId) ? "accounts-wallet" : actor.CorrelationId;

    private static void Add(NpgsqlCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
}
