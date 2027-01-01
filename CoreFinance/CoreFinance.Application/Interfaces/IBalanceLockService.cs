using CoreFinance.Application.DTOs.Account;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;
using Shared.Contracts.Exceptions;

namespace CoreFinance.Application.Interfaces;

/// <summary>
///     (EN) Balance lock of the accounts of the current owner: the only writer of the locked flags of the transactions
///     and of the marker of the account. Both operations run in one database transaction under the account lock, so a
///     refusal changes nothing.<br />
///     (VI) Khóa số dư các account của owner hiện tại: nơi duy nhất ghi cờ khóa của giao dịch và mốc của account. Cả
///     hai thao tác chạy trong một transaction cơ sở dữ liệu dưới khóa account, nên bị từ chối thì không đổi gì.
/// </summary>
public interface IBalanceLockService
{
    /// <summary>
    ///     (EN) Locks every transaction of the account up to the target and moves the marker to it. Nothing changes when
    ///     the target is the marker already, whatever the version.<br />
    ///     (VI) Khóa mọi giao dịch của account tới giao dịch đích và dời mốc tới đó. Đích đã là mốc thì không đổi gì, dù
    ///     version là gì.
    /// </summary>
    /// <param name="accountId">(EN) The account.<br />(VI) Account.</param>
    /// <param name="transactionId">(EN) The transaction to lock to.<br />(VI) Giao dịch cần khóa tới.</param>
    /// <param name="request">(EN) The version the client saw.<br />(VI) Version client đã thấy.</param>
    /// <param name="cancellationToken">(EN) Cancels the lock.<br />(VI) Hủy việc khóa.</param>
    /// <exception cref="EntityNotFoundException">
    ///     (EN) The account or the transaction of it cannot be reached.<br />
    ///     (VI) Không tới được account hoặc giao dịch của account.
    /// </exception>
    /// <exception cref="ValidationException">
    ///     (EN) The version is missing.<br />(VI) Thiếu version.
    /// </exception>
    /// <exception cref="BalanceLockException">
    ///     (EN) The target is before the marker or has changed, the recalculation of the region has failed, a balance is
    ///     pending, missing or different from the statement balance, or, on a credit card, an available limit differs from
    ///     the one the bank reported (checked after the balances; a row without one of the two numbers is skipped). A
    ///     changed target is refused before any flag is written.<br />
    ///     (VI) Đích đứng trước mốc hoặc đã đổi, việc tính lại đoạn cần khóa đã lỗi, số dư đang chờ tính, trống hoặc lệch
    ///     số sao kê, hoặc với thẻ tín dụng, số khả dụng lệch số ngân hàng báo (kiểm sau số dư; dòng thiếu một trong hai
    ///     số được bỏ qua). Đích đã đổi bị từ chối trước khi ghi cờ.
    /// </exception>
    /// <exception cref="ResourceLockTimeoutException">
    ///     (EN) The account is busy.<br />(VI) Account đang bận.
    /// </exception>
    Task LockAsync(Guid accountId, Guid transactionId, BalanceLockRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     (EN) Moves the marker back to a locked transaction and unlocks the ones after it; without one, unlocks all.<br />
    ///     (VI) Dời mốc lùi về một giao dịch đang khóa và mở các giao dịch sau nó; không gửi thì mở toàn bộ.
    /// </summary>
    /// <param name="accountId">(EN) The account.<br />(VI) Account.</param>
    /// <param name="request">(EN) The new last locked transaction.<br />(VI) Giao dịch khóa cuối mới.</param>
    /// <param name="cancellationToken">(EN) Cancels the unlock.<br />(VI) Hủy việc mở khóa.</param>
    /// <exception cref="EntityNotFoundException">
    ///     (EN) The account or the transaction of it cannot be reached.<br />
    ///     (VI) Không tới được account hoặc giao dịch của account.
    /// </exception>
    /// <exception cref="BalanceLockException">
    ///     (EN) The transaction is not locked.<br />(VI) Giao dịch không ở trạng thái khóa.
    /// </exception>
    /// <exception cref="ResourceLockTimeoutException">
    ///     (EN) The account is busy.<br />(VI) Account đang bận.
    /// </exception>
    Task UnlockAsync(Guid accountId, BalanceUnlockRequest request, CancellationToken cancellationToken = default);
}
