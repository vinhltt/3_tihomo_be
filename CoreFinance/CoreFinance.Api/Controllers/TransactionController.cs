using CoreFinance.Api.Constants;
using CoreFinance.Api.Controllers.Base;
using CoreFinance.Api.Infrastructures.Filters;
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
    ITransactionService transactionService)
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