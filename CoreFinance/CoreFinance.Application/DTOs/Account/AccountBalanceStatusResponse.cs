using CoreFinance.Domain.Enums;

namespace CoreFinance.Application.DTOs.Account;

/// <summary>
///     (EN) The balance recalculation status of an account, returned by the two balance endpoints.<br />
///     (VI) Trạng thái tính lại số dư của một account, do hai endpoint số dư trả về.
/// </summary>
public class AccountBalanceStatusResponse
{
    /// <summary>
    ///     (EN) UpToDate, Pending or Error. While it is not UpToDate the stored balances are the old ones.<br />
    ///     (VI) UpToDate, Pending hoặc Error. Khi chưa phải UpToDate thì số dư đang lưu là số cũ.
    /// </summary>
    public BalanceRecalculationStatus Status { get; set; }
}
