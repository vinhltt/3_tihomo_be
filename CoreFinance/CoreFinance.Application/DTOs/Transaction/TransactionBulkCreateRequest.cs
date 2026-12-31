using CoreFinance.Domain.Enums;
using FluentValidation.Results;

namespace CoreFinance.Application.DTOs.Transaction;

/// <summary>
///     (EN) Represents a request to create many transactions of one account at once.<br />
///     (VI) Đại diện cho request tạo nhiều giao dịch của một account trong một lần.
/// </summary>
public class TransactionBulkCreateRequest
{
    /// <summary>
    ///     (EN) The account of the whole batch.<br />
    ///     (VI) Account của cả lô.
    /// </summary>
    public Guid AccountId { get; set; }

    /// <summary>
    ///     (EN) The rows in the order of the batch. A null row is an error of that row; an empty AccountId of a row means
    ///     the account of the batch.<br />
    ///     (VI) Các dòng theo thứ tự trong lô. Dòng null là lỗi của dòng đó; AccountId rỗng của một dòng nghĩa là account
    ///     của lô.
    /// </summary>
    public List<TransactionCreateRequest?> Items { get; set; } = [];

    /// <summary>
    ///     (EN) The key of the Idempotency-Key header that makes a resend safe; null when the header was not sent.<br />
    ///     (VI) Key của header Idempotency-Key để gửi lại an toàn; null khi không gửi header.
    /// </summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>
    ///     (EN) Where the key comes from; keys of different sources never collide. An HTTP request keeps the default.<br />
    ///     (VI) Nguồn của key; key khác nguồn không đụng nhau. Request HTTP giữ giá trị mặc định.
    /// </summary>
    public IdempotencySource Source { get; set; } = IdempotencySource.Api;

    /// <summary>
    ///     (EN) Values the caller could not read, named like "Items[3].RevenueAmount", or "Items[3]" for a whole row. They
    ///     are reported together with the validation errors, and such a field reports only this one.<br />
    ///     (VI) Các giá trị bên gọi không đọc được, đặt tên dạng "Items[3].RevenueAmount", hoặc "Items[3]" cho cả dòng.
    ///     Chúng được báo cùng các lỗi kiểm dữ liệu, và trường đó chỉ báo lỗi này.
    /// </summary>
    public IReadOnlyList<ValidationFailure> ReadErrors { get; set; } = [];
}
