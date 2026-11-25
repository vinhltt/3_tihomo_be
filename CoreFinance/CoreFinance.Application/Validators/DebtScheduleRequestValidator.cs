using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Domain.Constants;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     (EN) Validates the <see cref="DebtScheduleRequest" /> rules that need no stored data; one bad installment rejects
///     the whole schedule and every bad one is reported under its index.<br />
///     (VI) Kiểm tra các rule của <see cref="DebtScheduleRequest" /> không cần dữ liệu đang lưu; một kỳ sai thì từ chối cả
///     lịch và mọi kỳ sai được báo theo index của nó.
/// </summary>
public class DebtScheduleRequestValidator : AbstractValidator<DebtScheduleRequest>
{
    /// <summary>
    ///     (EN) Registers the direction, date, label and installment rules.<br />
    ///     (VI) Đăng ký các rule về chiều, ngày, nhãn và các kỳ.
    /// </summary>
    public DebtScheduleRequestValidator()
    {
        RuleFor(x => x.Direction).DebtDirection();
        // The database stores the minimum day as -infinity, which the due-date arithmetic of the reminders cannot read.
        RuleFor(x => x.FirstDueDate).DebtDate(x => x.Installments is { Count: > 0 })
            .NotEqual(DebtIntegrationValues.FormatDate(DateTime.MinValue)).WithMessage(CoreFinanceMessages.DebtDateInvalid);
        RuleFor(x => x.DebtName).DebtLabel();
        RuleFor(x => x.DebtCounterparty).DebtLabel();
        RuleFor(x => x.Installments)
            .NotNull().WithMessage(CoreFinanceMessages.DebtScheduleInstallmentsRequired)
            .Must(installments => installments is not { Count: > CoreFinanceMessages.MaxDebtInstallments })
            .WithMessage(CoreFinanceMessages.DebtScheduleTooLong);
        RuleForEach(x => x.Installments)
            .NotNull().WithMessage(CoreFinanceMessages.DebtScheduleInstallmentsRequired)
            .ChildRules(installment => installment.RuleForDebtParts(x => x.Principal, x => x.Interest))
            .When(x => x.Installments is { Count: <= CoreFinanceMessages.MaxDebtInstallments });
    }
}
