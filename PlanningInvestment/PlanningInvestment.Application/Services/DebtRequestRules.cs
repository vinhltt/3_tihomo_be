using System.Globalization;
using PlanningInvestment.Application.DTOs.Debt;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Services;

/// <summary>
///     Rules of a debt request that need no stored data. (EN)<br />
///     Quy tắc của yêu cầu khoản nợ không cần dữ liệu đang lưu. (VI)
/// </summary>
public static class DebtRequestRules
{
    /// <summary>
    ///     Builds the debt that a valid request describes. (EN)<br />
    ///     Dựng khoản nợ mà yêu cầu hợp lệ mô tả. (VI)
    /// </summary>
    public static Debt ToDebt(DebtCreateRequest request)
    {
        var text = RequireDescription(request);
        if (request.Direction is not { } direction || !Enum.IsDefined(direction))
            throw DebtRuleException.Invalid("Direction is required / Chiều là bắt buộc");
        // The two ends of the calendar are stored as infinity.
        if (request.StartDate is not { } startDate || startDate == DateOnly.MinValue || startDate == DateOnly.MaxValue)
            throw DebtRuleException.Invalid("StartDate is required / Ngày bắt đầu là bắt buộc");
        var originalAmount = DebtMoneyRules.RequirePositive(request.OriginalAmount, nameof(request.OriginalAmount));
        var initialBalance = request.InitialBalance is { } balance
            ? DebtMoneyRules.RequireInitialBalance(balance, originalAmount)
            : originalAmount;

        var debt = new Debt
        {
            Id = Guid.CreateVersion7(),
            Name = text.Name,
            Description = text.Description,
            Counterparty = text.Counterparty,
            Notes = text.Notes,
            DebtType = RequireType(request.DebtType, direction),
            Direction = direction,
            OriginalAmount = originalAmount,
            InitialBalance = initialBalance,
            CurrentBalance = initialBalance,
            InterestRate = DebtMoneyRules.RequireRate(request.InterestRate),
            StartDate = startDate
        };
        debt.MoveTo(DebtStatus.Active);
        return debt;
    }

    /// <summary>
    ///     Builds the CoreFinance call that disburses the original amount. (EN)<br />
    ///     Dựng lời gọi CoreFinance giải ngân bằng số gốc. (VI)
    /// </summary>
    public static CoreFinanceDisbursementRequest ToDisbursement(Debt debt, DebtDisbursementInput input)
    {
        var creates = input.Mode == CoreFinanceDebtValues.ModeCreate;
        if (input.Mode == null || (!creates && input.Mode != CoreFinanceDebtValues.ModeLink))
            throw DebtRuleException.Invalid("Disbursement.Mode must be create or link / Disbursement.Mode phải là create hoặc link");
        return new CoreFinanceDisbursementRequest(
            input.Mode,
            debt.Direction == DebtDirection.Borrow ? CoreFinanceDebtValues.DirectionBorrow : CoreFinanceDebtValues.DirectionLend,
            debt.OriginalAmount,
            creates ? input.AccountId : null,
            creates ? (input.Date ?? debt.StartDate).ToString(CoreFinanceDebtValues.DateFormat, CultureInfo.InvariantCulture) : null,
            creates ? null : input.TransactionId,
            debt.Name);
    }

    /// <summary>
    ///     Requires the texts to fit, with a name and a counterparty. (EN)<br />
    ///     Bắt buộc các chuỗi vừa độ dài, có tên khoản và đối tác. (VI)
    /// </summary>
    public static (string Name, string? Description, string Counterparty, string? Notes) RequireDescription(
        DebtDescriptionRequest request) =>
        (RequireText(request.Name, nameof(request.Name), 200) ?? throw Missing(nameof(request.Name)),
            RequireText(request.Description, nameof(request.Description), 500),
            RequireText(request.Counterparty, nameof(request.Counterparty), 200) ?? throw Missing(nameof(request.Counterparty)),
            RequireText(request.Notes, nameof(request.Notes), 1000));

    private static DebtRuleException Missing(string field) => DebtRuleException.Invalid($"{field} is required / {field} là bắt buộc");

    private static string? RequireText(string? value, string field, int maxLength)
    {
        var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return text?.Length > maxLength
            ? throw DebtRuleException.Invalid($"{field} allows at most {maxLength} characters / {field} tối đa {maxLength} ký tự")
            : text;
    }

    /// <summary>
    ///     Requires a type that fits the direction: money lent has its own type, every other type describes borrowed money,
    ///     and <see cref="DebtType.Other" /> fits both. (EN)<br />
    ///     Bắt buộc loại khoản hợp với chiều: tiền cho vay có loại riêng, mọi loại khác mô tả tiền đi vay, và
    ///     <see cref="DebtType.Other" /> hợp với cả hai. (VI)
    /// </summary>
    public static DebtType RequireType(DebtType? type, DebtDirection direction) =>
        type is { } value && Enum.IsDefined(value) && (value == DebtType.Other
                                                       || (value == DebtType.PersonalLending) == (direction == DebtDirection.Lend))
            ? value
            : throw DebtRuleException.Invalid("DebtType does not fit the direction / Loại khoản không hợp với chiều");
}
