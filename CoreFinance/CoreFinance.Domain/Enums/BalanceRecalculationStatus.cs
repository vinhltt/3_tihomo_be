namespace CoreFinance.Domain.Enums;

/// <summary>
///     State of the balance recalculation of an account (EN)<br />
///     Trạng thái tính lại số dư của một account (VI)
/// </summary>
public enum BalanceRecalculationStatus
{
    /// <summary>
    ///     Balances are up to date (EN)<br />
    ///     Số dư đã cập nhật (VI)
    /// </summary>
    UpToDate = 0,

    /// <summary>
    ///     Waiting to be recalculated (EN)<br />
    ///     Đang chờ tính lại (VI)
    /// </summary>
    Pending = 1,

    /// <summary>
    ///     Recalculation stopped after repeated failures (EN)<br />
    ///     Việc tính đã dừng sau nhiều lần lỗi (VI)
    /// </summary>
    Error = 2
}
