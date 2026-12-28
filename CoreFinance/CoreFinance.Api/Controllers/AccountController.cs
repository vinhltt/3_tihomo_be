using CoreFinance.Api.Constants;
using CoreFinance.Api.Controllers.Base;
using CoreFinance.Api.Infrastructures.Filters;
using CoreFinance.Api.Middleware;
using CoreFinance.Application.DTOs.Account;
using CoreFinance.Application.Interfaces;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Contracts.Exceptions;
using Shared.EntityFramework.BaseEfModels;
using Shared.EntityFramework.DTOs;

namespace CoreFinance.Api.Controllers;

/// <summary>
///     Controller for managing accounts. (EN)<br />
///     Controller để quản lý các tài khoản. (VI)
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = CoreFinanceAuthorizationPolicies.Owner)]
[TransactionWriteExceptionFilter]
public class AccountController(
    ILogger<AccountController> logger,
    IAccountService accountService,
    IBalanceRecalculationService balanceRecalculationService)
    : CrudController<Account, AccountCreateRequest,
        AccountUpdateRequest, AccountViewModel, Guid>(logger,
        accountService)
{
    /// <summary>
    ///     Gets a paginated list of accounts based on a filter request. (EN)<br />
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    [HttpPost("filter")]
    public override async Task<ActionResult<IBasePaging<AccountViewModel>>> GetPagingAsync(FilterBodyRequest request)
    {
        var result = await accountService.GetPagingAsync(request);
        return Ok(result);
    }

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Answers 404 {code,message} for a missing or foreign account; the base action answers 500.<br />
    ///     (VI) Trả 404 {code,message} cho account không tồn tại hoặc của người khác; action cơ sở trả 500.
    /// </remarks>
    [HttpGet("{id}")]
    public override async Task<ActionResult> GetById(Guid id) =>
        Ok(await accountService.GetByIdAsync(id)
           ?? throw new EntityNotFoundException(string.Format(CoreFinanceMessages.EntityNotFoundFormat, id)));

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Answers 404 {code,message} for a missing or foreign account and 409 {code,message} when the account is
    ///     busy; the base action hides both behind 500.<br />
    ///     (VI) Trả 404 {code,message} cho account không tồn tại hoặc của người khác và 409 {code,message} khi account đang
    ///     bận; action cơ sở che cả hai bằng 500.
    /// </remarks>
    [HttpPut("{id}")]
    public override async Task<ActionResult> Put(Guid id, [FromForm] AccountUpdateRequest request)
    {
        if (id != request.Id)
            return BadRequest();
        try
        {
            return Ok(await accountService.UpdateAsync(id, request));
        }
        catch (ValidationException validationException)
        {
            // Same ValidationProblemDetails shape as the base action, whose mapping is private.
            foreach (var error in validationException.Errors)
                ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
            return ValidationProblem(ModelState);
        }
        catch (Exception ex) when (!TransactionWriteExceptionFilter.Handles(ex))
        {
            Logger.LogError(
                "An error occurred while updating the entity with ID {Id} - ErrorType: {ErrorType} - StackTrace: {StackTrace}",
                id, ex.GetErrorType(), ex.StackTrace);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    ///     (EN) Requests a recalculation of the account balances from one of its transactions. Answers at once with 202
    ///     {status}; the background job starts without waiting for the quiet time. Answers 404 {code,message} when the account
    ///     or the transaction cannot be reached, 409 {code,message} when recalculation is switched off or the account is
    ///     busy.<br />
    ///     (VI) Yêu cầu tính lại số dư của account từ một giao dịch của nó. Trả ngay 202 {status}; job nền chạy không chờ
    ///     khoảng lặng. Trả 404 {code,message} khi không tới được account hoặc giao dịch, 409 {code,message} khi việc tính lại
    ///     đang tắt hoặc account đang bận.
    /// </summary>
    /// <param name="id">(EN) The account.<br />(VI) Account.</param>
    /// <param name="transactionId">
    ///     (EN) The transaction of the account to recalculate from.<br />(VI) Giao dịch của account để tính lại từ đó.
    /// </param>
    /// <param name="cancellationToken">(EN) Cancels the request.<br />(VI) Hủy yêu cầu.</param>
    [HttpPost("{id}/recalculate-balance/{transactionId}")]
    [ProducesResponseType(typeof(AccountBalanceStatusResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AccountBalanceStatusResponse>> RecalculateBalanceAsync(Guid id, Guid transactionId,
        CancellationToken cancellationToken) =>
        Accepted(await balanceRecalculationService.RequestRecalculationAsync(id, transactionId, cancellationToken));

    /// <summary>
    ///     (EN) Gets the balance recalculation status of an account: UpToDate, Pending or Error. It also works with
    ///     recalculation switched off, and then a written account stays Pending.<br />
    ///     (VI) Lấy trạng thái tính lại số dư của account: UpToDate, Pending hoặc Error. Vẫn đọc được khi việc tính lại đang
    ///     tắt, và khi đó account đã có lần ghi ở mãi trạng thái Pending.
    /// </summary>
    /// <param name="id">(EN) The account.<br />(VI) Account.</param>
    /// <param name="cancellationToken">(EN) Cancels the read.<br />(VI) Hủy thao tác đọc.</param>
    [HttpGet("{id}/balance-status")]
    [ProducesResponseType(typeof(AccountBalanceStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AccountBalanceStatusResponse>> GetBalanceStatusAsync(Guid id,
        CancellationToken cancellationToken) =>
        Ok(await balanceRecalculationService.GetStatusAsync(id, cancellationToken));

    /// <summary>
    ///     (EN) Gets an account by its unique code identifier.<br />
    ///     (VI) Lấy tài khoản theo mã định danh duy nhất.
    /// </summary>
    /// <param name="code">Account code (snake_case format)</param>
    /// <returns>Account details or 404 if not found</returns>
    [HttpGet("code/{code}")]
    [ProducesResponseType(typeof(AccountViewModel), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AccountViewModel>> GetByCodeAsync(string code)
    {
        // Validate code format
        if (string.IsNullOrWhiteSpace(code))
        {
            return BadRequest("Code cannot be empty");
        }

        // Call service
        var result = await accountService.GetByCodeAsync(code);

        if (result == null)
        {
            return NotFound($"Account with code '{code}' not found");
        }

        return Ok(result);
    }

    /// <summary>
    ///     (EN) Gets a list of account selections for UI components.<br />
    ///     (VI) Lấy danh sách lựa chọn tài khoản cho các thành phần giao diện người dùng.
    /// </summary>
    /// <returns></returns>
    [HttpGet("selections")]
    public async Task<ActionResult<IBasePaging<AccountViewModel>>> GetAccountSelectionAsync()
    {
        var result = await accountService.GetAccountSelectionAsync();
        return Ok(result);
    }
}