namespace CoreFinance.Application.DTOs.Account;

/// <summary>
///     (EN) One account with its lock information; every field of it is null while nothing is locked. Lists carry
///     <see cref="AccountViewModel" />, so that a missing field is not read there as "not locked".<br />
///     (VI) Một account kèm thông tin khóa; mọi field khóa là null khi chưa khóa gì. Danh sách trả
///     <see cref="AccountViewModel" />, để field vắng mặt ở đó không bị hiểu là "chưa khóa".
/// </summary>
public class AccountDetailViewModel : AccountViewModel
{
    /// <summary>
    ///     (EN) The last transaction of the locked region.<br />
    ///     (VI) Giao dịch cuối của đoạn đã khóa.
    /// </summary>
    public Guid? LastLockedTransactionId { get; set; }

    /// <summary>
    ///     (EN) The date and time of that transaction.<br />
    ///     (VI) Ngày giờ của giao dịch đó.
    /// </summary>
    public DateTime? LastLockedDate { get; set; }

    /// <summary>
    ///     (EN) The balance of the account after that transaction.<br />
    ///     (VI) Số dư của account sau giao dịch đó.
    /// </summary>
    public decimal? LastLockedBalance { get; set; }
}
