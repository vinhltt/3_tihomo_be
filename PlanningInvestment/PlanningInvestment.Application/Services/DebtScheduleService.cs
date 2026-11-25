using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PlanningInvestment.Application.DTOs.DebtPayment;
using PlanningInvestment.Application.DTOs.DebtSchedule;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Services;

/// <inheritdoc />
/// <remarks>
///     (EN) The calculated schedule is stored on the debt before it is sent, so that a resync sends exactly the same one;
///     CoreFinance answers a version it already has with what it stored.<br />
///     (VI) Lịch tính xong được lưu ở khoản nợ trước khi gửi, nên lần đồng bộ lại gửi đúng lịch đó; với phiên bản đã có,
///     CoreFinance trả lại điều đã lưu.
/// </remarks>
public sealed class DebtScheduleService(
    IDebtRepository debts,
    IBaseRepository<DebtPayment, Guid> payments,
    ICoreFinanceDebtClient coreFinance) : IDebtScheduleService
{
    private const int MaxReasonLength = 500;

    /// <inheritdoc />
    public Task<DebtScheduleResponse> CreateAsync(Guid debtId, DebtScheduleCreateRequest request)
    {
        if (request.Method is not { } method || !Enum.IsDefined(method))
            throw DebtRuleException.Invalid("Method is required / Cách tính là bắt buộc");
        return ReplaceAsync(debtId, debt => debt.ScheduleVersion == 0
            ? (method, request.FirstDueDate, request.InstallmentCount)
            : throw DebtRuleException.ScheduleExists());
    }

    /// <inheritdoc />
    public Task<DebtScheduleResponse> RecalculateAsync(Guid debtId, DebtScheduleRecalculateRequest request)
    {
        if (request.ExpectedVersion is not { } version)
            throw DebtRuleException.Invalid("ExpectedVersion is required / ExpectedVersion là bắt buộc");
        return ReplaceAsync(debtId, debt => version == RequireSchedule(debt).ScheduleVersion
            ? (debt.ScheduleMethod!.Value, request.NextDueDate, request.InstallmentCount)
            : throw DebtRuleException.ScheduleChanged());
    }

    /// <inheritdoc />
    public async Task<DebtRecalculationPreviewResponse> PreviewRecalculationAsync(Guid debtId)
    {
        var debt = await debts.GetByIdNoTrackingAsync(debtId) ?? throw DebtRuleException.NotFound();
        DebtOperationRules.EnsureAllowed(debt, DebtOperation.WriteSchedule);
        RequireSchedule(debt);
        var pendingPrincipal = await debts.GetPendingPrincipalAsync(debtId);
        var installments = await coreFinance.GetInstallmentsAsync(debtId);
        var replaced = installments.Where(installment => installment.Status == CoreFinanceDebtValues.InstallmentPending).ToList();
        return new DebtRecalculationPreviewResponse(
            debt.ScheduleVersion,
            debt.CurrentBalance - pendingPrincipal,
            pendingPrincipal,
            replaced.Count,
            replaced.Count(installment => installment.IsAdjusted),
            replaced.Count > 0 ? replaced.Count : null,
            replaced.Count > 0 ? replaced.Min(installment => installment.DueDate) : MonthAfterLast(installments));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DebtInstallmentResponse>> GetInstallmentsAsync(Guid debtId)
    {
        if (await debts.GetByIdNoTrackingAsync(debtId) == null) throw DebtRuleException.NotFound();
        var installments = await coreFinance.GetInstallmentsAsync(debtId);
        var paid = await LivePayments(debtId).ToDictionaryAsync(payment => payment.ExpectedTransactionId!.Value);
        return installments.Select(installment => DebtInstallmentResponse.From(installment,
            paid.TryGetValue(installment.Id, out var payment) ? DebtPaymentResponse.From(payment) : null)).ToList();
    }

    /// <inheritdoc />
    public async Task<DebtInstallmentResponse> AdjustAsync(Guid debtId, Guid installmentId, DebtInstallmentAdjustRequest request)
    {
        var principal = DebtMoneyRules.RequireAmount(request.Principal ?? 0, nameof(request.Principal));
        var interest = DebtMoneyRules.RequireAmount(request.Interest ?? 0, nameof(request.Interest));
        DebtMoneyRules.RequirePositive(principal + interest, "Principal + Interest");
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > MaxReasonLength)
            throw DebtRuleException.Invalid(
                $"Reason is required and allows at most {MaxReasonLength} characters / Lý do là bắt buộc và tối đa {MaxReasonLength} ký tự");

        await debts.ExecuteLockedAsync(debtId, debt =>
        {
            DebtOperationRules.EnsureAllowed(debt ?? throw DebtRuleException.NotFound(), DebtOperation.AdjustInstallment);
            return Task.CompletedTask;
        });
        return DebtInstallmentResponse.From(
            await coreFinance.AdjustInstallmentAsync(debtId, installmentId, new CoreFinanceAdjustment(principal, interest, reason)));
    }

    /// <inheritdoc />
    public async Task FinishAsync(Guid debtId)
    {
        var debt = await debts.GetByIdNoTrackingAsync(debtId);
        if (debt is { PendingOperation: DebtPendingOperation.Scheduling, PendingScheduleRequest: { } stored })
            await SendAsync(debtId, debt.ScheduleVersion + 1, JsonSerializer.Deserialize<PendingSchedule>(stored)!);
    }

    private async Task<DebtScheduleResponse> ReplaceAsync(Guid debtId,
        Func<Debt, (DebtScheduleMethod Method, DateOnly? FirstDueDate, int? Count)> choose)
    {
        var (version, schedule) = await debts.ExecuteLockedAsync(debtId, async current =>
        {
            var debt = current ?? throw DebtRuleException.NotFound();
            DebtOperationRules.EnsureAllowed(debt, DebtOperation.WriteSchedule);
            var (method, firstDueDate, count) = choose(debt);
            var balance = debt.CurrentBalance - await debts.GetPendingPrincipalAsync(debtId);
            // Nothing left to pay: a recalculation only cancels the pending installments.
            var next = new PendingSchedule(method, balance == 0 && debt.ScheduleVersion > 0
                ? ToCoreFinance(debt, null, [])
                : ToCoreFinance(debt, RequireDate(firstDueDate, count),
                    DebtScheduleCalculator.Calculate(balance, debt.InterestRate, method, count ?? 0)));
            debt.PendingScheduleRequest = JsonSerializer.Serialize(next);
            debt.PendingOperation = DebtPendingOperation.Scheduling;
            return (debt.ScheduleVersion + 1, next);
        });
        var created = await SendAsync(debtId, version, schedule);
        return new DebtScheduleResponse(version, created.Installments.Select(i => DebtInstallmentResponse.From(i)).ToList());
    }

    private async Task<CoreFinanceSchedule> SendAsync(Guid debtId, int version, PendingSchedule schedule)
    {
        CoreFinanceSchedule created;
        try
        {
            created = await coreFinance.ReplaceScheduleAsync(debtId, version, schedule.Request);
        }
        catch (CoreFinanceRejectedException exception) when (exception.Code != CoreFinanceDebtValues.ConcurrencyConflict)
        {
            // A clear refusal created nothing, so the schedule is taken back.
            await debts.ExecuteLockedAsync(debtId, debt =>
            {
                if (IsWaiting(debt, version)) Clear(debt!);
                return Task.CompletedTask;
            });
            throw;
        }

        await debts.ExecuteLockedAsync(debtId, debt =>
        {
            if (IsWaiting(debt, version))
            {
                debt!.ScheduleVersion = version;
                debt.ScheduleMethod = schedule.Method;
                Clear(debt);
            }
            else if (debt == null || debt.ScheduleVersion < version)
            {
                throw DebtRuleException.ScheduleChanged();
            }

            return Task.CompletedTask;
        });
        return created;
    }

    private static bool IsWaiting(Debt? debt, int version) =>
        debt?.PendingOperation == DebtPendingOperation.Scheduling && debt.ScheduleVersion == version - 1;

    private static void Clear(Debt debt)
    {
        debt.PendingOperation = DebtPendingOperation.None;
        debt.PendingScheduleRequest = null;
    }

    private static Debt RequireSchedule(Debt debt) => debt.ScheduleVersion > 0
        ? debt
        : throw DebtRuleException.InvalidState("The debt has no schedule yet / Khoản nợ chưa có lịch");

    // Due dates have to stay inside the calendar; a schedule that CoreFinance cannot date would keep the debt busy for good.
    private static DateOnly RequireDate(DateOnly? firstDueDate, int? count)
    {
        if (firstDueDate is not { } date || date == DateOnly.MinValue)
            throw DebtRuleException.Invalid("The first due date is required / Ngày kỳ đầu là bắt buộc");
        var months = Math.Clamp(count ?? 0, 0, DebtScheduleCalculator.MaxInstallments);
        return date.Year + months / 12 + 1 < DateOnly.MaxValue.Year
            ? date
            : throw DebtRuleException.Invalid("The schedule ends too late / Lịch kết thúc quá muộn");
    }

    private static CoreFinanceScheduleRequest ToCoreFinance(Debt debt, DateOnly? firstDueDate,
        IReadOnlyList<CoreFinanceInstallmentAmounts> installments) => new(
        debt.Direction == DebtDirection.Borrow ? CoreFinanceDebtValues.DirectionBorrow : CoreFinanceDebtValues.DirectionLend,
        firstDueDate?.ToString(CoreFinanceDebtValues.DateFormat, CultureInfo.InvariantCulture),
        debt.Name,
        debt.Counterparty,
        installments);

    // Counted from the first installment of the schedule, so that the 31st stays the 31st after a short month.
    private static DateOnly? MonthAfterLast(IReadOnlyList<CoreFinanceInstallment> installments)
    {
        if (installments.MaxBy(installment => installment.DueDate) is not { } last) return null;
        var first = installments.Where(installment => installment.ScheduleVersion == last.ScheduleVersion)
            .Min(installment => installment.DueDate);
        return first.AddMonths((last.DueDate.Year - first.Year) * 12 + last.DueDate.Month - first.Month + 1);
    }

    private IQueryable<DebtPayment> LivePayments(Guid debtId) => payments.GetNoTrackingEntities()
        .Where(payment => payment.DebtId == debtId && payment.ExpectedTransactionId != null
                                                   && payment.Status != DebtPaymentStatus.Cancelled);

    private sealed record PendingSchedule(DebtScheduleMethod Method, CoreFinanceScheduleRequest Request);
}
