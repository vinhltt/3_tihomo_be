using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;

namespace CoreFinance.Application.Interfaces;

/// <summary>
///     (EN) Creates many transactions of one account as a whole.<br />
///     (VI) Tạo trọn gói nhiều giao dịch của một account.
/// </summary>
public interface ITransactionBulkService
{
    /// <summary>
    ///     (EN) Writes every row of the batch and one recalculation mark from its earliest date, or nothing. Checks run in
    ///     this order: the size of the batch and the length of the Idempotency-Key, the account lock, the owned account,
    ///     the key, every row, InitDate, then the balance lock. No is assigned in row order after the rows of the same
    ///     UTC+7 business day; the No and UserId of a row are discarded. With a key, a record of the account, a hash of the
    ///     content and the ids is written with the batch; the same key and content answer those ids again without checking
    ///     rows, InitDate or the balance lock and without writing.<br />
    ///     (VI) Ghi mọi dòng của lô và một dấu tính lại từ ngày sớm nhất, hoặc không ghi gì. Thứ tự kiểm: kích thước lô và
    ///     độ dài Idempotency-Key, khóa account, account thuộc owner, key, mọi dòng, InitDate, rồi đoạn khóa số dư. No
    ///     được gán theo thứ tự dòng, nối sau các dòng cùng ngày nghiệp vụ UTC+7; No và UserId của dòng bị bỏ. Có key thì
    ///     một bản ghi gồm account, hash của nội dung và các id được ghi cùng lô; cùng key và nội dung trả lại đúng các id
    ///     đó, không kiểm lại dòng, InitDate hay đoạn khóa và không ghi gì.
    /// </summary>
    /// <param name="request">(EN) The batch.<br />(VI) Lô cần tạo.</param>
    /// <returns>
    ///     (EN) The ids in the order of the rows.<br />(VI) Id theo đúng thứ tự dòng.
    /// </returns>
    /// <exception cref="ValidationException">
    ///     (EN) The batch size or the key length is out of limits, the account is missing or foreign, or rows are wrong;
    ///     all row errors come together.<br />
    ///     (VI) Kích thước lô hoặc độ dài key ngoài giới hạn, account không tồn tại hoặc của người khác, hoặc có dòng sai;
    ///     mọi lỗi dòng được báo cùng lúc.
    /// </exception>
    /// <exception cref="TransactionBeforeInitDateException">
    ///     (EN) Rows are before the InitDate of the account; it carries all their indexes.<br />
    ///     (VI) Có dòng trước InitDate của account; kèm chỉ số của tất cả các dòng đó.
    /// </exception>
    /// <exception cref="BalanceLockException">
    ///     (EN) Rows are in the locked region of the account; it carries all their indexes.<br />
    ///     (VI) Có dòng nằm trong đoạn khóa của account; kèm chỉ số của tất cả các dòng đó.
    /// </exception>
    /// <exception cref="IdempotencyKeyReusedException">
    ///     (EN) The key already belongs to another account or other content, or the request holds a value that could not be
    ///     read.<br />
    ///     (VI) Key đã thuộc về account khác hoặc nội dung khác, hoặc yêu cầu có giá trị không đọc được.
    /// </exception>
    /// <exception cref="ResourceLockTimeoutException">
    ///     (EN) The account lock was not granted in time.<br />(VI) Không lấy được khóa account kịp giờ.
    /// </exception>
    Task<TransactionBulkCreateResponse> CreateAsync(TransactionBulkCreateRequest request);
}
