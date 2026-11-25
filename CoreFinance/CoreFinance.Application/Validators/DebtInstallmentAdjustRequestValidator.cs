using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Domain.Constants;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     (EN) Validates the <see cref="DebtInstallmentAdjustRequest" /> rules that need no stored data.<br />
///     (VI) Kiểm tra các rule của <see cref="DebtInstallmentAdjustRequest" /> không cần dữ liệu đang lưu.
/// </summary>
public class DebtInstallmentAdjustRequestValidator : AbstractValidator<DebtInstallmentAdjustRequest>
{
    /// <summary>
    ///     (EN) Registers the amount rules and the required reason.<br />
    ///     (VI) Đăng ký các rule số tiền và lý do bắt buộc.
    /// </summary>
    public DebtInstallmentAdjustRequestValidator()
    {
        this.RuleForDebtParts(x => x.Principal, x => x.Interest);
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage(CoreFinanceMessages.ReasonRequired)
            .MaximumLength(CoreFinanceMessages.MaxReasonLength).WithMessage(CoreFinanceMessages.ReasonRequired);
    }
}
