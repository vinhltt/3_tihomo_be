using CoreFinance.Application.Interfaces;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CoreFinance.Application.Services;

/// <inheritdoc />
public class BalanceRecalculationService(
    IUnitOfWork unitOfWork,
    IAccountBalanceRepository accountBalances,
    TransactionWriteGuard writeGuard,
    TimeProvider timeProvider,
    ILogger<BalanceRecalculationService> logger) : IBalanceRecalculationService
{
    private const int MaxRetries = 5;
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public async Task RecalculateAsync(Guid accountId, DateTime dueAt, CancellationToken cancellationToken = default)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        // A statement of its own, so that the calculation sees every write committed before the lock was granted.
        await writeGuard.LockAccountsAsync([accountId], cancellationToken);
        var mark = await FindPendingMarkAsync(accountId, dueAt, cancellationToken);
        if (mark == null) return;

        await accountBalances.RecalculateAsync(accountId, mark.RecalculateFrom, cancellationToken);
        mark.Status = BalanceRecalculationStatus.UpToDate;
        mark.FailureCount = 0;
        await unitOfWork.Repository<AccountBalanceState, Guid>().UpdateAsync(mark, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task RecordFailureAsync(Guid accountId, DateTime dueAt, CancellationToken cancellationToken = default)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await writeGuard.LockAccountsAsync([accountId], cancellationToken);
        var mark = await FindPendingMarkAsync(accountId, dueAt, cancellationToken);
        if (mark == null) return;

        mark.FailureCount++;
        if (mark.FailureCount > MaxRetries)
            mark.Status = BalanceRecalculationStatus.Error;
        else
            mark.DueAt = timeProvider.GetUtcNow().UtcDateTime + FirstRetryDelay * (1 << (mark.FailureCount - 1));
        await unitOfWork.Repository<AccountBalanceState, Guid>().UpdateAsync(mark, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        if (mark.Status == BalanceRecalculationStatus.Error)
            logger.LogError("Balance recalculation stopped for account {AccountId} after {FailureCount} failures",
                accountId, mark.FailureCount);
    }

    private Task<AccountBalanceState?> FindPendingMarkAsync(Guid accountId, DateTime dueAt,
        CancellationToken cancellationToken) =>
        unitOfWork.Repository<AccountBalanceState, Guid>().GetQueryableTable()
            .SingleOrDefaultAsync(state => state.AccountId == accountId &&
                                           state.Status == BalanceRecalculationStatus.Pending && state.DueAt == dueAt,
                cancellationToken);
}
