namespace CoreFinance.Application.DTOs.Account;

/// <summary>
///     (EN) Form of a lock to request.<br />
///     (VI) Form của yêu cầu lock to.
/// </summary>
public class BalanceLockRequest
{
    /// <summary>
    ///     (EN) The version of the target transaction as the client read it.<br />
    ///     (VI) Version của giao dịch đích mà client đã đọc.
    /// </summary>
    public uint? Version { get; set; }
}
