namespace CoreFinance.Application.DTOs.Account;

/// <summary>
///     (EN) Form of an unlock request.<br />
///     (VI) Form của yêu cầu mở khóa.
/// </summary>
public class BalanceUnlockRequest
{
    /// <summary>
    ///     (EN) The locked transaction that becomes the last locked one; null unlocks every transaction.<br />
    ///     (VI) Giao dịch đang khóa sẽ thành giao dịch khóa cuối; null là mở mọi giao dịch.
    /// </summary>
    public Guid? TransactionId { get; set; }
}
