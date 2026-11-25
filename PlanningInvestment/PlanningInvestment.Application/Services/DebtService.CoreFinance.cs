using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PlanningInvestment.Application.DTOs.Debt;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Services;

// The operations that finish in CoreFinance: close, delete, disburse, push labels, and resync of each of them.
public sealed partial class DebtService
{
    /// <inheritdoc />
    public async Task<DebtResponse> CloseAsync(Guid debtId)
    {
        await debts.ExecuteLockedAsync(debtId, async current =>
        {
            var debt = current ?? throw DebtRuleException.NotFound();
            DebtOperationRules.EnsureAllowed(debt, DebtOperation.Close);
            if (await Payments.AnyAsync(payment => payment.DebtId == debtId && payment.Status == DebtPaymentStatus.Pending))
                throw DebtRuleException.InvalidState(
                    "A payment is still waiting to be synced; sync it again or cancel it before closing / Còn thanh toán chờ đồng bộ; hãy đồng bộ lại hoặc hủy thanh toán trước khi đóng");
            debt.PendingOperation = DebtPendingOperation.Closing;
        });
        await FinishClosingAsync(debtId);
        return await GetAsync(debtId);
    }

    /// <inheritdoc />
    public async Task<DebtDeletePreviewResponse> PreviewDeletionAsync(Guid debtId)
    {
        var debt = await debts.GetByIdNoTrackingAsync(debtId) ?? throw DebtRuleException.NotFound();
        var disbursement = debt.DisbursementTransactionId == null && debt.Status != DebtStatus.Provisioning
            ? null
            : await coreFinance.GetDisbursementAsync(debtId);
        return new DebtDeletePreviewResponse
        {
            Disbursement = disbursement == null
                ? null
                : new DebtDisbursementPreview
                {
                    Date = disbursement.Date,
                    AccountName = disbursement.AccountName,
                    Amount = disbursement.Amount,
                    WillBeDeleted = disbursement.Origin == CoreFinanceDebtValues.OriginCreated
                }
        };
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid debtId)
    {
        await debts.ExecuteLockedAsync(debtId, async current =>
        {
            var debt = current ?? throw DebtRuleException.NotFound();
            DebtOperationRules.EnsureAllowed(debt, DebtOperation.Delete);
            if (debt.Status == DebtStatus.Provisioning)
                DebtOperationRules.EnsureOldEnoughToCancel(debt.CreatedAt, DateTime.UtcNow);
            if (await HasActivePaymentsAsync(debtId))
                throw DebtRuleException.InvalidState(
                    "The debt has active payments; cancel them first, or close the debt / Khoản nợ còn thanh toán hiệu lực; hãy hủy các thanh toán trước, hoặc đóng khoản");
            debt.PendingOperation = DebtPendingOperation.Deleting;
        });
        await FinishDeletionAsync(debtId);
    }

    /// <inheritdoc />
    public async Task<DebtResponse?> ResyncAsync(Guid debtId)
    {
        var debt = await debts.GetByIdNoTrackingAsync(debtId) ?? throw DebtRuleException.NotFound();
        switch (debt.PendingOperation)
        {
            case DebtPendingOperation.Deleting:
                await FinishDeletionAsync(debtId);
                return null;
            case DebtPendingOperation.Closing:
                await FinishClosingAsync(debtId);
                break;
            case DebtPendingOperation.Cancelling or DebtPendingOperation.Settling or DebtPendingOperation.Restoring:
                await payments.FinishAsync(debtId);
                break;
            case DebtPendingOperation.Scheduling:
                await schedules.FinishAsync(debtId);
                break;
            case DebtPendingOperation.None when debt.Status == DebtStatus.Provisioning:
                await DisburseAsync(debtId,
                    JsonSerializer.Deserialize<CoreFinanceDisbursementRequest>(debt.PendingDisbursementRequest!)!);
                break;
        }

        await PushLabelsAsync(debtId);
        return await GetAsync(debtId);
    }

    private async Task DisburseAsync(Guid debtId, CoreFinanceDisbursementRequest request)
    {
        CoreFinanceDisbursement disbursement;
        try
        {
            disbursement = await coreFinance.RecordDisbursementAsync(debtId, request);
        }
        catch (CoreFinanceUnknownException)
        {
            await RemoveLateDisbursementAsync(debtId);
            throw;
        }

        var refusal = await debts.ExecuteLockedAsync(debtId, debt =>
        {
            if (debt == null) return Task.FromResult<DebtRuleException?>(DebtRuleException.NotFound());
            if (debt.PendingOperation == DebtPendingOperation.Deleting)
                return Task.FromResult<DebtRuleException?>(DebtRuleException.Busy());
            if (debt.Status != DebtStatus.Provisioning) return Task.FromResult<DebtRuleException?>(null);
            debt.DisbursementTransactionId = disbursement.TransactionId;
            debt.DisbursementOrigin = disbursement.Origin == CoreFinanceDebtValues.OriginCreated
                ? DebtDisbursementOrigin.Created
                : DebtDisbursementOrigin.Linked;
            debt.PendingDisbursementRequest = null;
            debt.MoveTo(DebtStatus.Active);
            return Task.FromResult<DebtRuleException?>(null);
        });
        if (refusal == null) return;
        await RemoveLateDisbursementAsync(debtId);
        throw refusal;
    }

    // The debt can be cancelled while a retry is under way; its transaction must then not stay linked to a deleted debt.
    private async Task RemoveLateDisbursementAsync(Guid debtId)
    {
        var debt = await debts.GetByIdNoTrackingAsync(debtId);
        if (debt is null or { PendingOperation: DebtPendingOperation.Deleting }) await coreFinance.DeleteAsync(debtId);
    }

    private async Task FinishDeletionAsync(Guid debtId)
    {
        await CallMarkedAsync(debtId, DebtPendingOperation.Deleting, () => coreFinance.DeleteAsync(debtId));
        await debts.ExecuteLockedAsync(debtId, async debt =>
        {
            if (debt?.PendingOperation == DebtPendingOperation.Deleting) await debts.DeleteSoftAsync(debt);
        });
    }

    private async Task FinishClosingAsync(Guid debtId)
    {
        await CallMarkedAsync(debtId, DebtPendingOperation.Closing, async () =>
        {
            // A cancelled payment whose transaction arrived late must not be locked for good by the close.
            var cancelled = await Payments
                .Where(payment => payment.DebtId == debtId && payment.Status == DebtPaymentStatus.Cancelled)
                .Select(payment => payment.Id)
                .ToListAsync();
            foreach (var paymentId in cancelled) await coreFinance.ReleasePaymentAsync(debtId, paymentId);
            await coreFinance.CloseAsync(debtId);
        });
        await debts.ExecuteLockedAsync(debtId, debt =>
        {
            if (debt?.PendingOperation == DebtPendingOperation.Closing)
            {
                debt.PendingOperation = DebtPendingOperation.None;
                debt.MoveTo(DebtStatus.Closed);
            }

            return Task.CompletedTask;
        });
    }

    // A clear refusal changed nothing in CoreFinance, so the operation is taken back. A lost race says nothing about an
    // earlier attempt that may have taken effect, so it keeps the marker for another resync.
    private async Task CallMarkedAsync(Guid debtId, DebtPendingOperation marker, Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (CoreFinanceRejectedException exception) when (exception.Code != CoreFinanceDebtValues.ConcurrencyConflict)
        {
            await debts.ExecuteLockedAsync(debtId, debt =>
            {
                if (debt?.PendingOperation == marker) debt.PendingOperation = DebtPendingOperation.None;
                return Task.CompletedTask;
            });
            throw;
        }
    }

    private async Task PushLabelsAsync(Guid debtId)
    {
        var debt = await debts.GetByIdNoTrackingAsync(debtId);
        if (debt is not { LabelsSyncPending: true, PendingOperation: DebtPendingOperation.None }) return;
        await coreFinance.UpdateLabelsAsync(debtId, new CoreFinanceLabels(debt.Name, debt.Counterparty));
        await debts.ExecuteLockedAsync(debtId, current =>
        {
            // Another edit may have sent newer labels meanwhile; then what CoreFinance holds is not certain.
            if (current != null)
                current.LabelsSyncPending = current.Name != debt.Name || current.Counterparty != debt.Counterparty;
            return Task.CompletedTask;
        });
    }
}
