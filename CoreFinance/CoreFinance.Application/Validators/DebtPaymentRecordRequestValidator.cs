using System.Linq.Expressions;
using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Domain.Constants;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     (EN) Validates the <see cref="DebtPaymentRecordRequest" /> rules that need no stored data.<br />
///     (VI) Kiểm tra các rule của <see cref="DebtPaymentRecordRequest" /> không cần dữ liệu đang lưu.
/// </summary>
public class DebtPaymentRecordRequestValidator : AbstractValidator<DebtPaymentRecordRequest>
{
    /// <summary>
    ///     (EN) Registers the mode, direction, amount, reference, date and label rules.<br />
    ///     (VI) Đăng ký các rule về mode, chiều, số tiền, tham chiếu, ngày và nhãn.
    /// </summary>
    public DebtPaymentRecordRequestValidator()
    {
        RuleFor(x => x.Mode)
            .Must(mode => mode is DebtIntegrationValues.ModeCreate or DebtIntegrationValues.ModeLink
                or DebtIntegrationValues.ModeCountedInInitialBalance)
            .WithMessage(CoreFinanceMessages.DebtModeInvalid);
        RuleFor(x => x.Direction).DebtDirection();
        this.RuleForDebtParts(x => x.Principal, x => x.Interest);
        RuleFor(x => x.AccountId).DebtReference(x => x.Mode == DebtIntegrationValues.ModeCreate)
            .WithMessage(CoreFinanceMessages.AccountIdMustNotBeEmpty);
        RuleFor(x => x.PaymentDate).DebtDate(x => x.Mode == DebtIntegrationValues.ModeCreate);
        RuleFor(x => x.TransactionId).DebtReference(x => x.Mode is DebtIntegrationValues.ModeLink
                or DebtIntegrationValues.ModeCountedInInitialBalance)
            .WithMessage(CoreFinanceMessages.ActualTransactionIdRequired);
        RuleFor(x => x.InstallmentId).DebtReference(_ => false)
            .WithMessage(CoreFinanceMessages.DebtInstallmentIdMustNotBeEmpty);
        RuleFor(x => x.InstallmentId)
            .Null().WithMessage(CoreFinanceMessages.DebtCountedAmountHasNoInstallment)
            .When(x => x.Mode == DebtIntegrationValues.ModeCountedInInitialBalance);
        RuleFor(x => x.DebtName).DebtLabel();
    }
}

/// <summary>
///     (EN) Rules shared by the debt integration validators.<br />
///     (VI) Các rule dùng chung giữa các validator tích hợp nợ.
/// </summary>
internal static class DebtRuleExtensions
{
    /// <summary>
    ///     (EN) Two non-negative parts with at most two decimals that are not both zero.<br />
    ///     (VI) Hai phần không âm, tối đa hai chữ số thập phân và không cùng bằng 0.
    /// </summary>
    internal static void RuleForDebtParts<T>(this AbstractValidator<T> validator,
        Expression<Func<T, decimal>> principalSelector, Expression<Func<T, decimal>> interestSelector)
    {
        var getInterest = interestSelector.Compile();
        foreach (var selector in new[] { principalSelector, interestSelector })
            validator.RuleFor(selector)
                .GreaterThanOrEqualTo(0).WithMessage(CoreFinanceMessages.DebtPartMustNotBeNegative)
                .DebtAmountScale();

        // Comparing the parts instead of their sum cannot overflow; a negative part already fails its own rule.
        validator.RuleFor(principalSelector)
            .Must((request, principal) => principal > 0 || getInterest(request) > 0)
            .WithMessage(CoreFinanceMessages.DebtTotalMustBePositive);
    }

    /// <summary>
    ///     (EN) At most two decimals, because the column would round silently.<br />
    ///     (VI) Tối đa hai chữ số thập phân, vì cột lưu trữ sẽ âm thầm làm tròn.
    /// </summary>
    internal static IRuleBuilderOptions<T, decimal> DebtAmountScale<T>(this IRuleBuilder<T, decimal> rule) => rule
        .Must(amount => decimal.Round(amount, 2) == amount).WithMessage(CoreFinanceMessages.DebtAmountScaleExceeded);

    /// <summary>
    ///     (EN) borrow or lend.<br />
    ///     (VI) borrow hoặc lend.
    /// </summary>
    internal static IRuleBuilderOptions<T, string?> DebtDirection<T>(this IRuleBuilder<T, string?> rule) => rule
        .Must(direction => direction is DebtIntegrationValues.DirectionBorrow or DebtIntegrationValues.DirectionLend)
        .WithMessage(CoreFinanceMessages.DebtDirectionInvalid);

    /// <summary>
    ///     (EN) A valid calendar day whenever one is sent, and always when it is required.<br />
    ///     (VI) Ngày lịch hợp lệ mỗi khi có gửi, và luôn phải có khi bắt buộc.
    /// </summary>
    internal static IRuleBuilderOptions<T, string?> DebtDate<T>(this IRuleBuilder<T, string?> rule,
        Func<T, bool> isRequired) => rule
        .Must((request, date) => date == null ? !isRequired(request) : DebtIntegrationValues.TryParseDate(date, out _))
        .WithMessage(CoreFinanceMessages.DebtDateInvalid);

    /// <summary>
    ///     (EN) A non-empty identifier whenever one is sent, and always when it is required.<br />
    ///     (VI) Định danh khác rỗng mỗi khi có gửi, và luôn phải có khi bắt buộc.
    /// </summary>
    internal static IRuleBuilderOptions<T, Guid?> DebtReference<T>(this IRuleBuilder<T, Guid?> rule,
        Func<T, bool> isRequired) => rule
        .Must((request, id) => id == null ? !isRequired(request) : id != Guid.Empty);

    /// <summary>
    ///     (EN) A label that fits its column.<br />
    ///     (VI) Nhãn vừa giới hạn cột.
    /// </summary>
    internal static IRuleBuilderOptions<T, string?> DebtLabel<T>(this IRuleBuilder<T, string?> rule) => rule
        .MaximumLength(CoreFinanceMessages.MaxDebtLabelLength).WithMessage(CoreFinanceMessages.DebtLabelTooLong);
}
