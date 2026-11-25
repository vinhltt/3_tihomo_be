using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Domain.Constants;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     (EN) Validates the <see cref="DebtLabelsRequest" />.<br />
///     (VI) Kiểm tra <see cref="DebtLabelsRequest" />.
/// </summary>
public class DebtLabelsRequestValidator : AbstractValidator<DebtLabelsRequest>
{
    /// <summary>
    ///     (EN) Registers the required name and the label lengths.<br />
    ///     (VI) Đăng ký tên bắt buộc và độ dài nhãn.
    /// </summary>
    public DebtLabelsRequestValidator()
    {
        RuleFor(x => x.DebtName)
            .NotEmpty().WithMessage(CoreFinanceMessages.DebtNameRequired)
            .DebtLabel();
        RuleFor(x => x.DebtCounterparty).DebtLabel();
    }
}
