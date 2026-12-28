using CoreFinance.Application.DTOs.Transaction;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     Validates the <see cref="TransactionCreateRequest" />. (EN)<br />
///     Thực hiện xác thực cho <see cref="TransactionCreateRequest" />. (VI)
/// </summary>
public class CreateTransactionRequestValidator : AbstractValidator<TransactionCreateRequest>
{
    // Largest value of the decimal(18,2) balance columns; anything beyond it would fail in the database.
    internal const decimal MaxStoredBalance = 9999999999999999.99m;

    /// <summary>
    ///     Initializes a new instance of the <see cref="CreateTransactionRequestValidator" /> class. (EN)<br />
    ///     Khởi tạo một phiên bản mới của lớp <see cref="CreateTransactionRequestValidator" />. (VI)
    /// </summary>
    public CreateTransactionRequestValidator()
    {
        RuleFor(x => x.AccountId).NotEmpty();
        RuleFor(x => x.TransactionDate).NotEmpty();
        RuleFor(x => x.RevenueAmount).GreaterThanOrEqualTo(0);
        RuleFor(x => x.SpentAmount).GreaterThanOrEqualTo(0);
        RuleFor(x => x.CategoryType).IsInEnum();
        RuleFor(x => x.BalanceManual).InclusiveBetween(-MaxStoredBalance, MaxStoredBalance);
        RuleFor(x => x.BalanceBank).InclusiveBetween(-MaxStoredBalance, MaxStoredBalance);
    }
}