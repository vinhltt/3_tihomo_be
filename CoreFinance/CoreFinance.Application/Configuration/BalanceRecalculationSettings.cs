namespace CoreFinance.Application.Configuration;

/// <summary>
///     (EN) Balance recalculation settings (section "BalanceRecalculation").<br />
///     (VI) Cấu hình tính lại số dư (section "BalanceRecalculation").
/// </summary>
public class BalanceRecalculationSettings
{
    /// <summary>
    ///     (EN) Configuration section name.<br />
    ///     (VI) Tên section cấu hình.
    /// </summary>
    public const string SectionName = "BalanceRecalculation";

    /// <summary>
    ///     (EN) Whether the background worker recalculates marked accounts. Writes keep marking them while it is off.<br />
    ///     (VI) Worker nền có tính lại các account được đánh dấu hay không. Khi tắt, thao tác ghi vẫn đánh dấu.
    /// </summary>
    public bool Enabled { get; set; }
}
