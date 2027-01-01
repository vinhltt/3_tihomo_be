using Shared.EntityFramework.DTOs;

namespace CoreFinance.Application.DTOs.Account;

/// <summary>
///     Represents a request to update an existing account. (EN)<br />
///     Đại diện cho request cập nhật tài khoản hiện có. (VI)
/// </summary>
public class AccountUpdateRequest : BaseUpdateRequest<Guid>
{
    /// <summary>
    ///     The updated name of the account (optional). (EN)<br />
    ///     Tên tài khoản được cập nhật (tùy chọn). (VI)
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    ///     The updated type of the account (optional). (EN)<br />
    ///     Loại tài khoản được cập nhật (tùy chọn). (VI)
    /// </summary>
    public string? Type { get; set; }

    /// <summary>
    ///     The updated card number associated with the account (optional). (EN)<br />
    ///     Số thẻ được cập nhật liên kết với tài khoản (tùy chọn). (VI)
    /// </summary>
    public string? CardNumber { get; set; }

    /// <summary>
    ///     The updated currency of the account (optional). (EN)<br />
    ///     Tiền tệ của tài khoản được cập nhật (tùy chọn). (VI)
    /// </summary>
    public string? Currency { get; set; }

    /// <summary>
    ///     The balance of the account at its InitDate; required, may be negative. (EN)<br />
    ///     Số dư của tài khoản tại InitDate; bắt buộc, được phép âm. (VI)
    /// </summary>
    public decimal? InitialBalance { get; set; }

    /// <summary>
    ///     The UTC+7 business day on which the account starts; required, and it can only stay or move earlier. (EN)<br />
    ///     Ngày nghiệp vụ UTC+7 account bắt đầu; bắt buộc, chỉ được giữ nguyên hoặc lùi sớm hơn. (VI)
    /// </summary>
    public DateOnly? InitDate { get; set; }

    /// <summary>
    ///     The updated available credit limit for credit card accounts (optional). (EN)<br />
    ///     Hạn mức tín dụng khả dụng được cập nhật cho tài khoản thẻ tín dụng (tùy chọn). (VI)
    /// </summary>
    public decimal? AvailableLimit { get; set; }

    /// <summary>
    ///     The total credit limit at InitDate, from 0; with InitialBalance it must fit the storage limit. Omitted or empty
    ///     keeps the stored value. (EN)<br />
    ///     Hạn mức tín dụng tổng tại InitDate, từ 0; cộng InitialBalance phải trong giới hạn lưu. Không gửi hoặc gửi trống
    ///     thì giữ số đang lưu. (VI)
    /// </summary>
    public decimal? CreditLimit { get; set; }

    /// <summary>
    ///     The updated unique code identifier for account mapping (optional). (EN)<br/>
    ///     Mã định danh duy nhất được cập nhật cho ánh xạ tài khoản (tùy chọn). (VI)
    /// </summary>
    public string? Code { get; set; }

    /// <summary>
    ///     The updated sequence number for ordering accounts (optional). (EN)<br/>
    ///     Số thứ tự được cập nhật để sắp xếp tài khoản (tùy chọn). (VI)
    /// </summary>
    public double? No { get; set; }

    /// <summary>
    ///     The updated ID of the last synced transaction (optional). (EN)<br/>
    ///     ID giao dịch đã đồng bộ cuối cùng được cập nhật (tùy chọn). (VI)
    /// </summary>
    public Guid? LastSyncTransactionId { get; set; }
}