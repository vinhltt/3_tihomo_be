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
    ///     (EN) Whether marked accounts are recalculated, by the background worker or on request. Writes keep marking them
    ///     while it is off.<br />
    ///     (VI) Có tính lại các account được đánh dấu hay không, do worker nền hoặc theo yêu cầu. Khi tắt, thao tác ghi vẫn
    ///     đánh dấu.
    /// </summary>
    public bool Enabled { get; set; }
}
