using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PlanningInvestment.Application.DTOs.Debt;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;
using PlanningInvestment.Domain.UnitOfWorks;
using Shared.EntityFramework.BaseEfModels;
using Shared.EntityFramework.DTOs;
using Shared.EntityFramework.EntityFrameworkUtilities;
using Shared.EntityFramework.Enums;

namespace PlanningInvestment.Application.Services;

/// <inheritdoc />
/// <remarks>
///     (EN) Every write locks the debt row, commits what it intends to do, and only then calls CoreFinance; no lock is held
///     during a call, so a crash leaves a marker that resync finishes. Calls do not follow the abort of the request.<br />
///     (VI) Mọi thao tác ghi khóa dòng khoản nợ, commit điều sắp làm, rồi mới gọi CoreFinance; không giữ khóa trong lúc gọi,
///     nên khi sập vẫn còn dấu để đồng bộ lại hoàn tất. Lời gọi không hủy theo request.
/// </remarks>
public sealed partial class DebtService(IUnitOfWork unitOfWork, IDebtRepository debts, ICoreFinanceDebtClient coreFinance,
    IDebtPaymentCancellationService payments, IDebtScheduleService schedules) : IDebtService
{
    private IQueryable<DebtPayment> Payments => unitOfWork.Repository<DebtPayment, Guid>().GetNoTrackingEntities();

    /// <inheritdoc />
    public async Task<IBasePaging<DebtResponse>> GetPagingAsync(IFilterBodyRequest request)
    {
        var query = Responses();
        if (!string.IsNullOrWhiteSpace(request.SearchValue))
        {
            var search = request.SearchValue.Trim().ToLower();
            query = query.Where(debt => debt.Name.ToLower().Contains(search)
                                        || (debt.Counterparty != null && debt.Counterparty.ToLower().Contains(search)));
        }

        try
        {
            // The id comes last, so debts with equal keys never move between pages.
            request.Orders = (request.Orders ?? []).DefaultIfEmpty(new SortDescriptor
                {
                    Field = nameof(DebtResponse.CreatedAt), Direction = SortDirection.Desc
                })
                .Append(new SortDescriptor { Field = nameof(DebtResponse.Id), Direction = SortDirection.Asc })
                .ToList();

            // Clamp: ToPagingAsync throws past the last page. Count after Filter, which it applies internally.
            var total = await query.Filter(request.Filter).CountAsync();
            var pageSize = Math.Max(1, request.Pagination?.PageSize ?? new Pagination().PageSize);
            var lastPage = total > 0 ? (int)Math.Ceiling(total / (double)pageSize) : 1;
            request.Pagination = new Pagination
            {
                PageIndex = Math.Clamp(request.Pagination?.PageIndex ?? 1, 1, lastPage), PageSize = pageSize
            };
            return await query.ToPagingAsync(request);
        }
        // The shared filter and sort builders reject an unknown field, value or operator of the client with these types.
        catch (Exception exception) when (exception is ArgumentException or FormatException or NotSupportedException)
        {
            throw DebtRuleException.Invalid("The filter or the order is invalid / Bộ lọc hoặc thứ tự sắp xếp không hợp lệ");
        }
    }

    /// <inheritdoc />
    public async Task<DebtTotalsResponse> GetTotalsAsync()
    {
        var totals = await debts.GetNoTrackingEntities()
            .Where(debt => debt.Status == DebtStatus.Active)
            .GroupBy(debt => debt.Direction)
            .Select(group => new { Direction = group.Key, Total = group.Sum(debt => debt.CurrentBalance) })
            .ToDictionaryAsync(row => row.Direction, row => row.Total);
        return new DebtTotalsResponse
        {
            Borrowed = totals.GetValueOrDefault(DebtDirection.Borrow), Lent = totals.GetValueOrDefault(DebtDirection.Lend)
        };
    }

    /// <inheritdoc />
    public async Task<DebtResponse> GetAsync(Guid debtId) =>
        await Responses().SingleOrDefaultAsync(debt => debt.Id == debtId) ?? throw DebtRuleException.NotFound();

    /// <inheritdoc />
    public async Task<DebtResponse> CreateAsync(DebtCreateRequest request)
    {
        var debt = DebtRequestRules.ToDebt(request);
        var disbursement = request.Disbursement == null ? null : DebtRequestRules.ToDisbursement(debt, request.Disbursement);
        if (disbursement != null)
        {
            debt.MoveTo(DebtStatus.Provisioning);
            debt.PendingDisbursementRequest = JsonSerializer.Serialize(disbursement);
        }

        await debts.CreateAsync(debt);
        if (disbursement == null) return await GetAsync(debt.Id);

        try
        {
            await DisburseAsync(debt.Id, disbursement);
        }
        catch (CoreFinanceRejectedException)
        {
            await debts.ExecuteLockedAsync(debt.Id, current =>
            {
                if (current is { Status: DebtStatus.Provisioning, PendingOperation: DebtPendingOperation.None })
                    debts.DeleteHard(current);
                return Task.CompletedTask;
            });
            throw;
        }
        catch (CoreFinanceUnknownException)
        {
            // The debt stays provisioning, and the owner retries or cancels it.
        }

        return await GetAsync(debt.Id);
    }

    /// <inheritdoc />
    public async Task<DebtResponse> UpdateAsync(Guid debtId, DebtUpdateRequest request)
    {
        var text = DebtRequestRules.RequireDescription(request);
        DebtMoneyRules.RequireRate(request.InterestRate);

        await debts.ExecuteLockedAsync(debtId, async current =>
        {
            var debt = current ?? throw DebtRuleException.NotFound();
            DebtOperationRules.EnsureAllowed(debt, DebtOperation.Edit);
            if (debt.Status == DebtStatus.Closed)
            {
                EnsureClosedFieldsKept(debt, text.Description, request);
            }
            else
            {
                await ChangeAmountsAsync(debt, request);
                debt.Description = text.Description;
                debt.InterestRate = request.InterestRate;
            }

            debt.DebtType = DebtRequestRules.RequireType(request.DebtType, debt.Direction);
            debt.Notes = text.Notes;
            if (debt.ScheduleVersion > 0 && (debt.Name != text.Name || debt.Counterparty != text.Counterparty))
                debt.LabelsSyncPending = true;
            debt.Name = text.Name;
            debt.Counterparty = text.Counterparty;
        });

        try
        {
            await PushLabelsAsync(debtId);
        }
        catch (Exception exception) when (exception is CoreFinanceRejectedException or CoreFinanceUnknownException)
        {
            // The flag stays set, so the owner is warned and resync sends the labels again.
        }

        return await GetAsync(debtId);
    }

    private Task<bool> HasActivePaymentsAsync(Guid debtId) =>
        Payments.AnyAsync(payment => payment.DebtId == debtId && payment.Status != DebtPaymentStatus.Cancelled);

    private async Task ChangeAmountsAsync(Debt debt, DebtUpdateRequest request)
    {
        var originalAmount = request.OriginalAmount ?? debt.OriginalAmount;
        var initialBalance = request.InitialBalance ?? debt.InitialBalance;
        if (originalAmount == debt.OriginalAmount && initialBalance == debt.InitialBalance) return;

        DebtOperationRules.EnsureAllowed(debt, DebtOperation.EditAmounts);
        if (debt.DisbursementTransactionId != null || await HasActivePaymentsAsync(debt.Id))
            throw DebtRuleException.InvalidState(
                "The amounts cannot change once there is a disbursement or an active payment; delete the debt and create it again / Không sửa được số tiền khi đã có giải ngân hoặc thanh toán còn hiệu lực; hãy xóa khoản rồi tạo lại");
        debt.OriginalAmount = DebtMoneyRules.RequirePositive(originalAmount, nameof(request.OriginalAmount));
        debt.InitialBalance = DebtMoneyRules.RequireInitialBalance(initialBalance, originalAmount);
        debt.CurrentBalance = debt.InitialBalance;
    }

    // A value equal to the stored one is not a change, so a form that sends every field can still be saved.
    private static void EnsureClosedFieldsKept(Debt debt, string? description, DebtUpdateRequest request)
    {
        if ((description != null && description != debt.Description?.Trim())
            || (request.InterestRate != null && request.InterestRate != debt.InterestRate)
            || (request.OriginalAmount != null && request.OriginalAmount != debt.OriginalAmount)
            || (request.InitialBalance != null && request.InitialBalance != debt.InitialBalance))
            throw DebtRuleException.InvalidState(
                "A closed debt only allows changing the name, counterparty, type and notes / Khoản đã đóng chỉ sửa được tên khoản, đối tác, loại khoản và ghi chú");
    }

    private IQueryable<DebtResponse> Responses()
    {
        var payments = Payments;
        return debts.GetNoTrackingEntities().Select(debt => new DebtResponse
        {
            Id = debt.Id,
            Name = debt.Name,
            Description = debt.Description,
            Counterparty = debt.Counterparty,
            DebtType = debt.DebtType,
            Direction = debt.Direction,
            OriginalAmount = debt.OriginalAmount,
            InitialBalance = debt.InitialBalance,
            CurrentBalance = debt.CurrentBalance,
            Progress = debt.OriginalAmount > 0
                ? Math.Round((debt.OriginalAmount - debt.CurrentBalance) / debt.OriginalAmount * 100, 2)
                : 0,
            InterestRate = debt.InterestRate,
            StartDate = debt.StartDate,
            Notes = debt.Notes,
            Status = debt.Status,
            IsProvisioning = debt.Status == DebtStatus.Provisioning,
            ScheduleMethod = debt.ScheduleMethod,
            ScheduleVersion = debt.ScheduleVersion,
            DisbursementTransactionId =
                debt.PendingOperation == DebtPendingOperation.Deleting ? null : debt.DisbursementTransactionId,
            DisbursementOrigin = debt.DisbursementOrigin,
            PendingOperation = debt.PendingOperation,
            LabelsSyncPending = debt.LabelsSyncPending,
            ActivePaymentCount = payments.Count(payment =>
                payment.DebtId == debt.Id && payment.Status != DebtPaymentStatus.Cancelled),
            HasPendingPayments = payments.Any(payment =>
                payment.DebtId == debt.Id && payment.Status == DebtPaymentStatus.Pending),
            CreatedAt = debt.CreatedAt,
            UpdatedAt = debt.UpdatedAt
        });
    }
}
