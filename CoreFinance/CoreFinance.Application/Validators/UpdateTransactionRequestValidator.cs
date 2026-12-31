using CoreFinance.Application.DTOs.Transaction;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     Validates the <see cref="TransactionUpdateRequest" />. (EN)<br />
///     Thực hiện xác thực cho <see cref="TransactionUpdateRequest" />. (VI)
/// </summary>
public class UpdateTransactionRequestValidator : AbstractValidator<TransactionUpdateRequest>
{
    /// <summary>
    ///     Initializes a new instance of the <see cref="UpdateTransactionRequestValidator" /> class. (EN)<br />
    ///     Khởi tạo một phiên bản mới của lớp <see cref="UpdateTransactionRequestValidator" />. (VI)
    /// </summary>
    public UpdateTransactionRequestValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.AccountId).NotEmpty();
        RuleFor(x => x.TransactionDate).NotEmpty();
        RuleFor(x => x.RevenueAmount).GreaterThanOrEqualTo(0)
            .LessThanOrEqualTo(CreateTransactionRequestValidator.MaxStoredBalance);
        RuleFor(x => x.SpentAmount).GreaterThanOrEqualTo(0)
            .LessThanOrEqualTo(CreateTransactionRequestValidator.MaxStoredBalance);
        RuleFor(x => x.CategoryType).IsInEnum();
        RuleFor(x => x.BalanceManual).InclusiveBetween(-CreateTransactionRequestValidator.MaxStoredBalance,
            CreateTransactionRequestValidator.MaxStoredBalance);
        RuleFor(x => x.BalanceBank).InclusiveBetween(-CreateTransactionRequestValidator.MaxStoredBalance,
            CreateTransactionRequestValidator.MaxStoredBalance);
        RuleFor(x => x.AvailableLimitManual).InclusiveBetween(-CreateTransactionRequestValidator.MaxStoredBalance,
            CreateTransactionRequestValidator.MaxStoredBalance);
        RuleFor(x => x.AvailableLimitBank).InclusiveBetween(-CreateTransactionRequestValidator.MaxStoredBalance,
            CreateTransactionRequestValidator.MaxStoredBalance);
        RuleFor(x => x.AvailableLimitCompare).InclusiveBetween(-CreateTransactionRequestValidator.MaxStoredBalance,
            CreateTransactionRequestValidator.MaxStoredBalance);
        RuleFor(x => x.IncreaseCreditLimit).InclusiveBetween(-CreateTransactionRequestValidator.MaxStoredBalance,
            CreateTransactionRequestValidator.MaxStoredBalance);
        RuleFor(x => x.UsedPercent).InclusiveBetween(-CreateTransactionRequestValidator.MaxStoredPercent,
            CreateTransactionRequestValidator.MaxStoredPercent);
    }
}