using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.DTOs.DebtPayment;

/// <summary>
///     One payment of a debt. (EN)<br />
///     Một thanh toán của khoản nợ. (VI)
/// </summary>
public sealed class DebtPaymentResponse
{
    /// <summary>
    ///     Payment id (EN)<br />
    ///     Id thanh toán (VI)
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    ///     Principal part (EN)<br />
    ///     Phần gốc (VI)
    /// </summary>
    public decimal Principal { get; set; }

    /// <summary>
    ///     Interest part (EN)<br />
    ///     Phần lãi (VI)
    /// </summary>
    public decimal Interest { get; set; }

    /// <summary>
    ///     Calendar day in UTC+7; null until CoreFinance returns the day of a linked transaction (EN)<br />
    ///     Ngày theo lịch UTC+7; null cho tới khi CoreFinance trả ngày của giao dịch liên kết (VI)
    /// </summary>
    public DateOnly? PaymentDate { get; set; }

    /// <summary>
    ///     Payment status (EN)<br />
    ///     Trạng thái thanh toán (VI)
    /// </summary>
    public DebtPaymentStatus Status { get; set; }

    /// <summary>
    ///     Whether the principal was already part of the initial balance (EN)<br />
    ///     Gốc đã được tính trong dư nợ ban đầu hay chưa (VI)
    /// </summary>
    public bool CountedInInitialBalance { get; set; }

    /// <summary>
    ///     Transaction (EN)<br />
    ///     Giao dịch (VI)
    /// </summary>
    public Guid? TransactionId { get; set; }

    /// <summary>
    ///     Installment (EN)<br />
    ///     Kỳ (VI)
    /// </summary>
    public Guid? InstallmentId { get; set; }

    /// <summary>
    ///     Account chosen for a new transaction (EN)<br />
    ///     Tài khoản được chọn cho giao dịch mới (VI)
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>
    ///     Operation that still has to finish for this payment (EN)<br />
    ///     Thao tác còn phải hoàn tất cho thanh toán này (VI)
    /// </summary>
    public DebtPendingOperation? PendingOperation { get; set; }

    /// <summary>
    ///     Creation time (EN)<br />
    ///     Thời điểm tạo (VI)
    /// </summary>
    public DateTime? CreatedAt { get; set; }

    /// <summary>
    ///     Builds the answer for a stored payment. (EN)<br />
    ///     Dựng câu trả lời cho thanh toán đang lưu. (VI)
    /// </summary>
    public static DebtPaymentResponse From(Domain.Entities.DebtPayment payment) => new()
    {
        Id = payment.Id,
        Principal = payment.Principal,
        Interest = payment.Interest,
        PaymentDate = payment.PaymentDate,
        Status = payment.Status,
        CountedInInitialBalance = payment.CountedInInitialBalance,
        TransactionId = payment.TransactionId,
        InstallmentId = payment.ExpectedTransactionId,
        AccountId = payment.AccountId,
        PendingOperation = payment.PendingOperation,
        CreatedAt = payment.CreatedAt
    };
}
