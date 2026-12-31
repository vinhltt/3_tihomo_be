using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Infrastructure.Repositories;

/// <summary>
///     (EN) PostgreSQL implementation of <see cref="IAccountBalanceRepository" />.<br />
///     (VI) Triển khai PostgreSQL của <see cref="IAccountBalanceRepository" />.
/// </summary>
public class AccountBalanceRepository(CoreFinanceDbContext context, ICurrentUserContext currentUser)
    : IAccountBalanceRepository
{
    private const string RecalculateSql = """
        WITH running AS (
          SELECT t.id, a.initial_balance + SUM(t.revenue_amount - t.spent_amount)
                 OVER (ORDER BY t.transaction_date, t.no, t.id ROWS UNBOUNDED PRECEDING) AS balance
          FROM transactions t JOIN accounts a ON a.id = t.account_id
          WHERE a.id = @account AND a.user_id = @owner AND t.user_id = @owner AND t.is_deleted IS NULL
        ), updated AS (
          UPDATE transactions t SET balance = r.balance FROM running r
          WHERE t.id = r.id AND (@from::timestamp IS NULL OR t.transaction_date >= @from)
            AND t.balance IS DISTINCT FROM r.balance AND NOT t.is_balance_locked
        )
        UPDATE accounts a SET current_balance = a.initial_balance + COALESCE((
          SELECT SUM(t.revenue_amount - t.spent_amount) FROM transactions t
          WHERE t.account_id = a.id AND t.user_id = @owner AND t.is_deleted IS NULL), 0)
        WHERE a.id = @account AND a.user_id = @owner;
        """;

    private const string ClearAvailableLimitsSql = """
        UPDATE transactions t SET available_limit = NULL FROM accounts a
        WHERE a.id = t.account_id AND a.id = @account AND a.user_id = @owner AND t.user_id = @owner
          AND t.available_limit IS NOT NULL;
        """;

    // Flips only the flags that differ from "up to @through" in the order of the database guard; without it none is.
    private const string SetLockedRowsSql = """
        SELECT set_config('corefinance.balance_lock', 'on', true);
        UPDATE transactions t SET is_balance_locked = NOT t.is_balance_locked
        WHERE t.account_id = @account AND t.user_id = @owner AND t.is_deleted IS NULL
          AND t.is_balance_locked <> EXISTS (
            SELECT FROM transactions m
            WHERE m.id = @through AND m.account_id = @account AND m.user_id = @owner
              AND (t.transaction_date, t.no IS NULL, coalesce(t.no, 0), t.id)
                  <= (m.transaction_date, m.no IS NULL, coalesce(m.no, 0), m.id));
        """;

    private const string SetLockMarkerSql =
        "UPDATE accounts SET last_locked_transaction_id = @through WHERE id = @account AND user_id = @owner";

    /// <inheritdoc />
    public Task RecalculateAsync(Guid accountId, DateTime? from, CancellationToken cancellationToken = default)
    {
        NpgsqlParameter[] parameters =
        [
            new("account", accountId),
            new("owner", currentUser.UserId),
            // Without time zone, like the column: a UTC kind must not be shifted by the session time zone.
            new("from", NpgsqlDbType.Timestamp) { Value = (object?)from ?? DBNull.Value }
        ];
        return context.Database.ExecuteSqlRawAsync(RecalculateSql, parameters, cancellationToken);
    }

    /// <inheritdoc />
    public Task ClearAvailableLimitsAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        context.Database.ExecuteSqlRawAsync(ClearAvailableLimitsSql,
            [new NpgsqlParameter("account", accountId), new NpgsqlParameter("owner", currentUser.UserId)],
            cancellationToken);

    /// <inheritdoc />
    // The query filter of the model, composed around the SQL, drops a soft-deleted row.
    public Task<Account?> HoldAccountAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        context.Accounts.FromSqlRaw("SELECT * FROM accounts WHERE id = @account AND user_id = @owner FOR UPDATE",
                new NpgsqlParameter("account", accountId), new NpgsqlParameter("owner", currentUser.UserId))
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public Task<Transaction?> HoldTransactionAsync(Guid accountId, Guid transactionId,
        CancellationToken cancellationToken = default) =>
        // xmin is a system column, which * leaves out.
        context.Transactions.FromSqlRaw(
                "SELECT *, xmin FROM transactions WHERE id = @transaction AND account_id = @account " +
                "AND user_id = @owner FOR UPDATE",
                new NpgsqlParameter("transaction", transactionId), new NpgsqlParameter("account", accountId),
                new NpgsqlParameter("owner", currentUser.UserId))
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public Task SetLockedRowsAsync(Guid accountId, Guid? through, CancellationToken cancellationToken = default) =>
        context.Database.ExecuteSqlRawAsync(SetLockedRowsSql, LockParameters(accountId, through), cancellationToken);

    /// <inheritdoc />
    public Task SetLockMarkerAsync(Guid accountId, Guid? through, CancellationToken cancellationToken = default) =>
        context.Database.ExecuteSqlRawAsync(SetLockMarkerSql, LockParameters(accountId, through), cancellationToken);

    private NpgsqlParameter[] LockParameters(Guid accountId, Guid? through) =>
    [
        new("account", accountId),
        new("owner", currentUser.UserId),
        new("through", NpgsqlDbType.Uuid) { Value = (object?)through ?? DBNull.Value }
    ];
}
