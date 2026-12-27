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
    IAccountService accountService)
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