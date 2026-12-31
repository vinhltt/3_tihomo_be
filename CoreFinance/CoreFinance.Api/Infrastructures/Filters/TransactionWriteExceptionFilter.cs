using CoreFinance.Application.Exceptions;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.UnitOfWorks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Shared.Contracts.Exceptions;

namespace CoreFinance.Api.Infrastructures.Filters;

/// <summary>
///     (EN) Maps the errors of the transaction write guard, of the balance lock, of a missing row, of a switched off
///     recalculation and of a reused Idempotency-Key to {code,message}, with rowIndexes added when InitDate or the
///     balance lock refused rows of a batch. Without it the CRUD actions, which cannot be changed, answer them with
///     500.<br />
///     (VI) Ánh xạ lỗi của điểm kiểm ghi giao dịch, lỗi khóa số dư, lỗi không tìm thấy, lỗi tính lại đang tắt và lỗi
///     Idempotency-Key đã dùng sang {code,message}, thêm rowIndexes khi InitDate hoặc khóa số dư từ chối các dòng của lô.
///     Không có nó thì các action CRUD, vốn không được sửa, trả 500.
/// </summary>
public sealed class TransactionWriteExceptionFilter : ExceptionFilterAttribute
{
    /// <summary>
    ///     (EN) Whether this filter answers the exception; an action with its own catch-all must let it through.<br />
    ///     (VI) Filter này có trả lời exception hay không; action tự bắt mọi lỗi phải để nó đi qua.
    /// </summary>
    public static bool Handles(Exception exception) => Map(exception) != null;

    /// <inheritdoc />
    public override void OnException(ExceptionContext context)
    {
        if (Map(context.Exception) is not { } result) return;
        context.Result = result;
        context.ExceptionHandled = true;
    }

    private static ObjectResult? Map(Exception exception) => exception switch
    {
        TransactionBeforeInitDateException { RowIndexes: { } rowIndexes } => new ObjectResult(new
        {
            code = CoreFinanceErrorCodes.TransactionBeforeInitDate, message = exception.Message, rowIndexes
        }) { StatusCode = StatusCodes.Status409Conflict },
        TransactionBeforeInitDateException => Error(StatusCodes.Status409Conflict,
            CoreFinanceErrorCodes.TransactionBeforeInitDate, exception.Message),
        BalanceRecalculationDisabledException => Error(StatusCodes.Status409Conflict,
            CoreFinanceErrorCodes.BalanceRecalculationDisabled, exception.Message),
        BalanceLockException { RowIndexes: { } rowIndexes } refusal => new ObjectResult(new
        {
            code = refusal.Code, message = refusal.Message, rowIndexes
        }) { StatusCode = StatusCodes.Status409Conflict },
        BalanceLockException refusal => Error(StatusCodes.Status409Conflict, refusal.Code, refusal.Message),
        ResourceLockTimeoutException => Error(StatusCodes.Status409Conflict, CoreFinanceErrorCodes.AccountBusy,
            CoreFinanceMessages.AccountBusy),
        IdempotencyKeyReusedException => Error(StatusCodes.Status409Conflict, CoreFinanceErrorCodes.IdempotencyKeyReused,
            exception.Message),
        EntityNotFoundException => Error(StatusCodes.Status404NotFound, CoreFinanceErrorCodes.ResourceNotFound,
            CoreFinanceMessages.RecordNotFound),
        _ => null
    };

    private static ObjectResult Error(int status, string code, string message) =>
        new(new { code, message }) { StatusCode = status };
}
