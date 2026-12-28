namespace CoreFinance.Application.Interfaces;

/// <summary>
///     (EN) Runs one recalculation mark of the current owner: the calculation itself or the record of its failure. Each
///     call uses its own database transaction under the account lock.<br />
///     (VI) Chạy một dấu tính lại của owner hiện tại: việc tính hoặc việc ghi nhận lỗi của nó. Mỗi lời gọi dùng một
///     transaction cơ sở dữ liệu riêng dưới khóa account.
/// </summary>
public interface IBalanceRecalculationService
{
    /// <summary>
    ///     (EN) Recalculates the balances of the account and sets its mark up to date. Does nothing when the mark is not
    ///     pending any more or its due time differs from <paramref name="dueAt" />, which means a newer write.<br />
    ///     (VI) Tính lại số dư của account và đặt dấu đã cập nhật. Không làm gì khi dấu không còn đang chờ hoặc thời điểm
    ///     đến hạn khác <paramref name="dueAt" />, nghĩa là vừa có lần ghi mới.
    /// </summary>
    /// <param name="accountId">(EN) The marked account.<br />(VI) Account được đánh dấu.</param>
    /// <param name="dueAt">(EN) The due time the caller read.<br />(VI) Thời điểm đến hạn bên gọi đã đọc.</param>
    /// <param name="cancellationToken">(EN) Cancels the run.<br />(VI) Hủy lượt tính.</param>
    /// <exception cref="CoreFinance.Domain.UnitOfWorks.ResourceLockTimeoutException">
    ///     (EN) The account lock was not granted in time; nothing was written.<br />
    ///     (VI) Không lấy được khóa account kịp giờ; không có gì được ghi.
    /// </exception>
    Task RecalculateAsync(Guid accountId, DateTime dueAt, CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Counts a failed run on the mark: failures 1 to 5 are retried after 10, 20, 40, 80 and 160 seconds, the
    ///     sixth sets the error status. Does nothing under the same conditions as <see cref="RecalculateAsync" />.<br />
    ///     (VI) Ghi một lượt tính lỗi vào dấu: lỗi lần 1 đến 5 được thử lại sau 10, 20, 40, 80 và 160 giây, lần thứ sáu
    ///     đặt trạng thái lỗi. Không làm gì trong cùng các điều kiện như <see cref="RecalculateAsync" />.
    /// </summary>
    /// <param name="accountId">(EN) The account whose run failed.<br />(VI) Account có lượt tính lỗi.</param>
    /// <param name="dueAt">(EN) The due time of the failed run.<br />(VI) Thời điểm đến hạn của lượt tính lỗi.</param>
    /// <param name="cancellationToken">(EN) Cancels the write.<br />(VI) Hủy thao tác ghi.</param>
    Task RecordFailureAsync(Guid accountId, DateTime dueAt, CancellationToken cancellationToken = default);
}
