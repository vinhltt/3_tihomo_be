using System.Globalization;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Utilities;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreFinance.Application.Services;

/// <summary>
///     (EN) What every transaction write path shares: the per-account lock, the owned account, its InitDate, the balance
///     lock, the next No of a day and the recalculation mark. Callers hold an open database transaction; creates and
///     edits take the lock before they read the account, confirm and debt linking only after their checks.<br />
///     (VI) Phần mà mọi đường ghi giao dịch dùng chung: khóa theo account, account thuộc owner, InitDate của nó, đoạn
///     khóa số dư, No kế tiếp trong ngày và dấu tính lại. Bên gọi đang mở transaction cơ sở dữ liệu; tạo và sửa lấy
///     khóa trước khi đọc account, confirm và liên kết nợ chỉ lấy khóa sau khi kiểm xong.
/// </summary>
/// <param name="unitOfWork">(EN) The unit of work of the current write.<br />(VI) Unit of work của thao tác ghi hiện tại.</param>
/// <param name="timeProvider">(EN) The clock of the mark's due time.<br />(VI) Đồng hồ cho thời điểm đến hạn của dấu.</param>
public class TransactionWriteGuard(IUnitOfWork unitOfWork, TimeProvider timeProvider)
{
    private const string AccountLockResource = "account";
    private static readonly TimeSpan AccountLockTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RecalculationQuietTime = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     (EN) Locks the accounts until the current transaction ends, always in id order so that two writers over the same
    ///     accounts cannot deadlock. Null and empty ids are skipped.<br />
    ///     (VI) Khóa các account tới khi transaction hiện tại kết thúc, luôn theo thứ tự id để hai bên ghi cùng các account
    ///     không kẹt nhau. Id null hoặc rỗng được bỏ qua.
    /// </summary>
    /// <exception cref="ResourceLockTimeoutException">
    ///     (EN) A lock was not granted within five seconds.<br />(VI) Không lấy được khóa trong năm giây.
    /// </exception>
    public async Task LockAccountsAsync(IEnumerable<Guid?> accountIds, CancellationToken cancellationToken = default)
    {
        foreach (var accountId in accountIds.OfType<Guid>().Where(id => id != Guid.Empty).Distinct().Order())
            await unitOfWork.AcquireOwnerResourceLockAsync(AccountLockResource, accountId, AccountLockTimeout,
                cancellationToken);
    }

    /// <summary>
    ///     (EN) Reads an account named by a request within owner scope. A missing and a foreign account give the same
    ///     validation error on AccountId, and so does a soft-deleted one unless includeDeleted is set. An empty id returns
    ///     null and is left to input validation.<br />
    ///     (VI) Đọc account mà request nêu, trong phạm vi owner. Account không tồn tại và của người khác cho cùng một lỗi
    ///     dữ liệu trên AccountId, account đã xóa mềm cũng vậy trừ khi bật includeDeleted. Id rỗng trả null và để phần
    ///     kiểm dữ liệu vào xử lý.
    /// </summary>
    /// <param name="accountId">(EN) The account named by the request.<br />(VI) Account mà request nêu.</param>
    /// <param name="includeDeleted">
    ///     (EN) Also reads a soft-deleted account of the owner.<br />(VI) Đọc cả account đã xóa mềm của owner.
    /// </param>
    /// <param name="cancellationToken">(EN) Cancels the read.<br />(VI) Hủy thao tác đọc.</param>
    /// <exception cref="ValidationException">
    ///     (EN) The account is missing or outside owner scope.<br />(VI) Account không tồn tại hoặc ngoài phạm vi owner.
    /// </exception>
    public async Task<Account?> RequireOwnedAccountAsync(Guid accountId, bool includeDeleted = false,
        CancellationToken cancellationToken = default)
    {
        if (accountId == Guid.Empty) return null;
        var accounts = unitOfWork.Repository<Account, Guid>().GetNoTrackingEntities();
        // Drops the soft-delete filter only: the owner condition is a Where of the repository.
        if (includeDeleted) accounts = accounts.IgnoreQueryFilters();
        return await accounts
                   .SingleOrDefaultAsync(account => account.Id == accountId, cancellationToken)
               ?? throw new ValidationException([
                   new ValidationFailure(nameof(TransactionCreateRequest.AccountId), CoreFinanceMessages.AccountNotFound)
               ]);
    }

    /// <summary>
    ///     (EN) Rejects a transaction whose UTC+7 business day is before the InitDate of the account. An account without
    ///     InitDate accepts every day.<br />
    ///     (VI) Từ chối giao dịch có ngày nghiệp vụ UTC+7 trước InitDate của account. Account không có InitDate nhận mọi
    ///     ngày.
    /// </summary>
    /// <exception cref="TransactionBeforeInitDateException">
    ///     (EN) The day is before InitDate.<br />(VI) Ngày trước InitDate.
    /// </exception>
    public static void EnsureNotBeforeInitDate(Account? account, DateTime transactionDate)
    {
        if (account?.InitDate is { } initDate && BusinessCalendar.DateOf(transactionDate) < initDate)
            throw new TransactionBeforeInitDateException(initDate);
    }

    /// <summary>
    ///     (EN) Rejects a position that is not after the marker transaction of a locked account, in the order of the balance
    ///     lock triggers: TransactionDate, a missing No last, No, Id. An account without marker accepts every position and
    ///     costs no transaction query. Call it while holding the account lock, before anything is written.<br />
    ///     (VI) Từ chối vị trí không đứng sau giao dịch mốc của account đang khóa, theo thứ tự của trigger khóa số dư:
    ///     TransactionDate, No trống xếp cuối, No, Id. Account không có mốc nhận mọi vị trí và không tốn truy vấn giao dịch.
    ///     Gọi khi đang giữ khóa account, trước khi ghi bất cứ gì.
    /// </summary>
    /// <exception cref="BalanceLockException">
    ///     (EN) The position is in the locked region.<br />(VI) Vị trí nằm trong đoạn khóa.
    /// </exception>
    public async Task EnsureAfterLockAsync(Guid? accountId, DateTime transactionDate, double? no, Guid transactionId,
        CancellationToken cancellationToken = default)
    {
        var markerId = await unitOfWork.Repository<Account, Guid>().GetNoTrackingEntities()
            .Where(account => account.Id == accountId)
            .Select(account => account.LastLockedTransactionId)
            .SingleOrDefaultAsync(cancellationToken);
        if (markerId == null) return;

        var marker = await ReadMarkerAsync(markerId.Value, cancellationToken);
        if (IsNotAfter(marker, transactionDate, no, transactionId))
            throw Refusal(CoreFinanceErrorCodes.TransactionBalanceLocked,
                CoreFinanceMessages.TransactionBalanceLockedFormat, marker);
    }

    /// <summary>
    ///     (EN) The check of EnsureAfterLockAsync for the new rows of one account: the marker is read once and every row
    ///     that is not after it is reported together. Call it while holding the account lock, with the account read under
    ///     that lock and rows that already have their No and Id, before anything is written.<br />
    ///     (VI) Phép kiểm của EnsureAfterLockAsync cho các dòng mới của một account: mốc chỉ đọc một lần và mọi dòng không
    ///     đứng sau mốc được báo cùng lúc. Gọi khi đang giữ khóa account, với account đọc dưới khóa đó và các dòng đã có No
    ///     và Id, trước khi ghi bất cứ gì.
    /// </summary>
    /// <exception cref="BalanceLockException">
    ///     (EN) Rows are in the locked region; it carries all their indexes, from 0.<br />
    ///     (VI) Có dòng nằm trong đoạn khóa; kèm chỉ số, từ 0, của tất cả các dòng đó.
    /// </exception>
    public async Task EnsureRowsAfterLockAsync(Account account, IReadOnlyList<Transaction> rows,
        CancellationToken cancellationToken = default)
    {
        if (account.LastLockedTransactionId is not { } markerId) return;
        var marker = await ReadMarkerAsync(markerId, cancellationToken);
        var rowIndexes = rows.Select((row, index) => (row, index))
            .Where(item => IsNotAfter(marker, item.row.TransactionDate, item.row.No, item.row.Id))
            .Select(item => item.index)
            .ToList();
        if (rowIndexes.Count > 0)
            throw Refusal(CoreFinanceErrorCodes.TransactionBalanceLocked,
                CoreFinanceMessages.TransactionBalanceLockedFormat, marker, rowIndexes);
    }

    /// <summary>
    ///     (EN) Rejects a change that needs an account without locked transactions.<br />
    ///     (VI) Từ chối thay đổi đòi hỏi account không còn giao dịch khóa.
    /// </summary>
    /// <exception cref="BalanceLockException">
    ///     (EN) The account has locked transactions.<br />(VI) Account còn giao dịch khóa.
    /// </exception>
    public async Task EnsureNothingLockedAsync(Account account, CancellationToken cancellationToken = default)
    {
        if (account.LastLockedTransactionId is not { } markerId) return;
        throw Refusal(CoreFinanceErrorCodes.AccountHasLockedTransactions,
            CoreFinanceMessages.AccountHasLockedTransactionsFormat,
            await ReadMarkerAsync(markerId, cancellationToken));
    }

    /// <summary>
    ///     (EN) A No above every No of the account on the UTC+7 business day of the date. Call it while holding the account
    ///     lock, so that concurrent creates get different values.<br />
    ///     (VI) No lớn hơn mọi No của account trong ngày nghiệp vụ UTC+7 của ngày đó. Gọi khi đang giữ khóa account để các
    ///     lệnh tạo đồng thời nhận giá trị khác nhau.
    /// </summary>
    public async Task<double> NextNoAsync(Guid accountId, DateTime transactionDate,
        CancellationToken cancellationToken = default)
    {
        // Stored values are UTC, so the business day starts Offset before its midnight.
        var from = BusinessCalendar.DateOf(transactionDate).ToDateTime(TimeOnly.MinValue) - BusinessCalendar.Offset;
        var to = from.AddDays(1);
        var last = await unitOfWork.Repository<Transaction, Guid>().GetNoTrackingEntities()
            .Where(row => row.AccountId == accountId && row.TransactionDate >= from && row.TransactionDate < to)
            .MaxAsync(row => row.No, cancellationToken);
        return (last ?? 0) + 1;
    }

    /// <summary>
    ///     (EN) Marks the balances of the account for recalculation from a position, due ten seconds from now unless
    ///     <paramref name="dueNow" /> is set, and saves the mark in the current database transaction. An earlier position of a
    ///     pending or failed mark is kept and its failures are cleared. Call it while holding the account lock. A null or
    ///     empty account id is skipped.<br />
    ///     (VI) Đánh dấu cần tính lại số dư của account từ một vị trí, đến hạn sau mười giây trừ khi bật
    ///     <paramref name="dueNow" />, và lưu dấu trong transaction cơ sở dữ liệu hiện tại. Vị trí sớm hơn của dấu đang chờ
    ///     hoặc lỗi được giữ và số lần lỗi được xóa. Gọi khi đang giữ khóa account. Id account null hoặc rỗng được bỏ qua.
    /// </summary>
    /// <param name="accountId">(EN) The account whose balances are stale.<br />(VI) Account có số dư đã cũ.</param>
    /// <param name="from">
    ///     (EN) The date of the earliest changed transaction; null means from the first one.<br />
    ///     (VI) Ngày của giao dịch sớm nhất bị đổi; null nghĩa là từ dòng đầu.
    /// </param>
    /// <param name="cancellationToken">(EN) Cancels the write.<br />(VI) Hủy thao tác ghi.</param>
    /// <param name="dueNow">
    ///     (EN) Due at once, for a recalculation the user asked for.<br />
    ///     (VI) Đến hạn ngay, cho lần tính lại do người dùng yêu cầu.
    /// </param>
    public async Task MarkForRecalculationAsync(Guid? accountId, DateTime? from,
        CancellationToken cancellationToken = default, bool dueNow = false)
    {
        if (accountId is not { } id || id == Guid.Empty) return;
        var marks = unitOfWork.Repository<AccountBalanceState, Guid>();
        var mark = await marks.GetQueryableTable()
            .SingleOrDefaultAsync(state => state.AccountId == id, cancellationToken);
        var dueAt = timeProvider.GetUtcNow().UtcDateTime + (dueNow ? TimeSpan.Zero : RecalculationQuietTime);

        if (mark == null)
        {
            await marks.CreateAsync(new AccountBalanceState
            {
                AccountId = id,
                Status = BalanceRecalculationStatus.Pending,
                RecalculateFrom = from,
                DueAt = dueAt
            }, cancellationToken);
            return;
        }

        // An unfinished mark only widens: the earlier position wins and null, the first row, beats every date.
        if (mark.Status == BalanceRecalculationStatus.UpToDate || from == null || from < mark.RecalculateFrom)
            mark.RecalculateFrom = from;
        mark.Status = BalanceRecalculationStatus.Pending;
        mark.FailureCount = 0;
        mark.DueAt = dueAt;
        await marks.UpdateAsync(mark, cancellationToken);
    }

    // No tracking: an edit of the marker itself is compared with its stored position.
    private Task<Transaction> ReadMarkerAsync(Guid markerId, CancellationToken cancellationToken) =>
        unitOfWork.Repository<Transaction, Guid>().GetNoTrackingEntities()
            .SingleAsync(row => row.Id == markerId, cancellationToken);

    // The order of the triggers. Guid.CompareTo orders like the uuid of PostgreSQL.
    private static bool IsNotAfter(Transaction marker, DateTime transactionDate, double? no, Guid transactionId) =>
        (transactionDate, no == null, no ?? 0, transactionId)
        .CompareTo((marker.TransactionDate, marker.No == null, marker.No ?? 0, marker.Id)) <= 0;

    // The message of the triggers, which names the UTC+7 business day of the marker.
    private static BalanceLockException Refusal(string code, string format, Transaction marker,
        IReadOnlyList<int>? rowIndexes = null) => new(code,
        string.Format(format,
            BusinessCalendar.DateOf(marker.TransactionDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        rowIndexes: rowIndexes);
}
