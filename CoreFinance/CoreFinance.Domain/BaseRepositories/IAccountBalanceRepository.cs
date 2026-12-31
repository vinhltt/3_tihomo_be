using CoreFinance.Domain.Entities;

namespace CoreFinance.Domain.BaseRepositories;

/// <summary>
///     (EN) Set based balance calculation and balance lock of one account of the current owner.<br />
///     (VI) Tính số dư theo tập hợp và khóa số dư cho một account của owner hiện tại.
/// </summary>
public interface IAccountBalanceRepository
{
    /// <summary>
    ///     (EN) Writes the running balance of the account in canonical order (date, No, Id) to its unlocked rows from
    ///     <paramref name="from" /> on that differ, and the total to the account. For a credit card it also writes
    ///     AvailableLimit of those rows and of the account: CreditLimit plus the balance plus the IncreaseCreditLimit
    ///     summed up to the row, empty without CreditLimit; other account types keep theirs. The sum always starts at the
    ///     first row; soft-deleted rows are left out. Call it inside a transaction that holds the account lock.<br />
    ///     (VI) Ghi số dư lũy kế của account theo thứ tự chuẩn (ngày, No, Id) vào các dòng chưa khóa từ
    ///     <paramref name="from" /> có số khác, và ghi tổng vào account. Với thẻ tín dụng còn ghi AvailableLimit của các
    ///     dòng đó và của account: CreditLimit cộng số dư cộng tổng IncreaseCreditLimit tới dòng đó, để trống khi không có
    ///     CreditLimit; account loại khác giữ nguyên số đang có. Tổng luôn cộng từ dòng đầu; dòng đã xóa mềm không được
    ///     tính. Gọi trong transaction đang giữ khóa account.
    /// </summary>
    /// <param name="accountId">(EN) The account to calculate.<br />(VI) Account cần tính.</param>
    /// <param name="from">
    ///     (EN) The date of the earliest row to write; null writes from the first one.<br />
    ///     (VI) Ngày của dòng sớm nhất cần ghi; null thì ghi từ dòng đầu.
    /// </param>
    /// <param name="cancellationToken">(EN) Cancels the calculation.<br />(VI) Hủy việc tính.</param>
    Task RecalculateAsync(Guid accountId, DateTime? from, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Empties AvailableLimit of every transaction of the account, soft-deleted ones included, for an account
    ///     that becomes or stops being a credit card. Call it inside a transaction that holds the account lock.<br />
    ///     (VI) Để trống AvailableLimit của mọi giao dịch của account, kể cả dòng đã xóa mềm, cho account đổi sang hoặc
    ///     khỏi thẻ tín dụng. Gọi trong transaction đang giữ khóa account.
    /// </summary>
    /// <param name="accountId">(EN) The account.<br />(VI) Account.</param>
    /// <param name="cancellationToken">(EN) Cancels the write.<br />(VI) Hủy thao tác ghi.</param>
    Task ClearAvailableLimitsAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Reads the account and holds its row until the current transaction ends. Null when it cannot be reached.<br />
    ///     (VI) Đọc account và giữ dòng của nó tới khi transaction hiện tại kết thúc. Null khi không tới được.
    /// </summary>
    /// <param name="accountId">(EN) The account.<br />(VI) Account.</param>
    /// <param name="cancellationToken">(EN) Cancels the read.<br />(VI) Hủy thao tác đọc.</param>
    Task<Account?> HoldAccountAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Reads a transaction of the account and holds its row until the current transaction ends. Null when it
    ///     cannot be reached.<br />
    ///     (VI) Đọc một giao dịch của account và giữ dòng của nó tới khi transaction hiện tại kết thúc. Null khi không tới
    ///     được.
    /// </summary>
    /// <param name="accountId">(EN) The account.<br />(VI) Account.</param>
    /// <param name="transactionId">(EN) The transaction.<br />(VI) Giao dịch.</param>
    /// <param name="cancellationToken">(EN) Cancels the read.<br />(VI) Hủy thao tác đọc.</param>
    Task<Transaction?> HoldTransactionAsync(Guid accountId, Guid transactionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Flags exactly the rows of the account up to <paramref name="through" /> in canonical order (date, No, Id)
    ///     as locked and marks the transaction as a lock or unlock for the database guard. Call it inside a transaction
    ///     that holds the account lock, and set the marker in the same one.<br />
    ///     (VI) Đặt cờ khóa đúng cho các dòng của account tới <paramref name="through" /> theo thứ tự chuẩn (ngày, No, Id)
    ///     và đánh dấu transaction là khóa hoặc mở khóa cho lớp chặn ở cơ sở dữ liệu. Gọi trong transaction đang giữ khóa
    ///     account, và đặt mốc trong cùng transaction.
    /// </summary>
    /// <param name="accountId">(EN) The account.<br />(VI) Account.</param>
    /// <param name="through">
    ///     (EN) The last locked transaction; null unlocks every row.<br />
    ///     (VI) Giao dịch khóa cuối; null là mở mọi dòng.
    /// </param>
    /// <param name="cancellationToken">(EN) Cancels the write.<br />(VI) Hủy thao tác ghi.</param>
    Task SetLockedRowsAsync(Guid accountId, Guid? through, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Writes the marker of the account. Call it after <see cref="SetLockedRowsAsync" />, in the same
    ///     transaction.<br />
    ///     (VI) Ghi mốc khóa của account. Gọi sau <see cref="SetLockedRowsAsync" />, trong cùng transaction.
    /// </summary>
    /// <param name="accountId">(EN) The account.<br />(VI) Account.</param>
    /// <param name="through">
    ///     (EN) The last locked transaction, or null.<br />(VI) Giao dịch khóa cuối, hoặc null.
    /// </param>
    /// <param name="cancellationToken">(EN) Cancels the write.<br />(VI) Hủy thao tác ghi.</param>
    Task SetLockMarkerAsync(Guid accountId, Guid? through, CancellationToken cancellationToken = default);
}
