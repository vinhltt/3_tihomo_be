using CoreFinance.Application.DTOs.DebtIntegration;

namespace CoreFinance.Application.Interfaces;

/// <summary>
///     (EN) The only valid write path for transactions linked to a debt of the current owner.<br />
///     (VI) Đường ghi hợp lệ duy nhất cho giao dịch gắn với khoản nợ của owner hiện tại.
/// </summary>
/// <remarks>
///     (EN) Every write runs in one database transaction that holds the debt lock and can be repeated safely. Checks run in
///     this order: replay of a recorded reference, missing references (NotFound), request rules
///     (FluentValidation.ValidationException), state rules. NotFound, InvalidRequest and Conflict mean nothing was
///     written. Cancellation and a missing owner propagate as exceptions.<br />
///     (VI) Mỗi thao tác ghi chạy trong một transaction cơ sở dữ liệu giữ khóa của khoản nợ và lặp lại được an toàn. Thứ tự
///     kiểm tra: gửi lại tham chiếu đã ghi nhận, tham chiếu không tồn tại (NotFound), rule của request
///     (FluentValidation.ValidationException), rule trạng thái. NotFound, InvalidRequest và Conflict nghĩa là chưa ghi gì.
///     Hủy yêu cầu và thiếu owner được truyền ra bằng exception.
/// </remarks>
public interface IDebtIntegrationService
{
    /// <summary>
    ///     (EN) Creates or links the transaction of a payment and confirms its installment. A payment that already has its
    ///     transaction, even soft-deleted, answers that transaction without writing.<br />
    ///     (VI) Tạo hoặc liên kết giao dịch của thanh toán và xác nhận kỳ của nó. Thanh toán đã có giao dịch, kể cả đã xóa
    ///     mềm, trả lại chính giao dịch đó mà không ghi gì.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="paymentId">(EN) The payment, used as the creation and link reference.<br />(VI) Thanh toán, dùng làm tham chiếu tạo và liên kết.</param>
    /// <param name="request">(EN) The payment to record.<br />(VI) Thanh toán cần ghi nhận.</param>
    /// <param name="cancellationToken">(EN) Cancels before commit.<br />(VI) Hủy trước khi commit.</param>
    /// <returns>(EN) The transaction of the payment.<br />(VI) Giao dịch của thanh toán.</returns>
    Task<DebtIntegrationResult<DebtPaymentRecordResponse>> RecordPaymentAsync(Guid debtId, Guid paymentId,
        DebtPaymentRecordRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Unlinks the payment's transaction without deleting it and returns its installment to pending. Succeeds when
    ///     nothing is linked; a permanently locked link is a conflict.<br />
    ///     (VI) Gỡ liên kết giao dịch của thanh toán mà không xóa và đưa kỳ của nó về chờ. Thành công khi không có gì đang
    ///     gắn; liên kết khóa vĩnh viễn là conflict.
    /// </summary>
    /// <param name="debtId">(EN) The debt the payment must belong to.<br />(VI) Khoản nợ mà thanh toán phải thuộc về.</param>
    /// <param name="paymentId">(EN) The payment to release.<br />(VI) Thanh toán cần gỡ.</param>
    /// <param name="cancellationToken">(EN) Cancels before commit.<br />(VI) Hủy trước khi commit.</param>
    /// <returns>(EN) True when the payment holds no transaction any more.<br />(VI) True khi thanh toán không còn giữ giao dịch nào.</returns>
    Task<DebtIntegrationResult<bool>> ReleasePaymentAsync(Guid debtId, Guid paymentId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Creates or links the disbursement of a debt, which runs the other way than its payments. An existing
    ///     disbursement answers itself without writing.<br />
    ///     (VI) Tạo hoặc liên kết giải ngân của khoản nợ, ngược chiều với các thanh toán. Giải ngân đã có trả lại chính nó mà
    ///     không ghi gì.
    /// </summary>
    /// <param name="debtId">(EN) The debt, used as the creation and link reference.<br />(VI) Khoản nợ, dùng làm tham chiếu tạo và liên kết.</param>
    /// <param name="request">(EN) The disbursement to record.<br />(VI) Giải ngân cần ghi nhận.</param>
    /// <param name="cancellationToken">(EN) Cancels before commit.<br />(VI) Hủy trước khi commit.</param>
    /// <returns>(EN) The disbursement.<br />(VI) Giải ngân.</returns>
    Task<DebtIntegrationResult<DebtDisbursementResponse>> RecordDisbursementAsync(Guid debtId,
        DebtDisbursementRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Reads the disbursement currently linked to a debt.<br />
    ///     (VI) Đọc giải ngân đang gắn với khoản nợ.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="cancellationToken">(EN) Cancels the read.<br />(VI) Hủy thao tác đọc.</param>
    /// <returns>(EN) The disbursement, or NotFound.<br />(VI) Giải ngân, hoặc NotFound.</returns>
    Task<DebtIntegrationResult<DebtDisbursementResponse>> GetDisbursementAsync(Guid debtId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Cancels the pending installments of a debt, soft deletes only the disbursement the system created for it, and
    ///     unlinks every other transaction. A permanently locked transaction is a conflict and nothing changes.<br />
    ///     (VI) Hủy các kỳ chờ của khoản nợ, chỉ xóa mềm giải ngân do hệ thống tạo cho chính khoản và gỡ liên kết mọi giao
    ///     dịch khác. Có giao dịch khóa vĩnh viễn thì là conflict và không đổi gì.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="cancellationToken">(EN) Cancels before commit.<br />(VI) Hủy trước khi commit.</param>
    /// <returns>(EN) True when the debt holds nothing any more.<br />(VI) True khi khoản nợ không còn giữ gì.</returns>
    Task<DebtIntegrationResult<bool>> DeleteAsync(Guid debtId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Cancels the pending installments of a debt and, only while a payment transaction is still linked, locks every
    ///     linked transaction permanently.<br />
    ///     (VI) Hủy các kỳ chờ của khoản nợ và, chỉ khi còn giao dịch thanh toán đang gắn, khóa vĩnh viễn mọi giao dịch đang
    ///     gắn.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="cancellationToken">(EN) Cancels before commit.<br />(VI) Hủy trước khi commit.</param>
    /// <returns>(EN) True when closed.<br />(VI) True khi đã đóng.</returns>
    Task<DebtIntegrationResult<bool>> CloseAsync(Guid debtId, CancellationToken cancellationToken = default);
}

/// <summary>
///     (EN) The only valid write path for the installments of a debt of the current owner.<br />
///     (VI) Đường ghi hợp lệ duy nhất cho các kỳ của khoản nợ của owner hiện tại.
/// </summary>
/// <remarks>
///     (EN) Writes follow the transaction, lock, order and failure rules of <see cref="IDebtIntegrationService" />.<br />
///     (VI) Thao tác ghi theo quy tắc transaction, khóa, thứ tự và lỗi của <see cref="IDebtIntegrationService" />.
/// </remarks>
public interface IDebtInstallmentService
{
    /// <summary>
    ///     (EN) Cancels the pending installments with the settlement mark and keeps their adjustment reasons.<br />
    ///     (VI) Hủy các kỳ chờ kèm dấu tất toán và giữ lý do chỉnh của chúng.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="cancellationToken">(EN) Cancels before commit.<br />(VI) Hủy trước khi commit.</param>
    /// <returns>(EN) True when settled.<br />(VI) True khi đã tất toán.</returns>
    Task<DebtIntegrationResult<bool>> SettleAsync(Guid debtId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Returns the installments that carry the settlement mark to pending with their amounts.<br />
    ///     (VI) Đưa các kỳ mang dấu tất toán về chờ với số tiền của chúng.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="cancellationToken">(EN) Cancels before commit.<br />(VI) Hủy trước khi commit.</param>
    /// <returns>(EN) True when restored.<br />(VI) True khi đã khôi phục.</returns>
    Task<DebtIntegrationResult<bool>> RestoreAsync(Guid debtId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Writes the labels to the pending installments and to the ones a restore can bring back.<br />
    ///     (VI) Ghi nhãn vào các kỳ chờ và các kỳ mà khôi phục có thể đưa về.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="request">(EN) The labels.<br />(VI) Các nhãn.</param>
    /// <param name="cancellationToken">(EN) Cancels before commit.<br />(VI) Hủy trước khi commit.</param>
    /// <returns>(EN) True when written.<br />(VI) True khi đã ghi.</returns>
    Task<DebtIntegrationResult<bool>> UpdateLabelsAsync(Guid debtId, DebtLabelsRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Replaces the pending installments with a new schedule version on month-anchored due dates, numbered after the
    ///     processed ones. A stored version answers itself when count, amounts before adjustment and first date match, and
    ///     is a conflict otherwise; labels and direction are not compared.<br />
    ///     (VI) Thay các kỳ chờ bằng version lịch mới có ngày hạn neo theo tháng, đánh số sau các kỳ đã xử lý. Version đã lưu
    ///     trả lại chính nó khi khớp số kỳ, số tiền trước khi chỉnh và ngày kỳ đầu, ngược lại là conflict; không so nhãn và
    ///     chiều.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="version">(EN) The schedule version, above every stored one when new.<br />(VI) Version lịch, lớn hơn mọi version đang lưu khi là version mới.</param>
    /// <param name="request">(EN) The schedule.<br />(VI) Lịch.</param>
    /// <param name="cancellationToken">(EN) Cancels before commit.<br />(VI) Hủy trước khi commit.</param>
    /// <returns>(EN) The installments of the version.<br />(VI) Các kỳ của version.</returns>
    Task<DebtIntegrationResult<DebtScheduleResponse>> ReplaceScheduleAsync(Guid debtId, int version,
        DebtScheduleRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Adjusts one pending installment and keeps the parts it had before its first adjustment.<br />
    ///     (VI) Chỉnh một kỳ đang chờ và giữ các phần trước lần chỉnh đầu tiên.
    /// </summary>
    /// <param name="debtId">(EN) The debt the installment must belong to.<br />(VI) Khoản nợ mà kỳ phải thuộc về.</param>
    /// <param name="installmentId">(EN) The installment.<br />(VI) Kỳ cần chỉnh.</param>
    /// <param name="request">(EN) The new parts and the reason.<br />(VI) Các phần mới và lý do.</param>
    /// <param name="cancellationToken">(EN) Cancels before commit.<br />(VI) Hủy trước khi commit.</param>
    /// <returns>(EN) The adjusted installment.<br />(VI) Kỳ đã chỉnh.</returns>
    Task<DebtIntegrationResult<DebtInstallmentResponse>> AdjustAsync(Guid debtId, Guid installmentId,
        DebtInstallmentAdjustRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Reads the installments of every version and status that are not deleted; empty when the debt has none.<br />
    ///     (VI) Đọc các kỳ của mọi version và trạng thái chưa bị xóa; rỗng khi khoản nợ không có kỳ.
    /// </summary>
    /// <param name="debtId">(EN) The debt.<br />(VI) Khoản nợ.</param>
    /// <param name="cancellationToken">(EN) Cancels the read.<br />(VI) Hủy thao tác đọc.</param>
    /// <returns>(EN) The installments in version and number order.<br />(VI) Các kỳ theo version và số thứ tự.</returns>
    Task<DebtIntegrationResult<IReadOnlyList<DebtInstallmentResponse>>> GetInstallmentsAsync(Guid debtId,
        CancellationToken cancellationToken = default);
}
