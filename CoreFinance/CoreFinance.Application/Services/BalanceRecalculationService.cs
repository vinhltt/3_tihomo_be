using CoreFinance.Application.Configuration;
using CoreFinance.Application.DTOs.Account;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Interfaces;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Contracts.Exceptions;

namespace CoreFinance.Application.Services;

/// <inheritdoc />
public class BalanceRecalculationService(
    IUnitOfWork unitOfWork,
    IAccountBalanceRepository accountBalances,
    TransactionWriteGuard writeGuard,
    TimeProvider timeProvider,
    IOptions<BalanceRecalculationSettings> settings,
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

    /// <inheritdoc />
    public async Task<AccountBalanceStatusResponse> RequestRecalculationAsync(Guid accountId, Guid transactionId,
        CancellationToken cancellationToken = default)
    {
        await RequireAccountAsync(accountId, cancellationToken);
        var transactionDate = await unitOfWork.Repository<Transaction, Guid>().GetNoTrackingEntities()
                                  .Where(row => row.Id == transactionId && row.AccountId == accountId)
                                  .Select(row => (DateTime?)row.TransactionDate)
                                  .SingleOrDefaultAsync(cancellationToken)
                              ?? throw NotFound();
        // After the ownership checks, so that the switch tells nothing about an account of someone else.
        if (!settings.Value.Enabled) throw new BalanceRecalculationDisabledException();

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await writeGuard.LockAccountsAsync([accountId], cancellationToken);
        await writeGuard.MarkForRecalculationAsync(accountId, transactionDate, cancellationToken, dueNow: true);
        await transaction.CommitAsync(cancellationToken);
        return new AccountBalanceStatusResponse { Status = BalanceRecalculationStatus.Pending };
    }

    /// <inheritdoc />
    public async Task<AccountBalanceStatusResponse> GetStatusAsync(Guid accountId,
        CancellationToken cancellationToken = default)
    {
        await RequireAccountAsync(accountId, cancellationToken);
        // No mark row reads as the default value, UpToDate.
        var status = await unitOfWork.Repository<AccountBalanceState, Guid>().GetNoTrackingEntities()
            .Where(state => state.AccountId == accountId)
            .Select(state => state.Status)
            .SingleOrDefaultAsync(cancellationToken);
        return new AccountBalanceStatusResponse { Status = status };
    }

    // A soft-deleted account keeps editable transactions, so it stays reachable here.
    private async Task RequireAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        // Drops the soft-delete filter only: the owner condition is a Where of the repository.
        var owned = await unitOfWork.Repository<Account, Guid>().GetNoTrackingEntities().IgnoreQueryFilters()
            .AnyAsync(account => account.Id == accountId, cancellationToken);
        if (!owned) throw NotFound();
    }

    // One message for every case, so that a foreign row cannot be told from a missing one.
    private static EntityNotFoundException NotFound() => new(CoreFinanceMessages.RecordNotFound);

    private Task<AccountBalanceState?> FindPendingMarkAsync(Guid accountId, DateTime dueAt,
        CancellationToken cancellationToken) =>
        unitOfWork.Repository<AccountBalanceState, Guid>().GetQueryableTable()
            .SingleOrDefaultAsync(state => state.AccountId == accountId &&
                                           state.Status == BalanceRecalculationStatus.Pending && state.DueAt == dueAt,
                cancellationToken);
}
