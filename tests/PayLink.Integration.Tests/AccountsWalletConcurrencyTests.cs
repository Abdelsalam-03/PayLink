using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PayLink.AccountsWallet.Contracts.Commands;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.Integration.Tests;

public sealed class AccountsWalletConcurrencyTests
{
    [PostgresFact]
    public async Task Two_simultaneous_holds_allow_only_one_when_balance_covers_one()
    {
        await using var database = await PostgresFixture.CreateAsync();
        await using var services = database.NewProvider(
            includeAuditModule: true,
            includeAccountsWalletModule: true);
        var migrations = services.GetRequiredService<MigrationRunner>();
        await migrations.ApplyAsync(default);

        var accountId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var actor = new ActorContext(accountId, ActorRole.Customer, "concurrency-test");

        await using (var dataSource = NpgsqlDataSource.Create(database.ConnectionString))
        await using (var connection = await dataSource.OpenConnectionAsync())
        {
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    INSERT INTO accounts_wallet.accounts
                        (account_id, role, display_name, mobile_number, password_hash, is_active, is_blocked,
                         verification_level, mobile_verified, daily_limit, version, created_at_utc)
                    VALUES (@accountId, 'Customer', 'Concurrency Customer', '+201000000001',
                            'test-digest', true, false, 'Basic', true, 5000, 1, @now);
                    INSERT INTO accounts_wallet.wallets (wallet_id, owner_account_id, version)
                    VALUES (@walletId, @accountId, 1);
                    """;
                command.Parameters.AddWithValue("accountId", accountId);
                command.Parameters.AddWithValue("walletId", walletId);
                command.Parameters.AddWithValue("now", database.Clock.UtcNow);
                await command.ExecuteNonQueryAsync();
            }

            await using (var command = connection.CreateCommand())
            {
                var transactionId = Guid.NewGuid();
                var movementId = Guid.NewGuid();
                var entryId = Guid.NewGuid();
                command.CommandText = """
                    INSERT INTO accounts_wallet.ledger_entries
                        (entry_id, transaction_id, movement_id, operation_key, entry_sequence, wallet_id,
                         financial_account_id, account_type, debit_amount, credit_amount, payment_reference,
                         purpose, occurred_at_utc, actor_account_id, actor_role, actor_correlation_id,
                         actor_original_initiator_account_id, actor_original_initiator_role, sender_financial_account_id,
                         sender_financial_account_type, receiver_financial_account_id,
                         receiver_financial_account_type, amount, resulting_status)
                    VALUES (@entryId, @transactionId, @movementId, 'seed-balance', 0, @walletId,
                            @walletId, 'WalletAvailable', 0, 100, NULL,
                            'Seed test balance', @now, @accountId, 'Customer', 'concurrency-test',
                            NULL, NULL, @fundingAccountId,
                            'FundingClearing', @walletId,
                            'WalletAvailable', 100, 'Committed');
                    """;
                command.Parameters.AddWithValue("entryId", entryId);
                command.Parameters.AddWithValue("transactionId", transactionId);
                command.Parameters.AddWithValue("movementId", movementId);
                command.Parameters.AddWithValue("walletId", walletId);
                command.Parameters.AddWithValue("accountId", accountId);
                command.Parameters.AddWithValue("fundingAccountId", Guid.Parse("73b992ad-1fa4-41d9-9917-29455d05589f"));
                command.Parameters.AddWithValue("now", database.Clock.UtcNow);
                await command.ExecuteNonQueryAsync();
            }
        }

        var wallets = services.GetRequiredService<IWalletApi>();
        var coordinator = services.GetRequiredService<ITransactionCoordinator>();
        var operationKey1 = new OperationKey("concurrency-hold-1");
        var operationKey2 = new OperationKey("concurrency-hold-2");

        var holdTask1 = coordinator.ExecuteAsync<Result<HoldResult>>(async (transaction, ct) =>
        {
            var result = await wallets.ReserveFundsAsync(
                new HoldRequest("PAY-CONCURRENT-1", walletId, new Money(60m), actor, operationKey1),
                transaction,
                ct);
            return result.IsSuccess
                ? TransactionDecision<Result<HoldResult>>.Commit(result)
                : TransactionDecision<Result<HoldResult>>.Rollback(result);
        });
        var holdTask2 = coordinator.ExecuteAsync<Result<HoldResult>>(async (transaction, ct) =>
        {
            var result = await wallets.ReserveFundsAsync(
                new HoldRequest("PAY-CONCURRENT-2", walletId, new Money(60m), actor, operationKey2),
                transaction,
                ct);
            return result.IsSuccess
                ? TransactionDecision<Result<HoldResult>>.Commit(result)
                : TransactionDecision<Result<HoldResult>>.Rollback(result);
        });

        var holdResults = await Task.WhenAll(holdTask1, holdTask2);
        Assert.Single(holdResults, result => result.IsSuccess);
        Assert.Single(holdResults, result =>
            result.Value is null && result.Error == ErrorCode.InsufficientFunds);

        var balance = await wallets.GetWalletBalanceAsync(
            new WalletBalanceQuery(actor, null, walletId));
        Assert.True(balance.IsSuccess);
        Assert.True(balance.Value!.Available.Amount >= 0m);
        Assert.True(balance.Value.Held.Amount >= 0m);
    }

}
