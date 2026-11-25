using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using PlanningInvestment.Domain.Enums;
using Shared.EntityFramework.BaseEfModels;

namespace PlanningInvestment.Domain.Entities;

/// <summary>
///     Represents a debt entity for debt management. (EN)<br />
///     Đại diện cho thực thể khoản nợ để quản lý nợ. (VI)
/// </summary>
public class Debt : UserOwnedEntity<Guid>
{
    /// <summary>
    ///     Debt name for identification (EN)<br />
    ///     Tên khoản nợ để nhận biết (VI)
    /// </summary>
    [Required]
    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    ///     Description of the debt (EN)<br />
    ///     Mô tả về khoản nợ (VI)
    /// </summary>
    [MaxLength(500)]
    public string? Description { get; set; }

    /// <summary>
    ///     Type of debt (EN)<br />
    ///     Loại khoản nợ (VI)
    /// </summary>
    [Required]
    public DebtType DebtType { get; set; }

    /// <summary>
    ///     Who owes whom; never changes after the debt is created (EN)<br />
    ///     Ai nợ ai; không đổi sau khi tạo khoản (VI)
    /// </summary>
    public DebtDirection Direction { get; set; }

    /// <summary>
    ///     Original debt amount (EN)<br />
    ///     Số tiền nợ ban đầu (VI)
    /// </summary>
    [Required]
    [Column(TypeName = "decimal(18,2)")]
    [Range(0.01, double.MaxValue, ErrorMessage = "Original amount must be greater than 0")]
    public decimal OriginalAmount { get; set; }

    /// <summary>
    ///     Balance when the debt was created here (EN)<br />
    ///     Dư nợ khi khoản được tạo trong hệ thống (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal InitialBalance { get; set; }

    /// <summary>
    ///     Current remaining balance (EN)<br />
    ///     Số dư còn lại hiện tại (VI)
    /// </summary>
    [Required]
    [Column(TypeName = "decimal(18,2)")]
    [Range(0, double.MaxValue, ErrorMessage = "Current balance must be greater than or equal to 0")]
    public decimal CurrentBalance { get; set; }

    /// <summary>
    ///     Interest rate (annual percentage) (EN)<br />
    ///     Lãi suất (phần trăm hàng năm) (VI)
    /// </summary>
    [Column(TypeName = "decimal(5,2)")]
    [Range(0, 100, ErrorMessage = "Interest rate must be between 0 and 100")]
    public decimal? InterestRate { get; set; }

    /// <summary>
    ///     Calendar day in UTC+7 on which the debt started (EN)<br />
    ///     Ngày bắt đầu khoản theo lịch UTC+7 (VI)
    /// </summary>
    public DateOnly StartDate { get; set; }

    /// <summary>
    ///     Minimum monthly payment (EN)<br />
    ///     Khoản thanh toán tối thiểu hàng tháng (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    [Range(0, double.MaxValue, ErrorMessage = "Minimum payment must be greater than or equal to 0")]
    public decimal? MinimumPayment { get; set; }

    /// <summary>
    ///     Due date for monthly payment (EN)<br />
    ///     Ngày đáo hạn thanh toán hàng tháng (VI)
    /// </summary>
    public DateTime? DueDate { get; set; }

    /// <summary>
    ///     Name of the other party, the lender or the borrower (EN)<br />
    ///     Tên đối tác, là bên cho vay hoặc bên vay (VI)
    /// </summary>
    [MaxLength(200)]
    public string? Counterparty { get; set; }

    /// <summary>
    ///     Account number or reference (EN)<br />
    ///     Số tài khoản hoặc tham chiếu (VI)
    /// </summary>
    [MaxLength(100)]
    public string? AccountNumber { get; set; }

    /// <summary>
    ///     Target payoff date (EN)<br />
    ///     Ngày mục tiêu trả hết nợ (VI)
    /// </summary>
    public DateTime? TargetPayoffDate { get; set; }

    /// <summary>
    ///     Whether the debt is active (EN)<br />
    ///     Khoản nợ có đang hoạt động hay không (VI)
    /// </summary>
    [Required]
    public bool IsActive { get; set; } = true;

    /// <summary>
    ///     Lifecycle status; change it through <see cref="MoveTo" /> (EN)<br />
    ///     Trạng thái vòng đời; đổi qua <see cref="MoveTo" /> (VI)
    /// </summary>
    public DebtStatus Status { get; set; } = DebtStatus.Active;

    /// <summary>
    ///     How the current schedule was calculated; null when there is none (EN)<br />
    ///     Cách tính lịch hiện tại; null khi chưa có lịch (VI)
    /// </summary>
    public DebtScheduleMethod? ScheduleMethod { get; set; }

    /// <summary>
    ///     Version of the current schedule; 0 when there is none (EN)<br />
    ///     Version của lịch hiện tại; 0 khi chưa có lịch (VI)
    /// </summary>
    public int ScheduleVersion { get; set; }

    /// <summary>
    ///     CoreFinance transaction that disbursed the debt (EN)<br />
    ///     Giao dịch giải ngân ở CoreFinance (VI)
    /// </summary>
    public Guid? DisbursementTransactionId { get; set; }

    /// <summary>
    ///     Where the disbursement transaction came from (EN)<br />
    ///     Nguồn gốc của giao dịch giải ngân (VI)
    /// </summary>
    public DebtDisbursementOrigin? DisbursementOrigin { get; set; }

    /// <summary>
    ///     The one operation that still has to finish in CoreFinance (EN)<br />
    ///     Thao tác duy nhất còn phải hoàn tất ở CoreFinance (VI)
    /// </summary>
    public DebtPendingOperation PendingOperation { get; set; }

    /// <summary>
    ///     Whether new labels still have to reach the installments (EN)<br />
    ///     Nhãn mới còn phải đẩy tới các kỳ hay không (VI)
    /// </summary>
    public bool LabelsSyncPending { get; set; }

    /// <summary>
    ///     Body of the schedule call that is sent again while the pending operation is scheduling (EN)<br />
    ///     Body của lời gọi ghi lịch, được gửi lại khi thao tác chờ là ghi lịch (VI)
    /// </summary>
    [Column(TypeName = "jsonb")]
    public string? PendingScheduleRequest { get; set; }

    /// <summary>
    ///     Body of the disbursement call that is sent again while the debt is provisioning (EN)<br />
    ///     Body của lời gọi giải ngân, được gửi lại khi khoản đang hoàn tất (VI)
    /// </summary>
    [Column(TypeName = "jsonb")]
    public string? PendingDisbursementRequest { get; set; }

    /// <summary>
    ///     Additional notes (EN)<br />
    ///     Ghi chú bổ sung (VI)
    /// </summary>
    [MaxLength(1000)]
    public string? Notes { get; set; }

    /// <summary>
    ///     Calculated property: Amount paid so far (EN)<br />
    ///     Thuộc tính tính toán: Số tiền đã trả (VI)
    /// </summary>
    [NotMapped]
    public decimal AmountPaid => OriginalAmount - CurrentBalance;

    /// <summary>
    ///     Calculated property: Payment progress percentage (EN)<br />
    ///     Thuộc tính tính toán: Phần trăm tiến độ thanh toán (VI)
    /// </summary>
    [NotMapped]
    public decimal PaymentProgress => OriginalAmount > 0 ? AmountPaid / OriginalAmount * 100 : 0;

    /// <summary>
    ///     Calculated property: Whether debt is fully paid (EN)<br />
    ///     Thuộc tính tính toán: Khoản nợ đã được trả hết chưa (VI)
    /// </summary>
    [NotMapped]
    public bool IsFullyPaid => CurrentBalance <= 0;

    /// <summary>
    ///     Changes the status and keeps <see cref="IsActive" /> in step with it. (EN)<br />
    ///     Đổi trạng thái và giữ <see cref="IsActive" /> khớp theo. (VI)
    /// </summary>
    public void MoveTo(DebtStatus status)
    {
        Status = status;
        IsActive = status != DebtStatus.Closed;
    }
}