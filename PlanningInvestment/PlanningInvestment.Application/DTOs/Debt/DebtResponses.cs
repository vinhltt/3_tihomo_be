using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.DTOs.Debt;

/// <summary>
///     One debt, in lists and in detail. (EN)<br />
///     Một khoản nợ, trong danh sách và trong chi tiết. (VI)
/// </summary>
public sealed class DebtResponse
{
    /// <summary>
    ///     Debt id (EN)<br />
    ///     Id khoản (VI)
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    ///     Debt name (EN)<br />
    ///     Tên khoản (VI)
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    ///     Description (EN)<br />
    ///     Mô tả (VI)
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    ///     Name of the other party (EN)<br />
    ///     Tên đối tác (VI)
    /// </summary>
    public string? Counterparty { get; set; }

    /// <summary>
    ///     Type of debt (EN)<br />
    ///     Loại khoản (VI)
    /// </summary>
    public DebtType DebtType { get; set; }

    /// <summary>
    ///     Who owes whom (EN)<br />
    ///     Ai nợ ai (VI)
    /// </summary>
    public DebtDirection Direction { get; set; }

    /// <summary>
    ///     Original amount (EN)<br />
    ///     Số gốc (VI)
    /// </summary>
    public decimal OriginalAmount { get; set; }

    /// <summary>
    ///     Balance when tracking started (EN)<br />
    ///     Dư nợ lúc bắt đầu theo dõi (VI)
    /// </summary>
    public decimal InitialBalance { get; set; }

    /// <summary>
    ///     Outstanding principal (EN)<br />
    ///     Dư nợ gốc (VI)
    /// </summary>
    public decimal CurrentBalance { get; set; }

    /// <summary>
    ///     Paid share of the original amount, in percent (EN)<br />
    ///     Phần đã trả trên số gốc, theo phần trăm (VI)
    /// </summary>
    public decimal Progress { get; set; }

    /// <summary>
    ///     Annual rate in percent (EN)<br />
    ///     Lãi suất năm theo phần trăm (VI)
    /// </summary>
    public decimal? InterestRate { get; set; }

    /// <summary>
    ///     Calendar day in UTC+7 on which the debt started (EN)<br />
    ///     Ngày bắt đầu khoản theo lịch UTC+7 (VI)
    /// </summary>
    public DateOnly StartDate { get; set; }

    /// <summary>
    ///     Notes (EN)<br />
    ///     Ghi chú (VI)
    /// </summary>
    public string? Notes { get; set; }

    /// <summary>
    ///     Lifecycle status (EN)<br />
    ///     Trạng thái vòng đời (VI)
    /// </summary>
    public DebtStatus Status { get; set; }

    /// <summary>
    ///     Whether the disbursement has no clear outcome yet (EN)<br />
    ///     Giải ngân chưa rõ kết quả hay không (VI)
    /// </summary>
    public bool IsProvisioning { get; set; }

    /// <summary>
    ///     How the current schedule was calculated (EN)<br />
    ///     Cách tính lịch hiện tại (VI)
    /// </summary>
    public DebtScheduleMethod? ScheduleMethod { get; set; }

    /// <summary>
    ///     Version of the current schedule; 0 when there is none (EN)<br />
    ///     Version của lịch hiện tại; 0 khi chưa có lịch (VI)
    /// </summary>
    public int ScheduleVersion { get; set; }

    /// <summary>
    ///     Disbursement transaction; hidden while the debt is being deleted (EN)<br />
    ///     Giao dịch giải ngân; ẩn khi khoản đang được xóa (VI)
    /// </summary>
    public Guid? DisbursementTransactionId { get; set; }

    /// <summary>
    ///     Where the disbursement transaction came from (EN)<br />
    ///     Nguồn gốc của giao dịch giải ngân (VI)
    /// </summary>
    public DebtDisbursementOrigin? DisbursementOrigin { get; set; }

    /// <summary>
    ///     Operation that still has to finish in CoreFinance (EN)<br />
    ///     Thao tác còn phải hoàn tất ở CoreFinance (VI)
    /// </summary>
    public DebtPendingOperation PendingOperation { get; set; }

    /// <summary>
    ///     Whether new labels still have to reach the installments (EN)<br />
    ///     Nhãn mới còn phải đẩy tới các kỳ hay không (VI)
    /// </summary>
    public bool LabelsSyncPending { get; set; }

    /// <summary>
    ///     Number of payments that are not cancelled (EN)<br />
    ///     Số thanh toán chưa hủy (VI)
    /// </summary>
    public int ActivePaymentCount { get; set; }

    /// <summary>
    ///     Whether a payment still has to be synced (EN)<br />
    ///     Còn thanh toán chờ đồng bộ hay không (VI)
    /// </summary>
    public bool HasPendingPayments { get; set; }

    /// <summary>
    ///     Creation time (EN)<br />
    ///     Thời điểm tạo (VI)
    /// </summary>
    public DateTime? CreatedAt { get; set; }

    /// <summary>
    ///     Last change time (EN)<br />
    ///     Thời điểm sửa gần nhất (VI)
    /// </summary>
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>
///     Outstanding principal of the active debts, never added across directions. (EN)<br />
///     Dư nợ gốc của các khoản đang hoạt động, không cộng lẫn hai chiều. (VI)
/// </summary>
public sealed class DebtTotalsResponse
{
    /// <summary>
    ///     What the owner owes (EN)<br />
    ///     Tổng mình nợ (VI)
    /// </summary>
    public decimal Borrowed { get; set; }

    /// <summary>
    ///     What others owe the owner (EN)<br />
    ///     Tổng được nợ (VI)
    /// </summary>
    public decimal Lent { get; set; }
}

/// <summary>
///     What deleting a debt does to its disbursement transaction. (EN)<br />
///     Việc xóa khoản làm gì với giao dịch giải ngân. (VI)
/// </summary>
public sealed class DebtDeletePreviewResponse
{
    /// <summary>
    ///     Disbursement transaction; null when there is none (EN)<br />
    ///     Giao dịch giải ngân; null khi không có (VI)
    /// </summary>
    public DebtDisbursementPreview? Disbursement { get; set; }
}

/// <summary>
///     Disbursement transaction that the owner confirms before deleting. (EN)<br />
///     Giao dịch giải ngân mà chủ sở hữu xác nhận trước khi xóa. (VI)
/// </summary>
public sealed class DebtDisbursementPreview
{
    /// <summary>
    ///     Calendar day in UTC+7 (EN)<br />
    ///     Ngày theo lịch UTC+7 (VI)
    /// </summary>
    public DateOnly Date { get; set; }

    /// <summary>
    ///     Account name (EN)<br />
    ///     Tên tài khoản (VI)
    /// </summary>
    public string? AccountName { get; set; }

    /// <summary>
    ///     Amount (EN)<br />
    ///     Số tiền (VI)
    /// </summary>
    public decimal Amount { get; set; }

    /// <summary>
    ///     True when the transaction is deleted with the debt, false when it is kept and unlocked (EN)<br />
    ///     True khi giao dịch bị xóa cùng khoản, false khi được giữ lại và mở khóa (VI)
    /// </summary>
    public bool WillBeDeleted { get; set; }
}
