namespace PlanningInvestment.Application.DTOs.DebtPayment;

/// <summary>
///     Fields shared by both ways of recording a payment. (EN)<br />
///     Các field dùng chung của hai cách ghi nhận thanh toán. (VI)
/// </summary>
public abstract class DebtPaymentRequest
{
    /// <summary>
    ///     Principal part (EN)<br />
    ///     Phần gốc (VI)
    /// </summary>
    public decimal? Principal { get; set; }

    /// <summary>
    ///     Interest part (EN)<br />
    ///     Phần lãi (VI)
    /// </summary>
    public decimal? Interest { get; set; }

    /// <summary>
    ///     Installment this payment settles; null for a payment outside the schedule (EN)<br />
    ///     Kỳ mà thanh toán này xử lý; null khi thanh toán ngoài lịch (VI)
    /// </summary>
    public Guid? InstallmentId { get; set; }

    /// <summary>
    ///     Key the client generates once per attempt; a repeat returns the payment that was recorded (EN)<br />
    ///     Khóa do client sinh một lần cho mỗi lần ghi nhận; gửi lặp trả lại thanh toán đã ghi (VI)
    /// </summary>
    public Guid? ClientIdempotencyKey { get; set; }
}

/// <summary>
///     Records a payment with a new transaction. (EN)<br />
///     Ghi nhận thanh toán bằng giao dịch mới. (VI)
/// </summary>
public sealed class DebtPaymentCreateRequest : DebtPaymentRequest
{
    /// <summary>
    ///     Account of the new transaction (EN)<br />
    ///     Tài khoản của giao dịch mới (VI)
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>
    ///     Calendar day of the payment in UTC+7 (EN)<br />
    ///     Ngày thanh toán theo lịch UTC+7 (VI)
    /// </summary>
    public DateOnly? PaymentDate { get; set; }
}

/// <summary>
///     Records a payment with an existing transaction. (EN)<br />
///     Ghi nhận thanh toán bằng giao dịch có sẵn. (VI)
/// </summary>
public sealed class DebtPaymentLinkRequest : DebtPaymentRequest
{
    /// <summary>
    ///     Existing transaction (EN)<br />
    ///     Giao dịch có sẵn (VI)
    /// </summary>
    public Guid? TransactionId { get; set; }

    /// <summary>
    ///     Whether the principal is already part of the initial balance, so that the balance does not change. There is no
    ///     default: only the person who links the transaction knows (EN)<br />
    ///     Gốc đã được tính trong dư nợ ban đầu hay chưa, nếu rồi thì dư nợ không đổi. Không có mặc định: chỉ người liên kết
    ///     giao dịch mới biết (VI)
    /// </summary>
    public bool? CountedInInitialBalance { get; set; }
}
