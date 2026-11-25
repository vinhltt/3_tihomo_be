using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.DTOs.Debt;

/// <summary>
///     Fields shared by creating and editing a debt. (EN)<br />
///     Các field dùng chung khi tạo và sửa khoản nợ. (VI)
/// </summary>
public abstract class DebtDescriptionRequest
{
    /// <summary>
    ///     Debt name (EN)<br />
    ///     Tên khoản (VI)
    /// </summary>
    public string? Name { get; set; }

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
    public DebtType? DebtType { get; set; }

    /// <summary>
    ///     Annual rate in percent (EN)<br />
    ///     Lãi suất năm theo phần trăm (VI)
    /// </summary>
    public decimal? InterestRate { get; set; }

    /// <summary>
    ///     Original amount; when editing, null keeps the stored value (EN)<br />
    ///     Số gốc; khi sửa, null giữ giá trị đang lưu (VI)
    /// </summary>
    public decimal? OriginalAmount { get; set; }

    /// <summary>
    ///     Balance when tracking starts. When creating, null means the original amount; when editing, null keeps the stored
    ///     value (EN)<br />
    ///     Dư nợ lúc bắt đầu theo dõi. Khi tạo, null nghĩa là bằng số gốc; khi sửa, null giữ giá trị đang lưu (VI)
    /// </summary>
    public decimal? InitialBalance { get; set; }

    /// <summary>
    ///     Notes (EN)<br />
    ///     Ghi chú (VI)
    /// </summary>
    public string? Notes { get; set; }
}

/// <summary>
///     Creates a debt. (EN)<br />
///     Tạo khoản nợ. (VI)
/// </summary>
public sealed class DebtCreateRequest : DebtDescriptionRequest
{
    /// <summary>
    ///     Who owes whom (EN)<br />
    ///     Ai nợ ai (VI)
    /// </summary>
    public DebtDirection? Direction { get; set; }

    /// <summary>
    ///     Calendar day in UTC+7 on which the debt started (EN)<br />
    ///     Ngày bắt đầu khoản theo lịch UTC+7 (VI)
    /// </summary>
    public DateOnly? StartDate { get; set; }

    /// <summary>
    ///     Disbursement to record together with the debt; null records none (EN)<br />
    ///     Giải ngân cần ghi nhận cùng khoản; null là không ghi nhận (VI)
    /// </summary>
    public DebtDisbursementInput? Disbursement { get; set; }
}

/// <summary>
///     Disbursement of the original amount. (EN)<br />
///     Giải ngân bằng số gốc. (VI)
/// </summary>
public sealed class DebtDisbursementInput
{
    /// <summary>
    ///     <c>create</c> for a new transaction, <c>link</c> for an existing one (EN)<br />
    ///     <c>create</c> cho giao dịch mới, <c>link</c> cho giao dịch có sẵn (VI)
    /// </summary>
    public string? Mode { get; set; }

    /// <summary>
    ///     Account of a new transaction (EN)<br />
    ///     Tài khoản của giao dịch mới (VI)
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>
    ///     Calendar day in UTC+7 of a new transaction; null means the start date of the debt (EN)<br />
    ///     Ngày theo lịch UTC+7 của giao dịch mới; null là ngày bắt đầu của khoản (VI)
    /// </summary>
    public DateOnly? Date { get; set; }

    /// <summary>
    ///     Existing transaction to link (EN)<br />
    ///     Giao dịch có sẵn cần liên kết (VI)
    /// </summary>
    public Guid? TransactionId { get; set; }
}

/// <summary>
///     Edits a debt. The direction, balance, status and everything else are not part of the request. (EN)<br />
///     Sửa khoản nợ. Chiều, dư nợ, trạng thái và các field khác không nằm trong yêu cầu. (VI)
/// </summary>
public sealed class DebtUpdateRequest : DebtDescriptionRequest;
