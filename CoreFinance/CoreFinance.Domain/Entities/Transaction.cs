using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using CoreFinance.Domain.Enums;
using Shared.EntityFramework.BaseEfModels;

namespace CoreFinance.Domain.Entities;

public class Transaction : UserOwnedEntity<Guid>
{
    /// <summary>
    ///     Foreign key linking to account (EN)
    ///     Khóa ngoại liên kết với tài khoản (VI)
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>
    ///     Transaction date and time (EN)
    ///     Ngày và giờ giao dịch (VI)
    /// </summary>
    [Required]
    public DateTime TransactionDate { get; set; }

    /// <summary>
    ///     Revenue amount (EN)
    ///     Số tiền thu vào (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    [Range(0, double.MaxValue, ErrorMessage = "Revenue amount must be non-negative")]
    public decimal RevenueAmount { get; set; }

    /// <summary>
    ///     Spent amount (EN)
    ///     Số tiền chi ra (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    [Range(0, double.MaxValue, ErrorMessage = "Spent amount must be non-negative")]
    public decimal SpentAmount { get; set; }

    /// <summary>
    ///     Transaction description (EN)
    ///     Mô tả giao dịch (VI)
    /// </summary>
    [MaxLength(500)]
    public string? Description { get; set; }

    /// <summary>
    ///     Balance after transaction, written only by the system; null until computed (EN)<br />
    ///     Số dư sau giao dịch, chỉ hệ thống ghi; null là chưa tính (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? Balance { get; set; }

    /// <summary>
    ///     Provisional balance calculated by the user or the client (EN)<br />
    ///     Số dư tạm do người dùng hoặc client tự tính (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? BalanceManual { get; set; }

    /// <summary>
    ///     Balance on the bank statement (EN)<br />
    ///     Số dư trên sao kê ngân hàng (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? BalanceBank { get; set; }

    /// <summary>
    ///     Balance compared to app notification (EN)<br />
    ///     Số dư so với thông báo giao dịch trên app (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? BalanceCompare { get; set; }

    /// <summary>
    ///     Available limit after the transaction, computed by the system for a credit card; on other account types it is
    ///     the value sent by the client, which the system neither computes nor checks (EN)<br />
    ///     Hạn mức khả dụng sau giao dịch, với thẻ tín dụng do hệ thống tính; với loại account khác là số client gửi, hệ
    ///     thống không tính và không kiểm (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? AvailableLimit { get; set; }

    /// <summary>
    ///     Provisional available limit calculated by the user or the client (credit card only) (EN)<br />
    ///     Hạn mức khả dụng tạm do người dùng hoặc client tự tính (chỉ áp dụng cho thẻ tín dụng) (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? AvailableLimitManual { get; set; }

    /// <summary>
    ///     Available limit reported by the bank after the transaction (credit card only) (EN)<br />
    ///     Hạn mức khả dụng ngân hàng báo sau giao dịch (chỉ áp dụng cho thẻ tín dụng) (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? AvailableLimitBank { get; set; }

    /// <summary>
    ///     Available limit compared to app notification (credit card only) (EN)<br />
    ///     Số tiền khả dụng so với thông báo giao dịch trên app (chỉ áp dụng cho thẻ tín dụng) (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? AvailableLimitCompare { get; set; }

    /// <summary>
    ///     Transaction code (EN)<br />
    ///     Mã giao dịch (VI)
    /// </summary>
    [MaxLength(50)]
    public string? TransactionCode { get; set; }

    /// <summary>
    ///     Synced with MISA (EN)<br />
    ///     Đánh dấu đã đồng bộ với MISA (VI)
    /// </summary>
    public bool SyncMisa { get; set; }

    /// <summary>
    ///     Synced with SMS (credit card only) (EN)<br />
    ///     Đánh dấu đã đồng bộ với SMS (chỉ áp dụng cho thẻ tín dụng) (VI)
    /// </summary>
    public bool SyncSms { get; set; }

    /// <summary>
    ///     Marked for Vietnam market (EN)<br />
    ///     Đánh dấu giao dịch dành cho thị trường Việt Nam (VI)
    /// </summary>
    public bool Vn { get; set; }

    /// <summary>
    ///     Transaction category summary (EN)<br />
    ///     Tóm tắt danh mục giao dịch (VI)
    /// </summary>
    [MaxLength(200)]
    public string? CategorySummary { get; set; }

    /// <summary>
    ///     Additional note for transaction (EN)<br />
    ///     Ghi chú bổ sung cho giao dịch (VI)
    /// </summary>
    [MaxLength(1000)]
    public string? Note { get; set; }

    /// <summary>
    ///     Import source (e.g. file, app, etc.) (EN)<br />
    ///     Nguồn nhập giao dịch (ví dụ: import từ file, app, v.v.) (VI)
    /// </summary>
    [MaxLength(100)]
    public string? ImportFrom { get; set; }

    /// <summary>
    ///     Increased credit limit (credit card only) (EN)<br />
    ///     Hạn mức tín dụng tăng thêm (chỉ áp dụng cho thẻ tín dụng) (VI)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? IncreaseCreditLimit { get; set; }

    /// <summary>
    ///     Used percent of credit limit (credit card only) (EN)<br />
    ///     Phần trăm hạn mức đã sử dụng (chỉ áp dụng cho thẻ tín dụng) (VI)
    /// </summary>
    [Column(TypeName = "decimal(5,2)")]
    [Range(0, 100, ErrorMessage = "Used percent must be between 0 and 100")]
    public decimal? UsedPercent { get; set; }

    /// <summary>
    ///     Transaction category type (EN)<br />
    ///     Loại giao dịch (thu, chi, chuyển khoản, phí, khác) (VI)
    /// </summary>
    [Required]
    public CategoryType CategoryType { get; set; }

    /// <summary>
    ///     Group of transactions (statement period) (EN)<br />
    ///     Nhóm giao dịch thuộc kỳ sao kê nào (VI)
    /// </summary>
    [MaxLength(100)]
    public string? Group { get; set; }

    /// <summary>
    ///     Sequence number for ordering transactions, supports fractional values for inserting between existing records (EN)<br />
    ///     Số thứ tự để sắp xếp giao dịch, hỗ trợ giá trị phân số để chèn giữa các bản ghi hiện có (VI)
    /// </summary>
    public double? No { get; set; }

    /// <summary>
    ///     Identifier of the related debt, owned by another service so not a foreign key (EN)<br />
    ///     Định danh khoản nợ liên quan, thuộc service khác nên không phải khóa ngoại (VI)
    /// </summary>
    public Guid? DebtId { get; set; }

    /// <summary>
    ///     Payment or debt identifier holding this transaction; not null means the transaction is locked (EN)<br />
    ///     Định danh thanh toán hoặc khoản nợ đang giữ giao dịch; khác null nghĩa là giao dịch đang bị khóa (VI)
    /// </summary>
    public Guid? DebtLinkId { get; set; }

    /// <summary>
    ///     What the debt link represents: payment or disbursement (EN)<br />
    ///     Ý nghĩa của liên kết nợ: thanh toán hoặc giải ngân (VI)
    /// </summary>
    public DebtLinkKind? DebtLinkKind { get; set; }

    /// <summary>
    ///     Immutable reference set only when the system creates the transaction for a debt; unique per owner even after
    ///     soft delete (EN)<br />
    ///     Tham chiếu bất biến chỉ được đặt khi hệ thống tạo giao dịch cho khoản nợ; duy nhất theo chủ sở hữu kể cả sau
    ///     khi xóa mềm (VI)
    /// </summary>
    public Guid? DebtCreationRef { get; set; }

    /// <summary>
    ///     Whether the link is locked permanently because the debt is closed (EN)<br />
    ///     Liên kết có bị khóa vĩnh viễn do khoản nợ đã đóng hay không (VI)
    /// </summary>
    public bool DebtLinkPermanent { get; set; }

    /// <summary>
    ///     Whether the transaction is in the locked region of its account; only lock and unlock change it (EN)<br />
    ///     Giao dịch có nằm trong đoạn đã khóa của account hay không; chỉ thao tác khóa và mở khóa được đổi (VI)
    /// </summary>
    public bool IsBalanceLocked { get; set; }

    /// <summary>
    ///     Row version, mapped to the PostgreSQL xmin system column (EN)<br />
    ///     Phiên bản của dòng, ánh xạ vào cột hệ thống xmin của PostgreSQL (VI)
    /// </summary>
    public uint Version { get; set; }

    /// <summary>
    ///     Navigation property: link to account (EN)<br />
    ///     Thuộc tính điều hướng: liên kết với tài khoản (VI)
    /// </summary>
    public Account? Account { get; set; }
}