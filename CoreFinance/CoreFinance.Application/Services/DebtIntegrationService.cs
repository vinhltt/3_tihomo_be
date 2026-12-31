using AutoMapper;
using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Interfaces;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using DisbursementResult = CoreFinance.Application.DTOs.DebtIntegration.DebtIntegrationResult<CoreFinance.Application.DTOs.DebtIntegration.DebtDisbursementResponse>;
using Outcome = CoreFinance.Application.Enums.ExpectedTransactionActionOutcome;
using PaymentResult = CoreFinance.Application.DTOs.DebtIntegration.DebtIntegrationResult<CoreFinance.Application.DTOs.DebtIntegration.DebtPaymentRecordResponse>;

namespace CoreFinance.Application.Services;

/// <inheritdoc />
public class DebtIntegrationService(
    IUnitOfWork unitOfWork,
    IValidator<DebtPaymentRecordRequest> recordValidator,
    IValidator<DebtDisbursementRequest> disbursementValidator,
    IValidator<TransactionCreateRequest> transactionValidator,
    IMapper mapper,
    ILogger<DebtIntegrationService> logger,
    TransactionWriteGuard writeGuard) : IDebtIntegrationService
{
    private const string DebtCurrency = "VND";

    private IBaseRepository<Transaction, Guid> Transactions => unitOfWork.Repository<Transaction, Guid>();
    private IBaseRepository<ExpectedTransaction, Guid> Installments => unitOfWork.Repository<ExpectedTransaction, Guid>();
    private IBaseRepository<Account, Guid> Accounts => unitOfWork.Repository<Account, Guid>();

    /// <inheritdoc />
    public Task<PaymentResult> RecordPaymentAsync(Guid debtId, Guid paymentId, DebtPaymentRecordRequest request,
        CancellationToken cancellationToken = default)
    {
        return unitOfWork.ExecuteDebtWriteAsync(logger, debtId, async () =>
        {
            if (await FindPaymentAsync(debtId, paymentId, cancellationToken) is { } recorded) return recorded;

            ExpectedTransaction? installment = null;
            if (request.InstallmentId is { } installmentId)
            {
                installment = await Installments.GetByIdAsync(installmentId, cancellationToken);
                if (installment?.DebtId != debtId)
                    return PaymentResult.Failure(Outcome.NotFound, CoreFinanceErrorCodes.DebtInstallmentNotFound, CoreFinanceMessages.DebtInstallmentNotFound);
            }

            var (account, existing, missing) = await LoadSourceAsync<DebtPaymentRecordResponse>(request.Mode,
                request.AccountId, request.TransactionId, cancellationToken);
            if (missing != null) return missing;
            recordValidator.ValidateAndThrow(request);

            var movement = new DebtMovement(debtId, paymentId, DebtLinkKind.Payment, request.Direction,
                request.Principal + request.Interest, request.PaymentDate, request.DebtName);
            if (installment != null && installment.Status != ExpectedTransactionStatus.Pending)
                return PaymentResult.Failure(Outcome.Conflict, CoreFinanceErrorCodes.DebtInstallmentNotPending, CoreFinanceMessages.DebtInstallmentNotPending);
            if (installment != null && installment.TransactionType !=
                (movement.Spends ? RecurringTransactionType.Expense : RecurringTransactionType.Income))
                return PaymentResult.Failure(Outcome.Conflict, CoreFinanceErrorCodes.DebtInstallmentDirectionMismatch, CoreFinanceMessages.DebtInstallmentDirectionMismatch);

            var (row, refusal) = await AttachAsync<DebtPaymentRecordResponse>(movement, account, existing, cancellationToken);
            if (row == null) return refusal!;
            if (installment != null)
            {
                installment.Status = ExpectedTransactionStatus.Confirmed;
                installment.ActualTransactionId = row.Id;
                installment.ProcessedAt = DateTime.UtcNow;
                installment.Stamp();
            }

            return PaymentResult.Success(ToPayment(row, installment?.Id));
        }, cancellationToken, () => FindPaymentAsync(debtId, paymentId, cancellationToken));
    }

    /// <inheritdoc />
    public Task<DebtIntegrationResult<bool>> ReleasePaymentAsync(Guid debtId, Guid paymentId,
        CancellationToken cancellationToken = default)
    {
        return unitOfWork.ExecuteDebtWriteAsync(logger, debtId, async () =>
        {
            // By link, never by creation reference: a released transaction may already stand for another payment.
            var row = await Transactions.GetNoTrackingEntities()
                .SingleOrDefaultAsync(t => t.DebtLinkId == paymentId, cancellationToken);
            if (row == null) return DebtIntegrationResult<bool>.Success(true);
            if (IsHeldElsewhere(row, debtId, paymentId, DebtLinkKind.Payment))
                return DebtIntegrationResult<bool>.Failure(Outcome.NotFound, CoreFinanceErrorCodes.DebtPaymentNotFound, CoreFinanceMessages.DebtPaymentNotFound);
            if (row.DebtLinkPermanent) return PermanentlyLocked();
            // The account lock comes before the row is read for writing: a lock to or unlock changes its xmin.
            await writeGuard.LockAccountsAsync([row.AccountId], cancellationToken);
            row = await Transactions.GetQueryableTable()
                .SingleAsync(t => t.DebtLinkId == paymentId, cancellationToken);

            var installment = await Installments.GetQueryableTable()
                .SingleOrDefaultAsync(i => i.DebtId == debtId && i.ActualTransactionId == row.Id, cancellationToken);
            if (installment != null)
            {
                installment.Status = ExpectedTransactionStatus.Pending;
                installment.ActualTransactionId = null;
                installment.ProcessedAt = null;
                installment.Stamp();
            }

            Unlink(row);
            return DebtIntegrationResult<bool>.Success(true);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<DisbursementResult> RecordDisbursementAsync(Guid debtId, DebtDisbursementRequest request,
        CancellationToken cancellationToken = default)
    {
        return unitOfWork.ExecuteDebtWriteAsync(logger, debtId, async () =>
        {
            if (await FindDisbursementAsync(debtId, cancellationToken) is { } recorded) return recorded;

            var (account, existing, missing) = await LoadSourceAsync<DebtDisbursementResponse>(request.Mode,
                request.AccountId, request.TransactionId, cancellationToken);
            if (missing != null) return missing;
            disbursementValidator.ValidateAndThrow(request);

            var (row, refusal) = await AttachAsync<DebtDisbursementResponse>(new DebtMovement(debtId, debtId,
                    DebtLinkKind.Disbursement, request.Direction, request.Amount, request.Date, request.DebtName),
                account, existing, cancellationToken);
            return row == null ? refusal! : DisbursementResult.Success(await ToDisbursementAsync(row, debtId, cancellationToken));
        }, cancellationToken, () => FindDisbursementAsync(debtId, cancellationToken));
    }

    /// <inheritdoc />
    public async Task<DisbursementResult> GetDisbursementAsync(Guid debtId, CancellationToken cancellationToken = default)
    {
        var row = await Transactions.GetNoTrackingEntities().SingleOrDefaultAsync(
            t => t.DebtLinkId == debtId && t.DebtLinkKind == DebtLinkKind.Disbursement, cancellationToken);
        return row == null
            ? DisbursementResult.Failure(Outcome.NotFound, CoreFinanceErrorCodes.DebtDisbursementNotFound, CoreFinanceMessages.DebtDisbursementNotFound)
            : DisbursementResult.Success(await ToDisbursementAsync(row, debtId, cancellationToken));
    }

    /// <inheritdoc />
    public Task<DebtIntegrationResult<bool>> DeleteAsync(Guid debtId, CancellationToken cancellationToken = default)
    {
        return unitOfWork.ExecuteDebtWriteAsync(logger, debtId, async () =>
        {
            // The account locks come before the rows are read for writing: a lock to or unlock changes their xmin.
            var links = await Transactions.GetNoTrackingEntities().Where(t => t.DebtId == debtId)
                .Select(t => new { t.AccountId, t.DebtLinkPermanent }).ToListAsync(cancellationToken);
            if (links.Any(t => t.DebtLinkPermanent)) return PermanentlyLocked();
            await writeGuard.LockAccountsAsync(links.Select(t => t.AccountId), cancellationToken);
            var linked = await Transactions.GetQueryableTable().Where(t => t.DebtId == debtId).ToListAsync(cancellationToken);
            var disbursements = linked.Where(row => IsOwnDisbursement(row, debtId)).ToList();
            foreach (var row in disbursements)
                await writeGuard.EnsureAfterLockAsync(row.AccountId, row.TransactionDate, row.No, row.Id,
                    cancellationToken);
            // Before the unlinking below, after which a disbursement can no longer be told apart.
            foreach (var row in disbursements)
                await writeGuard.MarkForRecalculationAsync(row.AccountId, row.TransactionDate, cancellationToken);

            await unitOfWork.CancelPendingInstallmentsAsync(debtId, bySettlement: false, cancellationToken);
            foreach (var row in linked)
            {
                if (IsOwnDisbursement(row, debtId)) row.SoftDelete();
                Unlink(row);
            }

            return DebtIntegrationResult<bool>.Success(true);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<DebtIntegrationResult<bool>> CloseAsync(Guid debtId, CancellationToken cancellationToken = default)
    {
        return unitOfWork.ExecuteDebtWriteAsync(logger, debtId, async () =>
        {
            await writeGuard.LockAccountsAsync(await Transactions.GetNoTrackingEntities().Where(t => t.DebtId == debtId)
                .Select(t => t.AccountId).ToListAsync(cancellationToken), cancellationToken);
            await unitOfWork.CancelPendingInstallmentsAsync(debtId, bySettlement: false, cancellationToken);
            var linked = await Transactions.GetQueryableTable().Where(t => t.DebtId == debtId).ToListAsync(cancellationToken);
            if (linked.Any(t => t.DebtLinkKind == DebtLinkKind.Payment))
                foreach (var row in linked.Where(t => !t.DebtLinkPermanent))
                {
                    row.DebtLinkPermanent = true;
                    row.Stamp();
                }

            return DebtIntegrationResult<bool>.Success(true);
        }, cancellationToken);
    }

    private async Task<PaymentResult?> FindPaymentAsync(Guid debtId, Guid paymentId, CancellationToken cancellationToken)
    {
        var row = await FindByReferenceAsync(paymentId, cancellationToken);
        if (row == null) return null;
        if (IsHeldElsewhere(row, debtId, paymentId, DebtLinkKind.Payment))
            return PaymentResult.Failure(Outcome.NotFound, CoreFinanceErrorCodes.DebtPaymentNotFound, CoreFinanceMessages.DebtPaymentNotFound);
        var installmentId = await Installments.GetNoTrackingEntities()
            .Where(i => i.DebtId == debtId && i.ActualTransactionId == row.Id)
            .Select(i => (Guid?)i.Id).SingleOrDefaultAsync(cancellationToken);
        return PaymentResult.Success(ToPayment(row, installmentId));
    }

    private async Task<DisbursementResult?> FindDisbursementAsync(Guid debtId, CancellationToken cancellationToken)
    {
        var row = await FindByReferenceAsync(debtId, cancellationToken);
        if (row == null) return null;
        return IsHeldElsewhere(row, debtId, debtId, DebtLinkKind.Disbursement)
            ? DisbursementResult.Failure(Outcome.NotFound, CoreFinanceErrorCodes.DebtDisbursementNotFound, CoreFinanceMessages.DebtDisbursementNotFound)
            : DisbursementResult.Success(await ToDisbursementAsync(row, debtId, cancellationToken));
    }

    // Ignore only the soft-delete filter: a creation reference outlives its row; the repository's owner predicate remains.
    private Task<Transaction?> FindByReferenceAsync(Guid reference, CancellationToken cancellationToken) =>
        Transactions.GetNoTrackingEntities().IgnoreQueryFilters().SingleOrDefaultAsync(
            t => t.DebtCreationRef == reference || t.DebtLinkId == reference, cancellationToken);

    // A creation reference outlives its link, so the row may now stand for another debt, payment or kind.
    private static bool IsHeldElsewhere(Transaction row, Guid debtId, Guid linkId, DebtLinkKind kind) =>
        row.DebtLinkId != null && (row.DebtLinkId != linkId || row.DebtId != debtId || row.DebtLinkKind != kind);

    // A payment also carries a creation reference, so only the debt's own disbursement may be deleted.
    private static bool IsOwnDisbursement(Transaction row, Guid debtId) =>
        row.DebtLinkKind == DebtLinkKind.Disbursement && row.DebtCreationRef == debtId;

    // Only what the mode uses is loaded: the account of a new transaction, or an existing transaction with its account.
    private async Task<(Account? Account, Transaction? Existing, DebtIntegrationResult<T>? Missing)> LoadSourceAsync<T>(
        string? mode, Guid? accountId, Guid? transactionId, CancellationToken cancellationToken)
    {
        Transaction? existing = null;
        var creates = mode == DebtIntegrationValues.ModeCreate;
        if (!creates && transactionId is { } id)
        {
            // Not tracked: a link reads the row again under the account lock.
            existing = await Transactions.GetNoTrackingEntities().SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
            if (existing == null)
                return (null, null, DebtIntegrationResult<T>.Failure(Outcome.NotFound, CoreFinanceErrorCodes.ActualTransactionNotFound, CoreFinanceMessages.ActualTransactionNotFound));
        }

        var sourceAccountId = creates ? accountId : existing?.AccountId;
        // A new transaction takes the account lock here, before the account is read; a link takes it after its checks.
        if (creates) await writeGuard.LockAccountsAsync([accountId], cancellationToken);
        var account = sourceAccountId == null
            ? null
            : await Accounts.GetNoTrackingEntities().SingleOrDefaultAsync(a => a.Id == sourceAccountId, cancellationToken);
        return creates && accountId != null && account == null
            ? (null, null, DebtIntegrationResult<T>.Failure(Outcome.NotFound, CoreFinanceErrorCodes.AccountNotFound, CoreFinanceMessages.AccountNotFound))
            : (account, existing, null);
    }

    // Every rule comes before the first write, so a refusal leaves both tables untouched.
    private async Task<(Transaction? Row, DebtIntegrationResult<T>? Refusal)> AttachAsync<T>(DebtMovement movement,
        Account? account, Transaction? existing, CancellationToken cancellationToken)
    {
        if (!string.Equals(account?.Currency, DebtCurrency, StringComparison.OrdinalIgnoreCase))
            return (null, DebtIntegrationResult<T>.Failure(Outcome.InvalidRequest, CoreFinanceErrorCodes.DebtAccountNotVnd, CoreFinanceMessages.DebtAccountNotVnd));
        if (existing == null) return (await CreateAsync(movement, account!, cancellationToken), null);
        if (await RefuseLinkAsync<T>(movement, existing, cancellationToken) is { } refused) return (null, refused);

        // The transaction may have changed while the lock was awaited, so it is read and checked again.
        await writeGuard.LockAccountsAsync([existing.AccountId], cancellationToken);
        var row = await Transactions.GetByIdAsync(existing.Id, cancellationToken);
        if (row == null)
            return (null, DebtIntegrationResult<T>.Failure(Outcome.NotFound, CoreFinanceErrorCodes.ActualTransactionNotFound, CoreFinanceMessages.ActualTransactionNotFound));
        // Only the lock of the account it left is held.
        if (row.AccountId != existing.AccountId)
            return (null, DebtIntegrationResult<T>.Failure(Outcome.Conflict, CoreFinanceErrorCodes.ConcurrencyConflict, CoreFinanceMessages.DebtDataChanged));
        if (await RefuseLinkAsync<T>(movement, row, cancellationToken) is { } changed) return (null, changed);

        // Marked before the row changes: saving the mark would otherwise save the link with it.
        await writeGuard.MarkForRecalculationAsync(row.AccountId, row.TransactionDate, cancellationToken);
        Link(row, movement);
        row.Stamp();
        return (row, null);
    }

    private async Task<DebtIntegrationResult<T>?> RefuseLinkAsync<T>(DebtMovement movement, Transaction existing,
        CancellationToken cancellationToken)
    {
        var (amount, otherSide) = movement.Spends
            ? (existing.SpentAmount, existing.RevenueAmount)
            : (existing.RevenueAmount, existing.SpentAmount);
        if (amount <= 0 || otherSide != 0)
            return DebtIntegrationResult<T>.Failure(Outcome.InvalidRequest, CoreFinanceErrorCodes.DebtTransactionDirectionMismatch, CoreFinanceMessages.DebtTransactionDirectionMismatch);
        if (amount != movement.Amount)
            return DebtIntegrationResult<T>.Failure(Outcome.InvalidRequest, CoreFinanceErrorCodes.DebtTransactionAmountMismatch, CoreFinanceMessages.DebtTransactionAmountMismatch);
        // Ignore only the soft-delete filter: a deleted period still reserves its transaction; the owner predicate remains.
        if (existing.DebtLinkId != null || await Installments.GetNoTrackingEntities().IgnoreQueryFilters()
                .AnyAsync(i => i.ActualTransactionId == existing.Id, cancellationToken))
            return DebtIntegrationResult<T>.Failure(Outcome.Conflict, CoreFinanceErrorCodes.AlreadyLinked, CoreFinanceMessages.DebtTransactionAlreadyLinked);
        return null;
    }

    private async Task<Transaction> CreateAsync(DebtMovement movement, Account account, CancellationToken cancellationToken)
    {
        DebtIntegrationValues.TryParseDate(movement.Date, out var date);
        var createRequest = new TransactionCreateRequest
        {
            AccountId = account.Id,
            TransactionDate = date,
            SpentAmount = movement.Spends ? movement.Amount : 0,
            RevenueAmount = movement.Spends ? 0 : movement.Amount,
            CategoryType = movement.Spends ? CategoryType.Expense : CategoryType.Income,
            CategorySummary = DebtIntegrationValues.Category,
            Description = movement.DebtName
        };
        transactionValidator.ValidateAndThrow(createRequest);
        TransactionWriteGuard.EnsureNotBeforeInitDate(account, date);

        var row = mapper.Map<Transaction>(createRequest);
        // The id is the last part of the position, so it is set before the position is checked.
        row.Id = Guid.CreateVersion7();
        Link(row, movement);
        row.DebtCreationRef = movement.LinkId;
        row.No = await writeGuard.NextNoAsync(account.Id, date, cancellationToken);
        await writeGuard.EnsureAfterLockAsync(row.AccountId, row.TransactionDate, row.No, row.Id, cancellationToken);
        await Transactions.CreateAsync(row, cancellationToken);
        await writeGuard.MarkForRecalculationAsync(row.AccountId, row.TransactionDate, cancellationToken);
        return row;
    }

    private static void Link(Transaction row, DebtMovement movement) =>
        (row.DebtId, row.DebtLinkId, row.DebtLinkKind) = (movement.DebtId, movement.LinkId, movement.Kind);

    private static void Unlink(Transaction row)
    {
        (row.DebtId, row.DebtLinkId, row.DebtLinkKind) = (null, null, null);
        row.Stamp();
    }

    private static DebtIntegrationResult<bool> PermanentlyLocked() => DebtIntegrationResult<bool>.Failure(Outcome.Conflict,
        CoreFinanceErrorCodes.DebtLinkedTransactionLocked, CoreFinanceMessages.DebtTransactionPermanentlyLocked);

    // A debt transaction has exactly one side, so the sum is its amount.
    private static decimal AmountOf(Transaction row) => row.SpentAmount + row.RevenueAmount;

    private static DebtPaymentRecordResponse ToPayment(Transaction row, Guid? installmentId) => new()
    {
        TransactionId = row.Id,
        AccountId = row.AccountId,
        PaymentDate = DebtIntegrationValues.FormatDate(row.TransactionDate),
        Amount = AmountOf(row),
        InstallmentId = installmentId
    };

    private async Task<DebtDisbursementResponse> ToDisbursementAsync(Transaction row, Guid debtId,
        CancellationToken cancellationToken) => new()
    {
        TransactionId = row.Id,
        AccountId = row.AccountId,
        AccountName = await Accounts.GetNoTrackingEntities().Where(a => a.Id == row.AccountId).Select(a => a.Name)
            .SingleOrDefaultAsync(cancellationToken),
        Date = DebtIntegrationValues.FormatDate(row.TransactionDate),
        Amount = AmountOf(row),
        Origin = row.DebtCreationRef == debtId ? DebtIntegrationValues.OriginCreated : DebtIntegrationValues.OriginLinked
    };

    /// <summary>
    ///     (EN) One money movement of a debt, shared by payments and the disbursement.<br />
    ///     (VI) Một dòng tiền của khoản nợ, dùng chung cho thanh toán và giải ngân.
    /// </summary>
    private sealed record DebtMovement(Guid DebtId, Guid LinkId, DebtLinkKind Kind, string? Direction, decimal Amount,
        string? Date, string? DebtName)
    {
        // Paying a borrowed debt spends and so does disbursing a lent one; the other two receive.
        public bool Spends => (Direction == DebtIntegrationValues.DirectionBorrow) == (Kind == DebtLinkKind.Payment);
    }
}
