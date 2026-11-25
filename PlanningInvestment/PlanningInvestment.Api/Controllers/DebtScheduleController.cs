using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PlanningInvestment.Api.Controllers.Base;
using PlanningInvestment.Api.Filters;
using PlanningInvestment.Application.DTOs.DebtSchedule;
using PlanningInvestment.Application.Interfaces;

namespace PlanningInvestment.Api.Controllers;

/// <summary>
///     Installment schedule of a debt of the current user. The owner only ever comes from the token. (EN)<br />
///     Lịch trả góp của khoản nợ của người dùng hiện tại. Chủ sở hữu chỉ lấy từ token. (VI)
/// </summary>
[Authorize]
[TypeFilter(typeof(DebtExceptionFilter))]
[Route("api/debt/{id:guid}")]
public class DebtScheduleController(IDebtScheduleService scheduleService, ILogger<DebtScheduleController> logger)
    : BaseController(logger)
{
    /// <summary>
    ///     Creates the schedule of a debt that has none. (EN)<br />
    ///     Tạo lịch cho khoản chưa có lịch. (VI)
    /// </summary>
    [HttpPost("schedule")]
    public async Task<ActionResult<DebtScheduleResponse>> Create(Guid id, [FromBody] DebtScheduleCreateRequest request) =>
        CreatedAtAction(nameof(GetInstallments), new { id }, await scheduleService.CreateAsync(id, request));

    /// <summary>
    ///     Tells what a recalculation replaces and which values it would start with. (EN)<br />
    ///     Cho biết việc tính lại sẽ thay gì và bắt đầu với giá trị nào. (VI)
    /// </summary>
    [HttpPost("schedule/recalculate/preview")]
    public async Task<ActionResult<DebtRecalculationPreviewResponse>> PreviewRecalculation(Guid id) =>
        Ok(await scheduleService.PreviewRecalculationAsync(id));

    /// <summary>
    ///     Replaces every installment that is not processed yet. (EN)<br />
    ///     Thay mọi kỳ chưa xử lý. (VI)
    /// </summary>
    [HttpPost("schedule/recalculate")]
    public async Task<ActionResult<DebtScheduleResponse>> Recalculate(Guid id,
        [FromBody] DebtScheduleRecalculateRequest request) => Ok(await scheduleService.RecalculateAsync(id, request));

    /// <summary>
    ///     Gets the installments with their payments. (EN)<br />
    ///     Lấy các kỳ kèm thanh toán của chúng. (VI)
    /// </summary>
    [HttpGet("installments")]
    public async Task<ActionResult<IReadOnlyList<DebtInstallmentResponse>>> GetInstallments(Guid id) =>
        Ok(await scheduleService.GetInstallmentsAsync(id));

    /// <summary>
    ///     Changes one pending installment. (EN)<br />
    ///     Chỉnh một kỳ chờ xử lý. (VI)
    /// </summary>
    [HttpPut("installments/{installmentId:guid}")]
    public async Task<ActionResult<DebtInstallmentResponse>> Adjust(Guid id, Guid installmentId,
        [FromBody] DebtInstallmentAdjustRequest request) => Ok(await scheduleService.AdjustAsync(id, installmentId, request));
}
