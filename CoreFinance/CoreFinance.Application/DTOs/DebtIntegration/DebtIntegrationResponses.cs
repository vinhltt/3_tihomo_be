using CoreFinance.Application.Enums;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Enums;

namespace CoreFinance.Application.DTOs.DebtIntegration;

/// <summary>
///     (EN) Result of a debt integration call. A failed result guarantees that nothing was written, except
///     PersistenceError, whose outcome is unknown to the caller.<br />
///     (VI) Kết quả của lời gọi tích hợp nợ. Kết quả thất bại bảo đảm không có gì được ghi, trừ PersistenceError là kết
///     quả caller không biết chắc.
/// </summary>
/// <typeparam name="T">(EN) Data of a successful call.<br />(VI) Dữ liệu của lời gọi thành công.</typeparam>
public sealed record DebtIntegrationResult<T>
{
    /// <summary>
    ///     (EN) The committed success or the classified failure.<br />
    ///     (VI) Thành công đã commit hoặc lỗi đã phân loại.
    /// </summary>
    public ExpectedTransactionActionOutcome Outcome { get; init; }
    /// <summary>
    ///     (EN) Stable machine-readable code.<br />
    ///     (VI) Mã ổn định để máy xử lý.
    /// </summary>
    public string Code { get; init; } = CoreFinanceErrorCodes.Success;
    /// <summary>
    ///     (EN) Failure text for the user; empty on success.<br />
    ///     (VI) Nội dung lỗi cho người dùng; rỗng khi thành công.
    /// </summary>
    public string Message { get; init; } = string.Empty;
    /// <summary>
    ///     (EN) Data of a successful call.<br />
    ///     (VI) Dữ liệu của lời gọi thành công.
    /// </summary>
    public T? Data { get; init; }

    /// <summary>
    ///     (EN) Builds a successful result.<br />
    ///     (VI) Tạo kết quả thành công.
    /// </summary>
    /// <param name="data">(EN) The data to return.<br />(VI) Dữ liệu trả về.</param>
    /// <returns>(EN) The successful result.<br />(VI) Kết quả thành công.</returns>
    public static DebtIntegrationResult<T> Success(T data) => new() { Data = data };

    /// <summary>
    ///     (EN) Builds a failed result.<br />
    ///     (VI) Tạo kết quả thất bại.
    /// </summary>
    /// <param name="outcome">(EN) The failure class.<br />(VI) Loại lỗi.</param>
    /// <param name="code">(EN) The stable code.<br />(VI) Mã ổn định.</param>
    /// <param name="message">(EN) The text for the user.<br />(VI) Nội dung cho người dùng.</param>
    /// <returns>(EN) The failed result.<br />(VI) Kết quả thất bại.</returns>
    public static DebtIntegrationResult<T> Failure(ExpectedTransactionActionOutcome outcome, string code,
        string message) => new() { Outcome = outcome, Code = code, Message = message };
}

/// <summary>
///     (EN) The transaction that stands for a recorded payment.<br />
///     (VI) Giao dịch đại diện cho một thanh toán đã ghi nhận.
/// </summary>
public sealed class DebtPaymentRecordResponse
{
    /// <summary>
    ///     (EN) The created or linked transaction.<br />
    ///     (VI) Giao dịch được tạo hoặc liên kết.
    /// </summary>
    public Guid TransactionId { get; set; }

    /// <summary>
    ///     (EN) Account of the transaction.<br />
    ///     (VI) Tài khoản của giao dịch.
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>
    ///     (EN) UTC+7 calendar day (yyyy-MM-dd) of the transaction.<br />
    ///     (VI) Ngày lịch UTC+7 (yyyy-MM-dd) của giao dịch.
    /// </summary>
    public string PaymentDate { get; set; } = string.Empty;

    /// <summary>
    ///     (EN) Amount of the transaction.<br />
    ///     (VI) Số tiền của giao dịch.
    /// </summary>
    public decimal Amount { get; set; }

    /// <summary>
    ///     (EN) Installment of the debt that the transaction confirms, if any.<br />
    ///     (VI) Kỳ của khoản nợ được giao dịch xác nhận, nếu có.
    /// </summary>
    public Guid? InstallmentId { get; set; }
}

/// <summary>
///     (EN) The transaction that stands for the disbursement of a debt.<br />
///     (VI) Giao dịch đại diện cho giải ngân của khoản nợ.
/// </summary>
public sealed class DebtDisbursementResponse
{
    /// <summary>
    ///     (EN) The created or linked transaction.<br />
    ///     (VI) Giao dịch được tạo hoặc liên kết.
    /// </summary>
    public Guid TransactionId { get; set; }

    /// <summary>
    ///     (EN) Account of the transaction.<br />
    ///     (VI) Tài khoản của giao dịch.
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>
    ///     (EN) Name of the account while the owner still has it.<br />
    ///     (VI) Tên tài khoản khi owner còn tài khoản đó.
    /// </summary>
    public string? AccountName { get; set; }

    /// <summary>
    ///     (EN) UTC+7 calendar day (yyyy-MM-dd) of the transaction.<br />
    ///     (VI) Ngày lịch UTC+7 (yyyy-MM-dd) của giao dịch.
    /// </summary>
    public string Date { get; set; } = string.Empty;

    /// <summary>
    ///     (EN) Amount of the transaction.<br />
    ///     (VI) Số tiền của giao dịch.
    /// </summary>
    public decimal Amount { get; set; }

    /// <summary>
    ///     (EN) created when the system made the transaction for this debt, linked otherwise.<br />
    ///     (VI) created khi hệ thống tạo giao dịch cho chính khoản nợ, ngược lại là linked.
    /// </summary>
    public string Origin { get; set; } = string.Empty;
}

/// <summary>
///     (EN) One installment of a debt as stored.<br />
///     (VI) Một kỳ của khoản nợ theo dữ liệu đang lưu.
/// </summary>
public sealed class DebtInstallmentResponse
{
    /// <summary>
    ///     (EN) Installment identifier.<br />
    ///     (VI) Định danh kỳ.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    ///     (EN) Schedule version that created the installment.<br />
    ///     (VI) Version lịch đã tạo ra kỳ.
    /// </summary>
    public int ScheduleVersion { get; set; }

    /// <summary>
    ///     (EN) Number of the installment.<br />
    ///     (VI) Số thứ tự kỳ.
    /// </summary>
    public int InstallmentNo { get; set; }

    /// <summary>
    ///     (EN) UTC+7 due day (yyyy-MM-dd).<br />
    ///     (VI) Ngày hạn UTC+7 (yyyy-MM-dd).
    /// </summary>
    public string DueDate { get; set; } = string.Empty;

    /// <summary>
    ///     (EN) Current principal part.<br />
    ///     (VI) Phần gốc hiện tại.
    /// </summary>
    public decimal Principal { get; set; }

    /// <summary>
    ///     (EN) Current interest part.<br />
    ///     (VI) Phần lãi hiện tại.
    /// </summary>
    public decimal Interest { get; set; }

    /// <summary>
    ///     (EN) Current expected total.<br />
    ///     (VI) Tổng dự kiến hiện tại.
    /// </summary>
    public decimal Amount { get; set; }

    /// <summary>
    ///     (EN) Principal before the first adjustment; null when never adjusted.<br />
    ///     (VI) Phần gốc trước lần chỉnh đầu; null khi chưa từng chỉnh.
    /// </summary>
    public decimal? OriginalPrincipal { get; set; }

    /// <summary>
    ///     (EN) Interest before the first adjustment; null when never adjusted.<br />
    ///     (VI) Phần lãi trước lần chỉnh đầu; null khi chưa từng chỉnh.
    /// </summary>
    public decimal? OriginalInterest { get; set; }

    /// <summary>
    ///     (EN) Whether the installment was adjusted.<br />
    ///     (VI) Kỳ đã được chỉnh hay chưa.
    /// </summary>
    public bool IsAdjusted { get; set; }

    /// <summary>
    ///     (EN) Reason of the last adjustment.<br />
    ///     (VI) Lý do của lần chỉnh gần nhất.
    /// </summary>
    public string? AdjustmentReason { get; set; }

    /// <summary>
    ///     (EN) Persisted lifecycle status.<br />
    ///     (VI) Trạng thái vòng đời đang lưu.
    /// </summary>
    public ExpectedTransactionStatus Status { get; set; }

    /// <summary>
    ///     (EN) Whether settling the debt cancelled the installment.<br />
    ///     (VI) Kỳ có bị hủy do tất toán khoản nợ hay không.
    /// </summary>
    public bool CancelledBySettlement { get; set; }

    /// <summary>
    ///     (EN) Transaction that confirms the installment.<br />
    ///     (VI) Giao dịch xác nhận kỳ.
    /// </summary>
    public Guid? ActualTransactionId { get; set; }
}

/// <summary>
///     (EN) The installments of one schedule version.<br />
///     (VI) Các kỳ của một version lịch.
/// </summary>
public sealed class DebtScheduleResponse
{
    /// <summary>
    ///     (EN) Schedule version.<br />
    ///     (VI) Version lịch.
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    ///     (EN) Installments in number order; empty for an empty schedule.<br />
    ///     (VI) Các kỳ theo số thứ tự; rỗng với lịch rỗng.
    /// </summary>
    public IReadOnlyList<DebtInstallmentResponse> Installments { get; set; } = [];
}
