using Microsoft.EntityFrameworkCore;
using PlanningInvestment.Application.DTOs.DebtPayment;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Services;

/// <inheritdoc />
public sealed class DebtPaymentCancellationService(
    IDebtRepository debts,
    IBaseRepository<DebtPayment, Guid> payments,
    ICoreFinanceDebtClient coreFinance) : IDebtPaymentCancellationService
{
    /// <inheritdoc />
    public async Task<DebtPaymentResponse> CancelAsync(Guid debtId, Guid paymentId)
    {
        await debts.ExecuteLockedAsync(debtId, async current =>
        {
            var debt = current ?? throw DebtRuleException.NotFound();
            var payment = await debts.GetPaymentForUpdateAsync(debtId, paymentId) ?? throw DebtRuleException.PaymentNotFound();
            DebtOperationRules.EnsureAllowed(debt, DebtOperation.CancelPayment);
            if (payment.Status == DebtPaymentStatus.Cancelled)
                throw DebtRuleException.InvalidState("The payment is cancelled / Thanh toán đã hủy");
            if (payment.Status == DebtPaymentStatus.Pending)
                DebtOperationRules.EnsureOldEnoughToCancel(payment.CreatedAt, DateTime.UtcNow);
            debt.PendingOperation = DebtPendingOperation.Cancelling;
            payment.PendingOperation = DebtPendingOperation.Cancelling;
            payment.CancelledFromStatus = payment.Status;
            await payments.UpdateAsync(payment);
        });

        try
        {
            await FinishAsync(debtId);
        }
        catch (Exception exception) when (exception is CoreFinanceRejectedException or CoreFinanceUnknownException)
        {
            // Once the payment is cancelled, what is left is pending on the debt and resync finishes it.
            if ((await GetAsync(paymentId)).Status != DebtPaymentStatus.Cancelled) throw;
        }

        return await GetAsync(paymentId);
    }

    /// <inheritdoc />
    public async Task FinishAsync(Guid debtId)
    {
        if (await SlotAsync(debtId) == DebtPendingOperation.Cancelling) await FinishCancellationAsync(debtId);
        switch (await SlotAsync(debtId))
        {
            case DebtPendingOperation.Settling:
                await coreFinance.SettleAsync(debtId);
                await ClearAsync(debtId, DebtPendingOperation.Settling);
                break;
            case DebtPendingOperation.Restoring:
                await coreFinance.RestoreAsync(debtId);
                await ClearAsync(debtId, DebtPendingOperation.Restoring);
                break;
        }
    }

    private async Task FinishCancellationAsync(Guid debtId)
    {
        var paymentId = await payments.GetNoTrackingEntities()
            .Where(payment => payment.DebtId == debtId && payment.PendingOperation == DebtPendingOperation.Cancelling)
            .Select(payment => payment.Id)
            .SingleOrDefaultAsync();
        if (paymentId == Guid.Empty) return;
        await coreFinance.ReleasePaymentAsync(debtId, paymentId);

        await debts.ExecuteLockedAsync(debtId, async debt =>
        {
            var payment = debt == null ? null : await debts.GetPaymentForUpdateAsync(debtId, paymentId);
            // Another request may have finished this cancellation meanwhile.
            if (debt?.PendingOperation != DebtPendingOperation.Cancelling
                || payment?.PendingOperation != DebtPendingOperation.Cancelling) return;
            DebtOperationRules.EnsureAllowed(debt, DebtOperation.FinishCancellation);

            if (payment.CancelledFromStatus == DebtPaymentStatus.Applied) debt.CurrentBalance += payment.Principal;
            payment.Status = DebtPaymentStatus.Cancelled;
            payment.PendingOperation = null;
            if (debt.Status == DebtStatus.Active)
            {
                debt.PendingOperation = DebtPendingOperation.None;
            }
            else if (debt.CurrentBalance > 0)
            {
                debt.MoveTo(DebtStatus.Active);
                debt.PendingOperation = DebtPendingOperation.Restoring;
            }
            else
            {
                // The release returned the installment of the payment to pending, and a settled debt has none.
                debt.PendingOperation = DebtPendingOperation.Settling;
            }

            await payments.UpdateAsync(payment);
        });
    }

    private Task ClearAsync(Guid debtId, DebtPendingOperation slot) => debts.ExecuteLockedAsync(debtId, debt =>
    {
        if (debt?.PendingOperation == slot) debt.PendingOperation = DebtPendingOperation.None;
        return Task.CompletedTask;
    });

    private async Task<DebtPendingOperation?> SlotAsync(Guid debtId) =>
        (await debts.GetByIdNoTrackingAsync(debtId))?.PendingOperation;

    private async Task<DebtPaymentResponse> GetAsync(Guid paymentId) => DebtPaymentResponse.From(
        await payments.GetByIdNoTrackingAsync(paymentId) ?? throw DebtRuleException.PaymentNotFound());
}
