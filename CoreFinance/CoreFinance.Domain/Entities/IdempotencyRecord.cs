using System.ComponentModel.DataAnnotations;
using CoreFinance.Domain.Enums;
using Shared.EntityFramework.BaseEfModels;

namespace CoreFinance.Domain.Entities;

/// <summary>
///     Record of an accepted submission, unique per owner, source and key and kept without expiry (EN)<br />
///     Bản ghi của một yêu cầu đã được nhận, duy nhất theo owner, nguồn và key, giữ không thời hạn (VI)
/// </summary>
public class IdempotencyRecord : UserOwnedEntity<Guid>
{
    /// <summary>
    ///     Origin of the key (EN)<br />
    ///     Nguồn của key (VI)
    /// </summary>
    public IdempotencySource Source { get; set; }

    /// <summary>
    ///     Key sent by the caller (EN)<br />
    ///     Key do bên gọi gửi (VI)
    /// </summary>
    [Required]
    [MaxLength(200)]
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>
    ///     Account of the submission; no foreign key, the record outlives changes to the account (EN)<br />
    ///     Account của yêu cầu; không có khóa ngoại, bản ghi không phụ thuộc thay đổi của account (VI)
    /// </summary>
    public Guid AccountId { get; set; }

    /// <summary>
    ///     SHA-256 of the submitted content, in hexadecimal (EN)<br />
    ///     SHA-256 của nội dung đã gửi, dạng hex (VI)
    /// </summary>
    [Required]
    [MaxLength(64)]
    public string RequestHash { get; set; } = string.Empty;

    /// <summary>
    ///     Ids of the created transactions, in the order of the submitted rows (EN)<br />
    ///     Id các giao dịch đã tạo, theo thứ tự dòng đã gửi (VI)
    /// </summary>
    public Guid[] TransactionIds { get; set; } = [];
}
