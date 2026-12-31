using CoreFinance.Application.DTOs.Account;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     Validates the <see cref="AccountCreateRequest" />. (EN)<br />
///     Thực hiện xác thực cho <see cref="AccountCreateRequest" />. (VI)
/// </summary>
public class CreateAccountRequestValidator : AbstractValidator<AccountCreateRequest>
{
    /// <summary>
    ///     Initializes a new instance of the <see cref="CreateAccountRequestValidator" /> class. (EN)<br />
    ///     Khởi tạo một phiên bản mới của lớp <see cref="CreateAccountRequestValidator" />. (VI)
    /// </summary>
    public CreateAccountRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Currency).NotEmpty().MaximumLength(10);
        RuleFor(x => x.CreditLimit).InclusiveBetween(0m, CreateTransactionRequestValidator.MaxStoredBalance);
        // Their sum is the AvailableLimit of a card. An out-of-range CreditLimit has its own error and is not summed.
        RuleFor(x => x.InitialBalance)
            .LessThanOrEqualTo(x => CreateTransactionRequestValidator.MaxStoredBalance - x.CreditLimit)
            .When(x => x.CreditLimit is >= 0 and <= CreateTransactionRequestValidator.MaxStoredBalance);
        this.RuleForAccountCode(x => x.Code);
    }
}