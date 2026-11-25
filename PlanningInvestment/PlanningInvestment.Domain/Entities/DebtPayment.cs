using System.ComponentModel.DataAnnotations.Schema;
using PlanningInvestment.Domain.Enums;
using Shared.EntityFramework.BaseEfModels;

namespace PlanningInvestment.Domain.Entities;

/// <summary>
///     Represents one payment of a debt. Its id is the external reference sent to CoreFinance. (EN)<br />
///     Biểu thị một thanh toán của khoản nợ. Id của nó là tham chiếu ngoài gửi sang CoreFinance. (VI)
/// </summary>
public class DebtPayment : UserOwnedEntity<Guid>
{
    /// <summary>
    ///     Debt this payment belongs to (EN)<br />
    ///     Khoản nợ của thanh toán (VI)
    /// </summary>
    public Guid DebtId { get; set; }

    /// <summary>
    ///     Principal part (EN)<br />
    ///     Phần gốc (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal Principal { get; set; }

    /// <summary>
    ///     Interest part (EN)<br />
    ///     Phần lãi (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal Interest { get; set; }

    /// <summary>
    ///     Calendar day of the payment in UTC+7; null until CoreFinance returns the day of a linked transaction (EN)<br />
    ///     Ngày thanh toán theo lịch UTC+7; null cho tới khi CoreFinance trả ngày của giao dịch liên kết (VI)
    /// </summary>
    public DateOnly? PaymentDate { get; set; }

    /// <summary>
    ///     Payment status (EN)<br />
    ///     Trạng thái thanh toán (VI)
    /// </summary>
    public DebtPaymentStatus Status { get; set; }

    /// <summary>
    ///     Whether the principal was already part of the initial balance; fixed when the row is inserted (EN)<br />
    ///     Gốc đã được tính trong dư nợ ban đầu hay chưa; cố định từ lúc insert (VI)
    /// </summary>
    public bool CountedInInitialBalance { get; set; }

    /// <summary>
    ///     CoreFinance transaction (EN)<br />
    ///     Giao dịch ở CoreFinance (VI)
    /// </summary>
    public Guid? TransactionId { get; set; }

    /// <summary>
    ///     CoreFinance installment (EN)<br />
    ///     Kỳ ở CoreFinance (VI)
    /// </summary>
    public Guid? ExpectedTransactionId { get; set; }

    /// <summary>
    ///     Account chosen for a new transaction (EN)<br />
    ///     Tài khoản được chọn cho giao dịch tạo mới (VI)
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>
    ///     Key the client generates once per attempt (EN)<br />
    ///     Khóa do client sinh một lần cho mỗi lần ghi nhận (VI)
    /// </summary>
    public Guid ClientIdempotencyKey { get; set; }

    /// <summary>
    ///     Operation that still has to finish for this payment (EN)<br />
    ///     Thao tác còn phải hoàn tất cho thanh toán này (VI)
    /// </summary>
    public DebtPendingOperation? PendingOperation { get; set; }

    /// <summary>
    ///     Status the payment had before its cancellation started (EN)<br />
    ///     Trạng thái của thanh toán trước khi bắt đầu hủy (VI)
    /// </summary>
    public DebtPaymentStatus? CancelledFromStatus { get; set; }
}
