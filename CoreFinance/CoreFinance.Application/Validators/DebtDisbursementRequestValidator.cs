using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Domain.Constants;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     (EN) Validates the <see cref="DebtDisbursementRequest" /> rules that need no stored data.<br />
///     (VI) Kiểm tra các rule của <see cref="DebtDisbursementRequest" /> không cần dữ liệu đang lưu.
/// </summary>
public class DebtDisbursementRequestValidator : AbstractValidator<DebtDisbursementRequest>
{
    /// <summary>
    ///     (EN) Registers the mode, direction, amount, reference, date and label rules.<br />
    ///     (VI) Đăng ký các rule về mode, chiều, số tiền, tham chiếu, ngày và nhãn.
    /// </summary>
    public DebtDisbursementRequestValidator()
    {
        RuleFor(x => x.Mode)
            .Must(mode => mode is DebtIntegrationValues.ModeCreate or DebtIntegrationValues.ModeLink)
            .WithMessage(CoreFinanceMessages.DebtModeInvalid);
        RuleFor(x => x.Direction).DebtDirection();
        RuleFor(x => x.Amount)
            .GreaterThan(0).WithMessage(CoreFinanceMessages.DebtAmountMustBePositive)
            .DebtAmountScale();
        RuleFor(x => x.AccountId).DebtReference(x => x.Mode == DebtIntegrationValues.ModeCreate)
            .WithMessage(CoreFinanceMessages.AccountIdMustNotBeEmpty);
        RuleFor(x => x.Date).DebtDate(x => x.Mode == DebtIntegrationValues.ModeCreate);
        RuleFor(x => x.TransactionId).DebtReference(x => x.Mode == DebtIntegrationValues.ModeLink)
            .WithMessage(CoreFinanceMessages.ActualTransactionIdRequired);
        RuleFor(x => x.DebtName).DebtLabel();
    }
}
