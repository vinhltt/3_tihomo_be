using CoreFinance.Domain.Enums;
using Shared.EntityFramework.DTOs;

namespace CoreFinance.Application.DTOs.Transaction;

/// <summary>
///     Represents a view model for transaction data. (EN)<br />
///     Đại diện cho view model dữ liệu giao dịch. (VI)
/// </summary>
public class TransactionViewModel : BaseViewModel<Guid>
{
    /// <summary>
    ///     The ID of the account associated with the transaction. (EN)<br />
    ///     ID của tài khoản liên quan đến giao dịch. (VI)
    /// </summary>
    public Guid AccountId { get; set; }

    /// <summary>
    ///     The ID of the user who performed the transaction (optional). (EN)<br />
    ///     ID của người dùng thực hiện giao dịch (tùy chọn). (VI)
    /// </summary>
    public Guid? UserId { get; set; }

    /// <summary>
    ///     The date and time of the transaction. (EN)<br />
    ///     Ngày và giờ thực hiện giao dịch. (VI)
    /// </summary>
    public DateTime TransactionDate { get; set; }

    /// <summary>
    ///     The revenue amount of the transaction. (EN)<br />
    ///     Số tiền thu vào của giao dịch. (VI)
    /// </summary>
    public decimal RevenueAmount { get; set; }

    /// <summary>
    ///     The spent amount of the transaction. (EN)<br />
    ///     Số tiền chi ra của giao dịch. (VI)
    /// </summary>
    public decimal SpentAmount { get; set; }

    /// <summary>
    ///     A description of the transaction (optional). (EN)<br />
    ///     Mô tả về giao dịch (tùy chọn). (VI)
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    ///     The balance of the account after the transaction; null until computed. (EN)<br />
    ///     Số dư tài khoản sau giao dịch; null là chưa tính. (VI)
    /// </summary>
    public decimal? Balance { get; set; }

    /// <summary>
    ///     The provisional balance calculated by the user or the client (optional). (EN)<br />
    ///     Số dư tạm do người dùng hoặc client tự tính (tùy chọn). (VI)
    /// </summary>
    public decimal? BalanceManual { get; set; }

    /// <summary>
    ///     The balance on the bank statement (optional). (EN)<br />
    ///     Số dư trên sao kê ngân hàng (tùy chọn). (VI)
    /// </summary>
    public decimal? BalanceBank { get; set; }

    /// <summary>
    ///     The available credit limit after the transaction for credit card accounts (optional). (EN)<br />
    ///     Hạn mức tín dụng khả dụng sau giao dịch cho tài khoản thẻ tín dụng (tùy chọn). (VI)
    /// </summary>
    public decimal? AvailableLimit { get; set; }

    /// <summary>
    ///     The provisional available limit calculated by the user or the client (optional). (EN)<br />
    ///     Hạn mức khả dụng tạm do người dùng hoặc client tự tính (tùy chọn). (VI)
    /// </summary>
    public decimal? AvailableLimitManual { get; set; }

    /// <summary>
    ///     The available limit the bank reports after the transaction (optional). (EN)<br />
    ///     Hạn mức khả dụng ngân hàng báo sau giao dịch (tùy chọn). (VI)
    /// </summary>
    public decimal? AvailableLimitBank { get; set; }

    /// <summary>
    ///     The available credit limit before the transaction for comparison (optional). (EN)<br />
    ///     Hạn mức tín dụng khả dụng trước giao dịch để so sánh (tùy chọn). (VI)
    /// </summary>
    public decimal? AvailableLimitCompare { get; set; }

    /// <summary>
    ///     The transaction code (optional). (EN)<br />
    ///     Mã giao dịch (tùy chọn). (VI)
    /// </summary>
    public string? TransactionCode { get; set; }

    /// <summary>
    ///     Indicates if the transaction was synced from Misa (optional). (EN)<br />
    ///     Cho biết giao dịch có được đồng bộ từ Misa hay không (tùy chọn). (VI)
    /// </summary>
    public bool SyncMisa { get; set; }

    /// <summary>
    ///     Indicates if the transaction was synced from SMS (optional). (EN)<br />
    ///     Cho biết giao dịch có được đồng bộ từ SMS hay không (tùy chọn). (VI)
    /// </summary>
    public bool SyncSms { get; set; }

    /// <summary>
    ///     Indicates if the transaction is related to Vietnam Dong currency (optional). (EN)<br />
    ///     Cho biết giao dịch có liên quan đến tiền tệ Việt Nam Đồng hay không (tùy chọn). (VI)
    /// </summary>
    public bool Vn { get; set; }

    /// <summary>
    ///     A summary of the transaction category (optional). (EN)<br />
    ///     Tóm tắt danh mục giao dịch (tùy chọn). (VI)
    /// </summary>
    public string? CategorySummary { get; set; }

    /// <summary>
    ///     Additional notes about the transaction (optional). (EN)<br />
    ///     Ghi chú bổ sung về giao dịch (tùy chọn). (VI)
    /// </summary>
    public string? Note { get; set; }

    /// <summary>
    ///     The source from which the transaction was imported (optional). (EN)<br />
    ///     Nguồn mà giao dịch được import từ đó (tùy chọn). (VI)
    /// </summary>
    public string? ImportFrom { get; set; }

    /// <summary>
    ///     The amount by which the credit limit was increased (optional). (EN)<br />
    ///     Số tiền hạn mức tín dụng được tăng thêm (tùy chọn). (VI)
    /// </summary>
    public decimal? IncreaseCreditLimit { get; set; }

    /// <summary>
    ///     The percentage of the credit limit used (optional). (EN)<br />
    ///     Tỷ lệ phần trăm hạn mức tín dụng đã sử dụng (tùy chọn). (VI)
    /// </summary>
    public decimal? UsedPercent { get; set; }

    /// <summary>
    ///     The type of transaction category. (EN)<br />
    ///     Loại danh mục giao dịch. (VI)
    /// </summary>
    public CategoryType CategoryType { get; set; }

    /// <summary>
    ///     The transaction group (optional). (EN)<br />
    ///     Nhóm giao dịch (tùy chọn). (VI)
    /// </summary>
    public string? Group { get; set; }

    /// <summary>
    ///     Sequence number for ordering transactions, supports fractional values for inserting between existing records (EN)<br />
    ///     Số thứ tự để sắp xếp giao dịch, hỗ trợ giá trị phân số để chèn giữa các bản ghi hiện có (VI)
    /// </summary>
    public double? No { get; set; }

    /// <summary>
    ///     The ID of the related debt; null for an ordinary transaction. (EN)<br />
    ///     ID của khoản nợ liên quan; null với giao dịch thường. (VI)
    /// </summary>
    public Guid? DebtId { get; set; }

    /// <summary>
    ///     The ID of the payment or debt holding the transaction; not null means the transaction is locked. (EN)<br />
    ///     ID của thanh toán hoặc khoản nợ đang giữ giao dịch; khác null nghĩa là giao dịch đang bị khóa. (VI)
    /// </summary>
    public Guid? DebtLinkId { get; set; }

    /// <summary>
    ///     What the debt link represents: payment or disbursement (optional). (EN)<br />
    ///     Ý nghĩa của liên kết nợ: thanh toán hoặc giải ngân (tùy chọn). (VI)
    /// </summary>
    public DebtLinkKind? DebtLinkKind { get; set; }

    /// <summary>
    ///     The reference set only when the system created the transaction for a debt (optional). (EN)<br />
    ///     Tham chiếu chỉ có khi hệ thống tạo giao dịch cho khoản nợ (tùy chọn). (VI)
    /// </summary>
    public Guid? DebtCreationRef { get; set; }

    /// <summary>
    ///     Indicates if the debt link is locked permanently; null when the transaction has no related debt. (EN)<br />
    ///     Cho biết liên kết nợ có bị khóa vĩnh viễn hay không; null khi giao dịch không có khoản nợ liên quan. (VI)
    /// </summary>
    public bool? DebtLinkPermanent { get; set; }

    /// <summary>
    ///     Indicates if the transaction is in the locked region of its account. (EN)<br />
    ///     Cho biết giao dịch có nằm trong đoạn đã khóa của account hay không. (VI)
    /// </summary>
    public bool IsBalanceLocked { get; set; }

    /// <summary>
    ///     The version of the row, sent back unchanged to lock to this transaction. (EN)<br />
    ///     Phiên bản của dòng, gửi lại nguyên văn để khóa tới giao dịch này. (VI)
    /// </summary>
    public string Version { get; set; } = string.Empty;
}