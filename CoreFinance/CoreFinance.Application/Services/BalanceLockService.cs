using System.Globalization;
using CoreFinance.Application.DTOs.Account;
using CoreFinance.Application.Interfaces;
using CoreFinance.Application.Utilities;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts.Exceptions;

namespace CoreFinance.Application.Services;

/// <inheritdoc />
public class BalanceLockService(
    IUnitOfWork unitOfWork,
    IAccountBalanceRepository accountBalances,
    TransactionWriteGuard writeGuard,
    IValidator<BalanceLockRequest> lockValidator) : IBalanceLockService
{
    /// <inheritdoc />
    public async Task LockAsync(Guid accountId, Guid transactionId, BalanceLockRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var account = await HoldAccountAsync(accountId, cancellationToken);
        // Read before the flags are set: setting them changes the version of the row.
        var target = await HoldTransactionAsync(accountId, transactionId, cancellationToken);
        // After the 404 checks, so that the answer tells nothing about a target that cannot be reached.
        await lockValidator.ValidateAndThrowAsync(request, cancellationToken);
        // A lock changes the version of its target, so a repeated request cannot know the current one.
        if (account.LastLockedTransactionId == transactionId) return;
        // The locked rows end at the marker, so a locked target is before it.
        if (target.IsBalanceLocked) throw InvalidTarget();
        // The target row is held, so its version can be checked before any flag is written.
        if (target.Version != request.Version)
            throw new BalanceLockException(CoreFinanceErrorCodes.BalanceLockTargetChanged,
                CoreFinanceMessages.BalanceLockTargetChanged);

        await accountBalances.SetLockedRowsAsync(accountId, transactionId, cancellationToken);
        // Balances and limits are checked after the flags: from here on no other write changes the checked amounts.
        await EnsureReconciledAsync(account, target.TransactionDate, cancellationToken);
        await accountBalances.SetLockMarkerAsync(accountId, transactionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task UnlockAsync(Guid accountId, BalanceUnlockRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var account = await HoldAccountAsync(accountId, cancellationToken);
        if (request.TransactionId is { } transactionId &&
            !(await HoldTransactionAsync(accountId, transactionId, cancellationToken)).IsBalanceLocked)
            throw InvalidTarget();
        if (account.LastLockedTransactionId == request.TransactionId) return;

        await accountBalances.SetLockedRowsAsync(accountId, request.TransactionId, cancellationToken);
        await accountBalances.SetLockMarkerAsync(accountId, request.TransactionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Takes the account lock of every write, then holds the row against writers that do not take it.
    private async Task<Account> HoldAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await writeGuard.LockAccountsAsync([accountId], cancellationToken);
        return await accountBalances.HoldAccountAsync(accountId, cancellationToken) ?? throw NotFound();
    }

    private async Task<Transaction> HoldTransactionAsync(Guid accountId, Guid transactionId,
        CancellationToken cancellationToken) =>
        await accountBalances.HoldTransactionAsync(accountId, transactionId, cancellationToken) ?? throw NotFound();

    // The rows locked before passed these checks then and cannot have changed since, so all locked rows are read.
    private async Task EnsureReconciledAsync(Account account, DateTime targetDate, CancellationToken cancellationToken)
    {
        var accountId = account.Id;
        var locked = unitOfWork.Repository<Transaction, Guid>().GetNoTrackingEntities()
            .Where(row => row.AccountId == accountId && row.IsBalanceLocked);

        // A mark without a date starts at the first row. An account has at most one mark.
        var mark = await unitOfWork.Repository<AccountBalanceState, Guid>().GetNoTrackingEntities()
            .Where(state => state.AccountId == accountId &&
                            state.Status != BalanceRecalculationStatus.UpToDate &&
                            (state.RecalculateFrom == null || state.RecalculateFrom <= targetDate))
            .Select(state => (BalanceRecalculationStatus?)state.Status)
            .SingleOrDefaultAsync(cancellationToken);
        // A failed recalculation is not retried, so waiting does not help: it comes before the missing balance.
        if (mark == BalanceRecalculationStatus.Error)
            throw new BalanceLockException(CoreFinanceErrorCodes.BalanceLockPending,
                CoreFinanceMessages.BalanceLockRecalculationFailed);

        var missing = await locked.Where(row => row.Balance == null)
            .MinAsync(row => (DateTime?)row.TransactionDate, cancellationToken);
        if (missing is { } missingDate)
            throw new BalanceLockException(CoreFinanceErrorCodes.BalanceLockPending,
                Dated(CoreFinanceMessages.BalanceLockMissingBalanceFormat, missingDate));

        if (mark != null)
            throw new BalanceLockException(CoreFinanceErrorCodes.BalanceLockPending,
                CoreFinanceMessages.BalanceLockPending);

        var mismatch = await locked.Where(row => row.BalanceBank != null && row.BalanceBank != row.Balance)
            .MinAsync(row => (DateTime?)row.TransactionDate, cancellationToken);
        if (mismatch is { } mismatchDate)
            throw new BalanceLockException(CoreFinanceErrorCodes.BalanceLockMismatch,
                Dated(CoreFinanceMessages.BalanceLockMismatchFormat, mismatchDate));

        // AvailableLimit of another account type is what the client sent, so it is not reconciled.
        if (account.Type != AccountType.CreditCard) return;
        // A row that lacks one of the two numbers is not compared.
        var limitMismatch = await locked
            .Where(row => row.AvailableLimitBank != null && row.AvailableLimit != null &&
                          row.AvailableLimitBank != row.AvailableLimit)
            .MinAsync(row => (DateTime?)row.TransactionDate, cancellationToken);
        if (limitMismatch is { } limitDate)
            throw new BalanceLockException(CoreFinanceErrorCodes.AvailableLimitLockMismatch,
                Dated(CoreFinanceMessages.AvailableLimitLockMismatchFormat, limitDate));
    }

    // The message names the UTC+7 business day and no amount.
    private static string Dated(string format, DateTime stored) => string.Format(format,
        BusinessCalendar.DateOf(stored).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private static BalanceLockException InvalidTarget() => new(CoreFinanceErrorCodes.BalanceLockInvalidTarget,
        CoreFinanceMessages.BalanceLockInvalidTarget);

    // One message for every case, so that a foreign row cannot be told from a missing one.
    private static EntityNotFoundException NotFound() => new(CoreFinanceMessages.RecordNotFound);
}
