using CoreFinance.Api.Constants;
using CoreFinance.Api.Infrastructures.Filters;
using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Application.Enums;
using CoreFinance.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CoreFinance.Api.Controllers;

/// <summary>
///     (EN) Internal debt API for the debt-owning service, which forwards the bearer of its user.<br />
///     (VI) API nợ nội bộ cho service quản lý khoản nợ; service đó chuyển tiếp bearer của người dùng.
/// </summary>
/// <remarks>
///     (EN) Mapped outside /api/ so the gateway never routes to it. The owner comes only from the token. Success answers
///     200 with the data; every error answers {code,message}.<br />
///     (VI) Map ngoài /api/ nên gateway không bao giờ định tuyến tới. Owner chỉ lấy từ token. Thành công trả 200 kèm dữ
///     liệu; mọi lỗi trả {code,message}.
/// </remarks>
[ApiController]
[Route("internal/debt/{debtId:guid}")]
[Authorize(Policy = CoreFinanceAuthorizationPolicies.Owner)]
[TypeFilter(typeof(ExpectedTransactionActionFilter), Order = int.MinValue)]
public class DebtIntegrationController(
    IDebtIntegrationService integrationService,
    IDebtInstallmentService installmentService) : ControllerBase
{
    /// <summary>
    ///     (EN) Records a payment by creating or linking its transaction, once per payment.<br />
    ///     (VI) Ghi nhận thanh toán bằng cách tạo hoặc liên kết giao dịch, một lần cho mỗi thanh toán.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="paymentId">(EN) The payment.<br />(VI) Thanh toán.</param>
    /// <param name="request">(EN) The payment to record.<br />(VI) Thanh toán cần ghi nhận.</param>
    /// <returns>(EN) The transaction of the payment.<br />(VI) Giao dịch của thanh toán.</returns>
    [HttpPost("payments/{paymentId:guid}/record")]
    public async Task<IActionResult> RecordPayment(Guid debtId, Guid paymentId, [FromBody] DebtPaymentRecordRequest request)
    {
        return Respond(await integrationService.RecordPaymentAsync(debtId, paymentId, request, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Unlinks the transaction of a payment and reopens its installment.<br />
    ///     (VI) Gỡ liên kết giao dịch của thanh toán và mở lại kỳ của nó.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="paymentId">(EN) The payment.<br />(VI) Thanh toán.</param>
    /// <returns>(EN) 200, also when nothing is linked.<br />(VI) 200, kể cả khi không có gì đang gắn.</returns>
    [HttpPost("payments/{paymentId:guid}/release")]
    public async Task<IActionResult> ReleasePayment(Guid debtId, Guid paymentId)
    {
        return Respond(await integrationService.ReleasePaymentAsync(debtId, paymentId, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Records the disbursement by creating or linking its transaction, once per debt.<br />
    ///     (VI) Ghi nhận giải ngân bằng cách tạo hoặc liên kết giao dịch, một lần cho mỗi khoản.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="request">(EN) The disbursement to record.<br />(VI) Giải ngân cần ghi nhận.</param>
    /// <returns>(EN) The disbursement.<br />(VI) Giải ngân.</returns>
    [HttpPost("disbursement")]
    public async Task<IActionResult> RecordDisbursement(Guid debtId, [FromBody] DebtDisbursementRequest request)
    {
        return Respond(await integrationService.RecordDisbursementAsync(debtId, request, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Reads the disbursement of a debt.<br />
    ///     (VI) Đọc giải ngân của khoản nợ.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <returns>(EN) The disbursement, or 404.<br />(VI) Giải ngân, hoặc 404.</returns>
    [HttpGet("disbursement")]
    public async Task<IActionResult> GetDisbursement(Guid debtId)
    {
        return Respond(await integrationService.GetDisbursementAsync(debtId, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Releases everything a deleted debt holds and deletes the disbursement the system created for it.<br />
    ///     (VI) Gỡ mọi thứ khoản nợ bị xóa đang giữ và xóa giải ngân do hệ thống tạo cho khoản.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <returns>(EN) 200, or 409 when a transaction is locked permanently.<br />(VI) 200, hoặc 409 khi có giao dịch khóa vĩnh viễn.</returns>
    [HttpDelete]
    public async Task<IActionResult> Delete(Guid debtId)
    {
        return Respond(await integrationService.DeleteAsync(debtId, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Cancels the pending installments and locks the linked transactions while a payment is linked.<br />
    ///     (VI) Hủy các kỳ chờ và khóa các giao dịch đang gắn khi còn thanh toán đang gắn.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <returns>(EN) 200, also when already closed.<br />(VI) 200, kể cả khi đã đóng.</returns>
    [HttpPost("close")]
    public async Task<IActionResult> Close(Guid debtId)
    {
        return Respond(await integrationService.CloseAsync(debtId, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Cancels the pending installments with the settlement mark.<br />
    ///     (VI) Hủy các kỳ chờ kèm dấu tất toán.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <returns>(EN) 200, also when already settled.<br />(VI) 200, kể cả khi đã tất toán.</returns>
    [HttpPost("settle")]
    public async Task<IActionResult> Settle(Guid debtId)
    {
        return Respond(await installmentService.SettleAsync(debtId, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Reopens the installments that carry the settlement mark.<br />
    ///     (VI) Mở lại các kỳ mang dấu tất toán.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <returns>(EN) 200, also when nothing carries the mark.<br />(VI) 200, kể cả khi không kỳ nào mang dấu.</returns>
    [HttpPost("restore")]
    public async Task<IActionResult> Restore(Guid debtId)
    {
        return Respond(await installmentService.RestoreAsync(debtId, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Writes the debt name and counterparty to the installments the debt can still use.<br />
    ///     (VI) Ghi tên khoản nợ và đối tác vào các kỳ mà khoản nợ còn dùng được.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="request">(EN) The labels.<br />(VI) Các nhãn.</param>
    /// <returns>(EN) 200 when written.<br />(VI) 200 khi đã ghi.</returns>
    [HttpPut("labels")]
    public async Task<IActionResult> UpdateLabels(Guid debtId, [FromBody] DebtLabelsRequest request)
    {
        return Respond(await installmentService.UpdateLabelsAsync(debtId, request, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Creates or replaces the pending installments under a schedule version.<br />
    ///     (VI) Tạo hoặc thay các kỳ chờ theo một version lịch.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="version">(EN) The schedule version.<br />(VI) Version lịch.</param>
    /// <param name="request">(EN) The schedule.<br />(VI) Lịch.</param>
    /// <returns>(EN) The installments of the version.<br />(VI) Các kỳ của version.</returns>
    [HttpPost("schedules/{version:int}")]
    public async Task<IActionResult> ReplaceSchedule(Guid debtId, int version, [FromBody] DebtScheduleRequest request)
    {
        return Respond(await installmentService.ReplaceScheduleAsync(debtId, version, request, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Adjusts one pending installment with a reason.<br />
    ///     (VI) Chỉnh một kỳ đang chờ kèm lý do.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="installmentId">(EN) The installment.<br />(VI) Kỳ cần chỉnh.</param>
    /// <param name="request">(EN) The new parts and the reason.<br />(VI) Các phần mới và lý do.</param>
    /// <returns>(EN) The adjusted installment.<br />(VI) Kỳ đã chỉnh.</returns>
    [HttpPut("installments/{installmentId:guid}")]
    public async Task<IActionResult> AdjustInstallment(Guid debtId, Guid installmentId,
        [FromBody] DebtInstallmentAdjustRequest request)
    {
        return Respond(await installmentService.AdjustAsync(debtId, installmentId, request, HttpContext.RequestAborted));
    }

    /// <summary>
    ///     (EN) Lists the installments of a debt in every version and status.<br />
    ///     (VI) Liệt kê các kỳ của khoản nợ ở mọi version và trạng thái.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <returns>(EN) The installments, empty when there are none.<br />(VI) Các kỳ, rỗng khi không có.</returns>
    [HttpGet("installments")]
    public async Task<IActionResult> GetInstallments(Guid debtId)
    {
        return Respond(await installmentService.GetInstallmentsAsync(debtId, HttpContext.RequestAborted));
    }

    private IActionResult Respond<T>(DebtIntegrationResult<T> result)
    {
        var status = result.Outcome switch
        {
            ExpectedTransactionActionOutcome.Success => StatusCodes.Status200OK,
            ExpectedTransactionActionOutcome.NotFound => StatusCodes.Status404NotFound,
            ExpectedTransactionActionOutcome.InvalidRequest => StatusCodes.Status400BadRequest,
            ExpectedTransactionActionOutcome.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };
        return status == StatusCodes.Status200OK
            ? Ok(result.Data)
            : StatusCode(status, new { code = result.Code, message = result.Message });
    }
}
