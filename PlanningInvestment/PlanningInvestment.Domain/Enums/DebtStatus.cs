namespace PlanningInvestment.Domain.Enums;

/// <summary>
///     Represents the lifecycle status of a debt. (EN)<br />
///     Biểu thị trạng thái vòng đời của khoản nợ. (VI)
/// </summary>
public enum DebtStatus
{
    /// <summary>
    ///     The disbursement outcome is unknown. (EN)<br />
    ///     Chưa rõ kết quả giải ngân. (VI)
    /// </summary>
    Provisioning = 0,

    /// <summary>
    ///     The debt accepts payments. (EN)<br />
    ///     Khoản nhận thanh toán. (VI)
    /// </summary>
    Active = 1,

    /// <summary>
    ///     The balance reached zero. (EN)<br />
    ///     Dư nợ đã về 0. (VI)
    /// </summary>
    Settled = 2,

    /// <summary>
    ///     The owner closed the debt for good. (EN)<br />
    ///     Chủ khoản đã đóng khoản, không mở lại. (VI)
    /// </summary>
    Closed = 3
}
