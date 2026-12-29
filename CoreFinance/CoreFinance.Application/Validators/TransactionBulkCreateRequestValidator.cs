using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Domain.Constants;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     (EN) Validates the envelope of a <see cref="TransactionBulkCreateRequest" />: its number of rows. The rows are
///     checked by the service, after the account is known to belong to the caller.<br />
///     (VI) Kiểm phần bao của <see cref="TransactionBulkCreateRequest" />: số dòng của lô. Từng dòng do service kiểm, sau
///     khi đã biết account thuộc về bên gọi.
/// </summary>
public class TransactionBulkCreateRequestValidator : AbstractValidator<TransactionBulkCreateRequest>
{
    /// <summary>
    ///     (EN) Initializes the rules of the envelope.<br />
    ///     (VI) Khởi tạo các quy tắc của phần bao.
    /// </summary>
    public TransactionBulkCreateRequestValidator()
    {
        RuleFor(request => request.Items)
            .Must(items => items.Count is >= 1 and <= CoreFinanceMessages.MaxBatchSize)
            .WithMessage(CoreFinanceMessages.TransactionBulkSizeInvalid);
    }
}
