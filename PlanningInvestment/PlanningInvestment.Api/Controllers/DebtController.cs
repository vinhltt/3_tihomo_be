using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PlanningInvestment.Api.Controllers.Base;
using PlanningInvestment.Api.Filters;
using PlanningInvestment.Application.DTOs.Debt;
using PlanningInvestment.Application.Interfaces;
using Shared.EntityFramework.BaseEfModels;
using Shared.EntityFramework.DTOs;

namespace PlanningInvestment.Api.Controllers;

/// <summary>
///     Debts of the current user. The owner only ever comes from the token. (EN)<br />
///     Khoản nợ của người dùng hiện tại. Chủ sở hữu chỉ lấy từ token. (VI)
/// </summary>
[Authorize]
[TypeFilter(typeof(DebtExceptionFilter))]
public class DebtController(IDebtService debtService, ILogger<DebtController> logger) : BaseController(logger)
{
    /// <summary>
    ///     Gets a page of debts. (EN)<br />
    ///     Lấy một trang khoản nợ. (VI)
    /// </summary>
    [HttpPost("filter")]
    public async Task<ActionResult<IBasePaging<DebtResponse>>> GetPaging([FromBody] FilterBodyRequest request) =>
        Ok(await debtService.GetPagingAsync(request));

    /// <summary>
    ///     Gets the outstanding principal, one total per direction. (EN)<br />
    ///     Lấy dư nợ gốc, mỗi chiều một tổng. (VI)
    /// </summary>
    [HttpGet("totals")]
    public async Task<ActionResult<DebtTotalsResponse>> GetTotals() => Ok(await debtService.GetTotalsAsync());

    /// <summary>
    ///     Gets one debt. (EN)<br />
    ///     Lấy một khoản nợ. (VI)
    /// </summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<DebtResponse>> Get(Guid id) => Ok(await debtService.GetAsync(id));

    /// <summary>
    ///     Creates a debt, with its disbursement when asked for. (EN)<br />
    ///     Tạo khoản nợ, kèm giải ngân khi được yêu cầu. (VI)
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<DebtResponse>> Create([FromBody] DebtCreateRequest request)
    {
        var debt = await debtService.CreateAsync(request);
        return CreatedAtAction(nameof(Get), new { id = debt.Id }, debt);
    }

    /// <summary>
    ///     Edits a debt. (EN)<br />
    ///     Sửa khoản nợ. (VI)
    /// </summary>
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<DebtResponse>> Update(Guid id, [FromBody] DebtUpdateRequest request) =>
        Ok(await debtService.UpdateAsync(id, request));

    /// <summary>
    ///     Closes a debt for good. (EN)<br />
    ///     Đóng khoản nợ, không mở lại được. (VI)
    /// </summary>
    [HttpPost("{id:guid}/close")]
    public async Task<ActionResult<DebtResponse>> Close(Guid id) => Ok(await debtService.CloseAsync(id));

    /// <summary>
    ///     Tells what deleting the debt does to its disbursement transaction. (EN)<br />
    ///     Cho biết việc xóa khoản làm gì với giao dịch giải ngân. (VI)
    /// </summary>
    [HttpGet("{id:guid}/delete-preview")]
    public async Task<ActionResult<DebtDeletePreviewResponse>> PreviewDeletion(Guid id) =>
        Ok(await debtService.PreviewDeletionAsync(id));

    /// <summary>
    ///     Deletes a debt, or cancels it while it is provisioning. (EN)<br />
    ///     Xóa khoản nợ, hoặc hủy khi khoản đang hoàn tất. (VI)
    /// </summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        await debtService.DeleteAsync(id);
        return NoContent();
    }

    /// <summary>
    ///     Finishes what CoreFinance has not confirmed yet; no content when that deleted the debt. (EN)<br />
    ///     Hoàn tất điều CoreFinance chưa xác nhận; không có nội dung khi việc đó đã xóa khoản. (VI)
    /// </summary>
    [HttpPost("{id:guid}/resync")]
    public async Task<ActionResult<DebtResponse>> Resync(Guid id) =>
        await debtService.ResyncAsync(id) is { } debt ? Ok(debt) : NoContent();
}
