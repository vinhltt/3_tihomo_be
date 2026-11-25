using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PlanningInvestment.Api.Controllers.Base;
using PlanningInvestment.Api.Filters;
using PlanningInvestment.Application.DTOs.DebtPayment;
using PlanningInvestment.Application.Interfaces;

namespace PlanningInvestment.Api.Controllers;

/// <summary>
///     Payments of a debt of the current user. The owner only ever comes from the token. (EN)<br />
///     Thanh toán của khoản nợ của người dùng hiện tại. Chủ sở hữu chỉ lấy từ token. (VI)
/// </summary>
[Authorize]
[TypeFilter(typeof(DebtExceptionFilter))]
[Route("api/debt/{id:guid}/payments")]
public class DebtPaymentController(
    IDebtPaymentService paymentService,
    IDebtPaymentCancellationService cancellationService,
    ILogger<DebtPaymentController> logger) : BaseController(logger)
{
    /// <summary>
    ///     Gets the payments of the debt, newest first. (EN)<br />
    ///     Lấy các thanh toán của khoản, mới nhất trước. (VI)
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<DebtPaymentResponse>>> GetAll(Guid id) =>
        Ok(await paymentService.GetAllAsync(id));

    /// <summary>
    ///     Records a payment with a new transaction. (EN)<br />
    ///     Ghi nhận thanh toán bằng giao dịch mới. (VI)
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<DebtPaymentResponse>> Create(Guid id, [FromBody] DebtPaymentCreateRequest request) =>
        CreatedAtAction(nameof(GetAll), new { id }, await paymentService.CreateAsync(id, request));

    /// <summary>
    ///     Records a payment with an existing transaction. (EN)<br />
    ///     Ghi nhận thanh toán bằng giao dịch có sẵn. (VI)
    /// </summary>
    [HttpPost("link")]
    public async Task<ActionResult<DebtPaymentResponse>> Link(Guid id, [FromBody] DebtPaymentLinkRequest request) =>
        CreatedAtAction(nameof(GetAll), new { id }, await paymentService.LinkAsync(id, request));

    /// <summary>
    ///     Applies a payment that waits to be synced. (EN)<br />
    ///     Áp thanh toán đang chờ đồng bộ. (VI)
    /// </summary>
    [HttpPost("{paymentId:guid}/resync")]
    public async Task<ActionResult<DebtPaymentResponse>> Resync(Guid id, Guid paymentId) =>
        Ok(await paymentService.ResyncAsync(id, paymentId));

    /// <summary>
    ///     Cancels a payment; its transaction is kept. (EN)<br />
    ///     Hủy thanh toán; giao dịch của nó được giữ. (VI)
    /// </summary>
    [HttpPost("{paymentId:guid}/cancel")]
    public async Task<ActionResult<DebtPaymentResponse>> Cancel(Guid id, Guid paymentId) =>
        Ok(await cancellationService.CancelAsync(id, paymentId));
}
