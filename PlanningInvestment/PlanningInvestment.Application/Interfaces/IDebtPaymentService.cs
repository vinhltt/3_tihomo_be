using PlanningInvestment.Application.DTOs.DebtPayment;

namespace PlanningInvestment.Application.Interfaces;

/// <summary>
///     Records the payments of a debt and applies each of them to the balance once. (EN)<br />
///     Ghi nhận thanh toán của khoản nợ và áp mỗi thanh toán vào dư nợ đúng một lần. (VI)
/// </summary>
public interface IDebtPaymentService
{
    /// <summary>
    ///     Gets the payments of the debt, newest first. (EN)<br />
    ///     Lấy các thanh toán của khoản, mới nhất trước. (VI)
    /// </summary>
    Task<IReadOnlyList<DebtPaymentResponse>> GetAllAsync(Guid debtId);

    /// <summary>
    ///     Records a payment with a new transaction. A payment of unknown outcome is returned as pending. (EN)<br />
    ///     Ghi nhận thanh toán bằng giao dịch mới. Thanh toán không rõ kết quả được trả về ở trạng thái chờ. (VI)
    /// </summary>
    Task<DebtPaymentResponse> CreateAsync(Guid debtId, DebtPaymentCreateRequest request);

    /// <summary>
    ///     Records a payment with an existing transaction. A payment of unknown outcome is returned as pending. (EN)<br />
    ///     Ghi nhận thanh toán bằng giao dịch có sẵn. Thanh toán không rõ kết quả được trả về ở trạng thái chờ. (VI)
    /// </summary>
    Task<DebtPaymentResponse> LinkAsync(Guid debtId, DebtPaymentLinkRequest request);

    /// <summary>
    ///     Applies a pending payment; a payment that is already applied is returned unchanged. (EN)<br />
    ///     Áp thanh toán đang chờ; thanh toán đã áp được trả về nguyên vẹn. (VI)
    /// </summary>
    Task<DebtPaymentResponse> ResyncAsync(Guid debtId, Guid paymentId);
}

/// <summary>
///     Cancels payments, and finishes what an application or a cancellation left to do in CoreFinance. (EN)<br />
///     Hủy thanh toán, và hoàn tất điều mà việc áp hoặc hủy để lại ở CoreFinance. (VI)
/// </summary>
public interface IDebtPaymentCancellationService
{
    /// <summary>
    ///     Cancels a payment: its principal returns to the balance when it had been taken off, its transaction is kept and
    ///     unlocked. (EN)<br />
    ///     Hủy thanh toán: gốc trở lại dư nợ nếu đã bị trừ, giao dịch được giữ và mở khóa. (VI)
    /// </summary>
    Task<DebtPaymentResponse> CancelAsync(Guid debtId, Guid paymentId);

    /// <summary>
    ///     Runs the pending operation of the debt to its end when that is cancelling, settling or restoring. (EN)<br />
    ///     Chạy thao tác chờ của khoản tới khi xong nếu đó là hủy, tất toán hoặc khôi phục. (VI)
    /// </summary>
    Task FinishAsync(Guid debtId);
}
