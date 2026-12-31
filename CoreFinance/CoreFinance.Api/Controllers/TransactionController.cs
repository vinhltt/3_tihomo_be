using System.Text.Json;
using CoreFinance.Api.Constants;
using CoreFinance.Api.Controllers.Base;
using CoreFinance.Api.Infrastructures.Filters;
using CoreFinance.Api.Infrastructures.Json;
using CoreFinance.Api.Middleware;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Interfaces;
using Shared.EntityFramework.DTOs;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Contracts.Exceptions;
using Shared.EntityFramework.BaseEfModels;

namespace CoreFinance.Api.Controllers;

/// <summary>
///     Controller for managing transactions. (EN)<br />
///     Controller để quản lý các giao dịch. (VI)
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = CoreFinanceAuthorizationPolicies.Owner)]
[TransactionWriteExceptionFilter]
public class TransactionController(
    ILogger<TransactionController> logger,
    ITransactionService transactionService,
    ITransactionBulkService transactionBulkService,
    IOptions<JsonOptions> jsonOptions)
    : CrudController<Transaction, TransactionCreateRequest,
        TransactionUpdateRequest, TransactionViewModel, Guid>(logger,
        transactionService)
{
    [HttpPost("filter")]
    public override async Task<ActionResult<IBasePaging<TransactionViewModel>>> GetPagingAsync(
        FilterBodyRequest request)
    {
        var result = await transactionService.GetPagingAsync(request);
        return Ok(result);
    }

    /// <summary>
    ///     (EN) Creates up to 500 transactions of one account as a whole and answers their ids in row order. Rows are
    ///     sorted by time first: rows of the same day with different times sort by time before row order, which only
    ///     decides between rows of the same instant.<br />
    ///     (VI) Tạo trọn gói tối đa 500 giao dịch của một account và trả id theo thứ tự dòng. Giao dịch được xếp theo thời
    ///     điểm trước: các dòng cùng ngày nhưng khác giờ xếp theo giờ trước, thứ tự dòng chỉ phân định các dòng cùng thời
    ///     điểm.
    /// </summary>
    /// <remarks>
    ///     (EN) The optional header Idempotency-Key (1 to 200 characters, a UUID v7 is recommended) makes a resend safe: the
    ///     same key and content answer the ids of the first send without writing again, even after those transactions were
    ///     edited or deleted. A batch that was refused keeps no key. Without the header nothing is deduplicated.<br />
    ///     (VI) Header tùy chọn Idempotency-Key (1 đến 200 ký tự, nên dùng UUID v7) để gửi lại an toàn: cùng key và nội dung
    ///     trả id của lần gửi đầu mà không ghi lại, kể cả khi các giao dịch đó đã bị sửa hay xóa. Lô bị từ chối không giữ
    ///     key. Không gửi header thì không chống gửi trùng.
    /// </remarks>
    /// <param name="body">(EN) The account and the rows.<br />(VI) Account và các dòng.</param>
    /// <returns>
    ///     (EN) 200 with the ids; 400 with errors keyed by JSON name such as items[3].revenueAmount, or Idempotency-Key for
    ///     an empty, blank or too long key; 409 {code,message} when the account is busy or the key was used for another
    ///     account or other content (idempotency_key_reused), or with rowIndexes when rows are before InitDate
    ///     (transaction_before_init_date) or, if none is, in the locked region (transaction_balance_locked).<br />
    ///     (VI) 200 kèm id; 400 kèm lỗi theo tên JSON như items[3].revenueAmount, hoặc Idempotency-Key khi key rỗng, chỉ có
    ///     khoảng trắng hay quá dài; 409 {code,message} khi account đang bận hoặc key đã dùng cho account khác hay nội dung
    ///     khác (idempotency_key_reused), hoặc kèm rowIndexes khi có dòng trước InitDate (transaction_before_init_date)
    ///     hay, nếu không có dòng nào như vậy, trong đoạn khóa (transaction_balance_locked).
    /// </returns>
    [HttpPost("bulk")]
    public async Task<ActionResult> CreateBulkAsync([FromBody] TransactionBulkCreateBody body)
    {
        var request = body.ToRequest(jsonOptions.Value.JsonSerializerOptions);
        // Read from the headers: [FromHeader] turns an empty value into null, which would pass as "not sent".
        if (Request.Headers.TryGetValue(CoreFinanceMessages.IdempotencyKeyHeader, out var idempotencyKey))
            request.IdempotencyKey = idempotencyKey.ToString();
        try
        {
            return Ok(await transactionBulkService.CreateAsync(request));
        }
        catch (ValidationException validationException)
        {
            // Not ModelState, which stops at 200 errors: a batch has up to 500 rows.
            var errors = validationException.Errors
                // The key error is named after its header, which is not a JSON name.
                .GroupBy(error => error.PropertyName == CoreFinanceMessages.IdempotencyKeyHeader
                    ? error.PropertyName
                    : string.Join('.', error.PropertyName.Split('.').Select(JsonNamingPolicy.CamelCase.ConvertName)))
                .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).ToArray());
            return ValidationProblem(new ValidationProblemDetails(errors));
        }
    }

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Answers 404 {code,message} for a missing or foreign transaction; the base action answers 500.<br />
    ///     (VI) Trả 404 {code,message} cho giao dịch không tồn tại hoặc của người khác; action cơ sở trả 500.
    /// </remarks>
    [HttpGet("{id}")]
    public override async Task<ActionResult> GetById(Guid id) =>
        Ok(await transactionService.GetByIdAsync(id)
           ?? throw new EntityNotFoundException(string.Format(CoreFinanceMessages.EntityNotFoundFormat, id)));

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Answers 409 {code,message} when a debt link locks the change or another write won the race; the base action
    ///     hides both behind 500.<br />
    ///     (VI) Trả 409 {code,message} khi liên kết nợ khóa thay đổi hoặc một thao tác ghi khác thắng; action cơ sở che cả hai
    ///     bằng 500.
    /// </remarks>
    [HttpPut("{id}")]
    public override async Task<ActionResult> Put(Guid id, [FromForm] TransactionUpdateRequest request)
    {
        if (id != request.Id)
            return BadRequest();
        try
        {
            return Ok(await transactionService.UpdateAsync(id, request));
        }
        catch (ValidationException validationException)
        {
            // Same ValidationProblemDetails shape as the base action, whose mapping is private.
            foreach (var error in validationException.Errors)
                ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
            return ValidationProblem(ModelState);
        }
        catch (DebtLinkedTransactionLockedException lockedException)
        {
            return DebtLinkedConflict(lockedException);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConcurrencyConflict();
        }
        catch (Exception ex) when (!TransactionWriteExceptionFilter.Handles(ex))
        {
            Logger.LogError(
                "An error occurred while updating the entity with ID {Id} - ErrorType: {ErrorType} - StackTrace: {StackTrace}",
                id, ex.GetErrorType(), ex.StackTrace);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Answers 409 {code,message} when a debt link locks the transaction or another write won the race.<br />
    ///     (VI) Trả 409 {code,message} khi liên kết nợ khóa giao dịch hoặc một thao tác ghi khác thắng.
    /// </remarks>
    [HttpDelete("{id}")]
    public override async Task<ActionResult> Delete(Guid id)
    {
        try
        {
            return await base.Delete(id);
        }
        catch (DebtLinkedTransactionLockedException lockedException)
        {
            return DebtLinkedConflict(lockedException);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConcurrencyConflict();
        }
    }

    private ConflictObjectResult DebtLinkedConflict(DebtLinkedTransactionLockedException lockedException) =>
        Conflict(new { code = CoreFinanceErrorCodes.DebtLinkedTransactionLocked, message = lockedException.Message });

    private ConflictObjectResult ConcurrencyConflict() =>
        Conflict(new { code = CoreFinanceErrorCodes.ConcurrencyConflict, message = CoreFinanceMessages.TransactionChanged });
}