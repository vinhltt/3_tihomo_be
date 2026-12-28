namespace CoreFinance.Domain.BaseRepositories;

/// <summary>
///     (EN) Set based balance calculation of one account of the current owner.<br />
///     (VI) Tính số dư theo tập hợp cho một account của owner hiện tại.
/// </summary>
public interface IAccountBalanceRepository
{
    /// <summary>
    ///     (EN) Writes the running balance of the account in canonical order (date, No, Id) to its rows from
    ///     <paramref name="from" /> on whose balance differs, and the total to the account. The sum always starts at the
    ///     first row; soft-deleted rows are left out. Call it inside a transaction that holds the account lock.<br />
    ///     (VI) Ghi số dư lũy kế của account theo thứ tự chuẩn (ngày, No, Id) vào các dòng từ <paramref name="from" /> có
    ///     số dư khác, và ghi tổng vào account. Tổng luôn cộng từ dòng đầu; dòng đã xóa mềm không được tính. Gọi trong
    ///     transaction đang giữ khóa account.
    /// </summary>
    /// <param name="accountId">(EN) The account to calculate.<br />(VI) Account cần tính.</param>
    /// <param name="from">
    ///     (EN) The date of the earliest row to write; null writes from the first one.<br />
    ///     (VI) Ngày của dòng sớm nhất cần ghi; null thì ghi từ dòng đầu.
    /// </param>
    /// <param name="cancellationToken">(EN) Cancels the calculation.<br />(VI) Hủy việc tính.</param>
    Task RecalculateAsync(Guid accountId, DateTime? from, CancellationToken cancellationToken = default);
}
