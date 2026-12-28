using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Utilities;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreFinance.Application.Services;

/// <summary>
///     (EN) The checks every transaction write path shares: the per-account lock, the owned account, its InitDate and the
///     next No of a day. Callers hold an open database transaction and take the lock before they read the account.<br />
///     (VI) Các bước kiểm mà mọi đường ghi giao dịch dùng chung: khóa theo account, account thuộc owner, InitDate của nó và
///     No kế tiếp trong ngày. Bên gọi đang mở transaction cơ sở dữ liệu và lấy khóa trước khi đọc account.
/// </summary>
/// <param name="unitOfWork">(EN) The unit of work of the current write.<br />(VI) Unit of work của thao tác ghi hiện tại.</param>
public class TransactionWriteGuard(IUnitOfWork unitOfWork)
{
    private const string AccountLockResource = "account";
    private static readonly TimeSpan AccountLockTimeout = TimeSpan.FromSeconds(5);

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
}
