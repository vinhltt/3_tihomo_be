using CoreFinance.Application.DTOs.Account;

namespace CoreFinance.Application.Interfaces;

/// <summary>
///     (EN) Balance recalculation of the accounts of the current owner: running a mark (the calculation itself or the
///     record of its failure), requesting a recalculation and reading its status. Every write uses its own database
///     transaction under the account lock.<br />
///     (VI) Tính lại số dư các account của owner hiện tại: chạy một dấu (việc tính hoặc việc ghi nhận lỗi của nó), yêu cầu
///     tính lại và đọc trạng thái. Mỗi thao tác ghi dùng một transaction cơ sở dữ liệu riêng dưới khóa account.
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

    /// <summary>
    ///     (EN) Marks the account for recalculation from one of its transactions, due now without the quiet time, and
    ///     returns without calculating. An earlier position of an unfinished mark is kept and its failures are cleared, so a
    ///     stopped account runs again. A soft-deleted account of the owner is accepted.<br />
    ///     (VI) Đánh dấu account cần tính lại từ một giao dịch của nó, đến hạn ngay không chờ khoảng lặng, và trả về mà chưa
    ///     tính. Vị trí sớm hơn của dấu chưa xong được giữ và số lần lỗi được xóa, nên account đã dừng được chạy lại. Chấp
    ///     nhận account đã xóa mềm của owner.
    /// </summary>
    /// <param name="accountId">(EN) The account to recalculate.<br />(VI) Account cần tính lại.</param>
    /// <param name="transactionId">
    ///     (EN) A transaction of that account; its date is the position.<br />
    ///     (VI) Một giao dịch của account đó; ngày của nó là vị trí.
    /// </param>
    /// <param name="cancellationToken">(EN) Cancels the request.<br />(VI) Hủy yêu cầu.</param>
    /// <returns>(EN) The status after the request, Pending.<br />(VI) Trạng thái sau yêu cầu, Pending.</returns>
    /// <exception cref="Shared.Contracts.Exceptions.EntityNotFoundException">
    ///     (EN) The account or the transaction is missing or foreign, or the transaction is deleted or belongs to another
    ///     account; the cases are not told apart.<br />
    ///     (VI) Account hoặc giao dịch không tồn tại hoặc của người khác, hoặc giao dịch đã xóa hay thuộc account khác; các
    ///     trường hợp không phân biệt.
    /// </exception>
    /// <exception cref="CoreFinance.Application.Exceptions.BalanceRecalculationDisabledException">
    ///     (EN) Recalculation is switched off; the mark is unchanged.<br />(VI) Việc tính lại đang tắt; dấu không đổi.
    /// </exception>
    /// <exception cref="CoreFinance.Domain.UnitOfWorks.ResourceLockTimeoutException">
    ///     (EN) The account lock was not granted in time; nothing was written.<br />
    ///     (VI) Không lấy được khóa account kịp giờ; không có gì được ghi.
    /// </exception>
    Task<AccountBalanceStatusResponse> RequestRecalculationAsync(Guid accountId, Guid transactionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Reads the recalculation status of an account, a soft-deleted one included; an account without a mark is
    ///     UpToDate. It works with recalculation switched off, and then a written account stays Pending.<br />
    ///     (VI) Đọc trạng thái tính lại của một account, kể cả account đã xóa mềm; account không có dấu là UpToDate. Vẫn đọc
    ///     được khi việc tính lại đang tắt, và khi đó account đã có lần ghi ở mãi trạng thái Pending.
    /// </summary>
    /// <param name="accountId">(EN) The account to read.<br />(VI) Account cần đọc.</param>
    /// <param name="cancellationToken">(EN) Cancels the read.<br />(VI) Hủy thao tác đọc.</param>
    /// <returns>(EN) The status of the account.<br />(VI) Trạng thái của account.</returns>
    /// <exception cref="Shared.Contracts.Exceptions.EntityNotFoundException">
    ///     (EN) The account is missing or foreign.<br />(VI) Account không tồn tại hoặc của người khác.
    /// </exception>
    Task<AccountBalanceStatusResponse> GetStatusAsync(Guid accountId, CancellationToken cancellationToken = default);
}
