using System.Globalization;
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
    IBalanceRecalculationService balanceRecalculationService,
    IBalanceLockService balanceLockService)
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
            return ToValidationProblem(validationException);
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
    ///     (EN) Locks every transaction of the account up to the target. Answers 200 with the account detail; 404
    ///     {code,message} when the account or the transaction cannot be reached, then 400 for a missing or malformed
    ///     version, then 409 {code,message} when the lock is refused.<br />
    ///     (VI) Khóa mọi giao dịch của account tới giao dịch đích. Trả 200 kèm chi tiết account; 404 {code,message} khi
    ///     không tới được account hoặc giao dịch, sau đó 400 khi thiếu hoặc sai dạng version, sau đó 409 {code,message} khi
    ///     việc khóa bị từ chối.
    /// </summary>
    /// <param name="id">(EN) The account.<br />(VI) Account.</param>
    /// <param name="transactionId">(EN) The transaction to lock to.<br />(VI) Giao dịch cần khóa tới.</param>
    /// <param name="version">
    ///     (EN) The version of that transaction as the client read it.<br />(VI) Version của giao dịch đó mà client đã đọc.
    /// </param>
    /// <param name="cancellationToken">(EN) Cancels the request.<br />(VI) Hủy yêu cầu.</param>
    [HttpPost("{id}/lock-balance/{transactionId}")]
    [ProducesResponseType(typeof(AccountDetailViewModel), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> LockBalanceAsync(Guid id, Guid transactionId, [FromForm] string? version,
        CancellationToken cancellationToken)
    {
        // Bound as text: a malformed value must be refused after the 404 checks, not by model binding before them.
        var request = new BalanceLockRequest
        {
            Version = uint.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : null
        };
        try
        {
            await balanceLockService.LockAsync(id, transactionId, request, cancellationToken);
        }
        catch (ValidationException validationException)
        {
            return ToValidationProblem(validationException);
        }

        return await GetById(id);
    }

    /// <summary>
    ///     (EN) Moves the marker back to a locked transaction, or unlocks all when the request sends no data. Answers 200
    ///     with the account detail; 400 when the request sends data without a valid transactionId in a form, before
    ///     anything is read; 404 {code,message} when the account or the transaction cannot be reached, 409 {code,message}
    ///     when the transaction is not locked or the account is busy.<br />
    ///     (VI) Dời mốc lùi về một giao dịch đang khóa, hoặc mở toàn bộ khi yêu cầu không gửi dữ liệu. Trả 200 kèm chi tiết
    ///     account; 400 khi có gửi dữ liệu mà form không có transactionId hợp lệ, trước khi đọc bất cứ gì; 404
    ///     {code,message} khi không tới được account hoặc giao dịch, 409 {code,message} khi giao dịch không ở trạng thái khóa
    ///     hoặc account đang bận.
    /// </summary>
    /// <param name="id">(EN) The account.<br />(VI) Account.</param>
    /// <param name="request">(EN) The new last locked transaction.<br />(VI) Giao dịch khóa cuối mới.</param>
    /// <param name="cancellationToken">(EN) Cancels the request.<br />(VI) Hủy yêu cầu.</param>
    [HttpPost("{id}/unlock-balance")]
    [ProducesResponseType(typeof(AccountDetailViewModel), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> UnlockBalanceAsync(Guid id, [FromForm] BalanceUnlockRequest request,
        CancellationToken cancellationToken)
    {
        // A null transaction unlocks everything, and binding also gives null for data sent the wrong way, so null is
        // taken only from a request without a query string, form fields, files or other body.
        if (request.TransactionId == null
            && (Request.QueryString.HasValue
                || (Request.HasFormContentType
                    ? Request.Form.Count > 0 || Request.Form.Files.Count > 0
                    // One byte tells whether there is a body; a JSON body may come without Content-Length.
                    : await Request.Body.ReadAsync(new byte[1], cancellationToken) > 0)))
            ModelState.AddModelError("transactionId", CoreFinanceMessages.BalanceUnlockTransactionRequired);

        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        await balanceLockService.UnlockAsync(id, request, cancellationToken);
        return await GetById(id);
    }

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

    // Same ValidationProblemDetails shape as the base actions, whose mapping is private.
    private ActionResult ToValidationProblem(ValidationException validationException)
    {
        foreach (var error in validationException.Errors)
            ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
        return ValidationProblem(ModelState);
    }
}