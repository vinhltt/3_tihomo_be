using System.Linq.Expressions;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Domain.Constants;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     Validates the <see cref="TransactionCreateRequest" />. (EN)<br />
///     Thực hiện xác thực cho <see cref="TransactionCreateRequest" />. (VI)
/// </summary>
public class CreateTransactionRequestValidator : AbstractValidator<TransactionCreateRequest>
{
    // Largest value of the decimal(18,2) balance and amount columns; anything beyond it would fail in the database.
    internal const decimal MaxStoredBalance = 9999999999999999.99m;

    // Largest value of the decimal(5,2) UsedPercent column.
    internal const decimal MaxStoredPercent = 999.99m;

    /// <summary>
    ///     Initializes a new instance of the <see cref="CreateTransactionRequestValidator" /> class. (EN)<br />
    ///     Khởi tạo một phiên bản mới của lớp <see cref="CreateTransactionRequestValidator" />. (VI)
    /// </summary>
    public CreateTransactionRequestValidator()
    {
        RuleFor(x => x.AccountId).NotEmpty();
        RuleFor(x => x.TransactionDate).NotEmpty();
        RuleFor(x => x.RevenueAmount).GreaterThanOrEqualTo(0).LessThanOrEqualTo(MaxStoredBalance);
        RuleFor(x => x.SpentAmount).GreaterThanOrEqualTo(0).LessThanOrEqualTo(MaxStoredBalance);
        RuleFor(x => x.CategoryType).IsInEnum();
        RuleFor(x => x.BalanceManual).InclusiveBetween(-MaxStoredBalance, MaxStoredBalance);
        RuleFor(x => x.BalanceBank).InclusiveBetween(-MaxStoredBalance, MaxStoredBalance);
        RuleFor(x => x.AvailableLimit).InclusiveBetween(-MaxStoredBalance, MaxStoredBalance);
        RuleFor(x => x.AvailableLimitManual).InclusiveBetween(-MaxStoredBalance, MaxStoredBalance);
        RuleFor(x => x.AvailableLimitBank).InclusiveBetween(-MaxStoredBalance, MaxStoredBalance);
        RuleFor(x => x.AvailableLimitCompare).InclusiveBetween(-MaxStoredBalance, MaxStoredBalance);
        RuleFor(x => x.IncreaseCreditLimit).InclusiveBetween(-MaxStoredBalance, MaxStoredBalance);
        RuleFor(x => x.UsedPercent).InclusiveBetween(-MaxStoredPercent, MaxStoredPercent);
        // The lengths of the text columns.
        TextRule(x => x.Description, 500);
        TextRule(x => x.TransactionCode, 50);
        TextRule(x => x.CategorySummary, 200);
        TextRule(x => x.Note, 1000);
        TextRule(x => x.ImportFrom, 100);
        TextRule(x => x.Group, 100);
    }

    // PostgreSQL text cannot hold a NUL character; without this rule the insert would fail with no row or field.
    private void TextRule(Expression<Func<TransactionCreateRequest, string?>> field, int maxLength)
    {
        RuleFor(field).Cascade(CascadeMode.Stop)
            .MaximumLength(maxLength)
            .Must(text => text?.Contains('\0') != true).WithMessage(CoreFinanceMessages.TextContainsNul);
    }
}