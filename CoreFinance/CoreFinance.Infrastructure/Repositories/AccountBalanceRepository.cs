using CoreFinance.Domain.BaseRepositories;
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
}
