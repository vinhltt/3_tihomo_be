using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PlanningInvestment.Application.DTOs.DebtPayment;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Services;

/// <inheritdoc />
/// <remarks>
///     (EN) The pending row is committed before CoreFinance is called, so a crash still shows the payment. Its id is the
///     reference in CoreFinance, which records one transaction per reference; the conditional update takes the principal off
///     once.<br />
///     (VI) Dòng chờ được commit trước khi gọi CoreFinance, nên khi sập vẫn thấy thanh toán. Id của nó là tham chiếu ở
///     CoreFinance, nơi ghi một giao dịch cho mỗi tham chiếu; update có điều kiện trừ gốc đúng một lần.
/// </remarks>
public sealed class DebtPaymentService(
    IDebtRepository debts,
    IBaseRepository<DebtPayment, Guid> payments,
    ICoreFinanceDebtClient coreFinance,
    IDebtPaymentCancellationService cancellation) : IDebtPaymentService
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<DebtPaymentResponse>> GetAllAsync(Guid debtId)
    {
        if (await debts.GetByIdNoTrackingAsync(debtId) == null) throw DebtRuleException.NotFound();
        var rows = await payments.GetNoTrackingEntities()
            .Where(payment => payment.DebtId == debtId)
            .OrderByDescending(payment => payment.CreatedAt).ThenByDescending(payment => payment.Id)
            .ToListAsync();
        return rows.Select(DebtPaymentResponse.From).ToList();
    }

    /// <inheritdoc />
    public Task<DebtPaymentResponse> CreateAsync(Guid debtId, DebtPaymentCreateRequest request) =>
        RecordAsync(DebtPaymentRules.ToPayment(debtId, request));

    /// <inheritdoc />
    public Task<DebtPaymentResponse> LinkAsync(Guid debtId, DebtPaymentLinkRequest request) =>
        RecordAsync(DebtPaymentRules.ToPayment(debtId, request));

    /// <inheritdoc />
    public async Task<DebtPaymentResponse> ResyncAsync(Guid debtId, Guid paymentId)
    {
        var request = await debts.ExecuteLockedAsync(debtId, async current =>
        {
            var debt = current ?? throw DebtRuleException.NotFound();
            var payment = await debts.GetPaymentForUpdateAsync(debtId, paymentId) ?? throw DebtRuleException.PaymentNotFound();
            if (payment.Status == DebtPaymentStatus.Cancelled) throw Cancelled();
            if (payment.Status != DebtPaymentStatus.Pending) return null;
            DebtOperationRules.EnsureAllowed(debt, DebtPaymentRules.ApplyOperation(payment));
            return DebtPaymentRules.ToCoreFinance(debt, payment);
        });
        if (request != null) await RecordAndApplyAsync(debtId, paymentId, request);
        return await GetAsync(paymentId);
    }

    private async Task<DebtPaymentResponse> RecordAsync(DebtPayment payment)
    {
        (Guid Id, CoreFinancePaymentRequest? Call) added;
        try
        {
            added = await AddAsync(payment);
        }
        catch (DbUpdateException)
        {
            // A request on another debt took the key, the transaction or the installment at the same time; it is visible now.
            added = await AddAsync(payment);
        }

        if (added.Call == null) return await GetAsync(added.Id);
        try
        {
            await RecordAndApplyAsync(payment.DebtId, payment.Id, added.Call);
        }
        catch (CoreFinanceRejectedException)
        {
            // Only the first call takes the row back; a later resync keeps it, and the owner cancels it.
            await debts.ExecuteLockedAsync(payment.DebtId, async _ =>
            {
                var row = await debts.GetPaymentForUpdateAsync(payment.DebtId, payment.Id);
                if (row is { Status: DebtPaymentStatus.Pending, PendingOperation: null }) payments.DeleteHard(row);
            });
            throw;
        }
        catch (CoreFinanceUnknownException)
        {
            // The payment stays pending, and the owner is warned.
        }

        return await GetAsync(payment.Id);
    }

    // Returns the call to make, or no call when the key belongs to a payment that is recorded already.
    private Task<(Guid Id, CoreFinancePaymentRequest? Call)> AddAsync(DebtPayment payment) =>
        debts.ExecuteLockedAsync(payment.DebtId, async current =>
        {
            var debt = current ?? throw DebtRuleException.NotFound();
            // The key comes first: a repeat must find its payment even after that payment settled the debt.
            var recorded = await payments.GetNoTrackingEntities()
                .SingleOrDefaultAsync(row => row.ClientIdempotencyKey == payment.ClientIdempotencyKey);
            if (recorded != null)
                return DebtPaymentRules.IsSameAttempt(recorded, payment)
                    ? (recorded.Id, (CoreFinancePaymentRequest?)null)
                    : throw DebtRuleException.IdempotencyKeyReused();

            DebtOperationRules.EnsureAllowed(debt, DebtOperation.RecordPayment);
            await EnsurePrincipalFitsAsync(debt, payment);
            await EnsureNotLinkedAsync(payment.Id, payment.TransactionId, payment.ExpectedTransactionId);
            await payments.CreateAsync(payment);
            return (payment.Id, DebtPaymentRules.ToCoreFinance(debt, payment));
        });

    private async Task RecordAndApplyAsync(Guid debtId, Guid paymentId, CoreFinancePaymentRequest request)
    {
        CoreFinancePayment recorded;
        try
        {
            recorded = await coreFinance.RecordPaymentAsync(debtId, paymentId, request);
        }
        catch (CoreFinanceUnknownException)
        {
            await ReleaseIfCancelledAsync(debtId, paymentId);
            throw;
        }

        try
        {
            await debts.ExecuteLockedAsync(debtId, debt => ApplyAsync(debt, debtId, paymentId, recorded));
        }
        catch (DebtRuleException)
        {
            await ReleaseIfCancelledAsync(debtId, paymentId);
            throw;
        }

        try
        {
            await cancellation.FinishAsync(debtId);
        }
        catch (Exception exception) when (exception is CoreFinanceRejectedException or CoreFinanceUnknownException)
        {
            // The payment is applied; settling stays pending on the debt and resync finishes it.
        }
    }

    private async Task ApplyAsync(Debt? debt, Guid debtId, Guid paymentId, CoreFinancePayment recorded)
    {
        if (debt == null) throw DebtRuleException.NotFound();
        var payment = await debts.GetPaymentForUpdateAsync(debtId, paymentId) ?? throw DebtRuleException.PaymentNotFound();
        if (payment.Status == DebtPaymentStatus.Cancelled) throw Cancelled();
        var target = payment.CountedInInitialBalance ? DebtPaymentStatus.CountedInInitialBalance : DebtPaymentStatus.Applied;
        if (payment.Status == target && payment.TransactionId == recorded.TransactionId) return;

        DebtOperationRules.EnsureAllowed(debt, DebtPaymentRules.ApplyOperation(payment));
        await EnsureNotLinkedAsync(paymentId, recorded.TransactionId, null);
        if (!await debts.TryApplyPaymentAsync(debtId, paymentId, target, recorded.TransactionId, recorded.PaymentDate))
            throw DebtRuleException.InvalidState("The payment cannot be applied / Không áp được thanh toán");
        var applied = await debts.GetForUpdateAsync(debtId);
        if (applied is not { CurrentBalance: 0, Status: DebtStatus.Active }) return;
        applied.MoveTo(DebtStatus.Settled);
        applied.PendingOperation = DebtPendingOperation.Settling;
    }

    // The payment can be cancelled while a resync is under way; its transaction must then not stay locked.
    private async Task ReleaseIfCancelledAsync(Guid debtId, Guid paymentId)
    {
        var payment = await payments.GetByIdNoTrackingAsync(paymentId);
        if (payment is null or { Status: DebtPaymentStatus.Cancelled } or { PendingOperation: DebtPendingOperation.Cancelling })
            await coreFinance.ReleasePaymentAsync(debtId, paymentId);
    }

    private async Task EnsurePrincipalFitsAsync(Debt debt, DebtPayment payment)
    {
        if (payment.CountedInInitialBalance)
        {
            var room = debt.OriginalAmount - debt.InitialBalance - await debts.GetCountedPrincipalAsync(debt.Id);
            if (payment.Principal > room)
                throw DebtRuleException.PrincipalTooLarge(
                    $"At most {Text(room)} of principal can still be counted in the initial balance / Chỉ còn tính được tối đa {Text(room)} gốc trong dư nợ ban đầu");
            return;
        }

        var pending = await debts.GetPendingPrincipalAsync(debt.Id);
        if (payment.Principal > debt.CurrentBalance - pending)
            throw DebtRuleException.PrincipalTooLarge(
                $"The balance is {Text(debt.CurrentBalance)}, of which {Text(pending)} is waiting to be synced / Dư nợ là {Text(debt.CurrentBalance)}, trong đó {Text(pending)} đang chờ đồng bộ");
    }

    // A payment that waits to be synced holds its transaction and its installment as much as an applied one.
    private async Task EnsureNotLinkedAsync(Guid paymentId, Guid? transactionId, Guid? installmentId)
    {
        var others = payments.GetNoTrackingEntities()
            .Where(row => row.Id != paymentId && row.Status != DebtPaymentStatus.Cancelled);
        if (transactionId != null && await others.AnyAsync(row => row.TransactionId == transactionId)
            || installmentId != null && await others.AnyAsync(row => row.ExpectedTransactionId == installmentId))
            throw DebtRuleException.AlreadyLinked();
    }

    private async Task<DebtPaymentResponse> GetAsync(Guid paymentId) => DebtPaymentResponse.From(
        await payments.GetByIdNoTrackingAsync(paymentId) ?? throw DebtRuleException.PaymentNotFound());

    private static DebtRuleException Cancelled() =>
        DebtRuleException.InvalidState("The payment is cancelled / Thanh toán đã hủy");

    private static string Text(decimal amount) => amount.ToString("0.##", CultureInfo.InvariantCulture);
}
