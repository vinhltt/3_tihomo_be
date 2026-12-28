using CoreFinance.Domain.BaseRepositories.Systems;
using CoreFinance.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CoreFinance.Infrastructure.Repositories.Systems;

/// <summary>
///     (EN) EF Core implementation of <see cref="IBalanceRecalculationSystemRepository" />.<br />
///     (VI) Triển khai EF Core của <see cref="IBalanceRecalculationSystemRepository" />.
/// </summary>
public class BalanceRecalculationSystemRepository(CoreFinanceDbContext context) : IBalanceRecalculationSystemRepository
{
    /// <inheritdoc />
    public IQueryable<DueBalanceRecalculation> GetDueRecalculations(DateTime now) =>
        context.AccountBalanceStates.AsNoTracking()
            .Where(s => s.Status == BalanceRecalculationStatus.Pending && s.DueAt <= now && s.UserId != null)
            .OrderBy(s => s.DueAt)
            .Select(s => new DueBalanceRecalculation(s.UserId!.Value, s.AccountId, s.DueAt));
}
