namespace PlanningInvestment.Domain.Enums;

/// <summary>
///     Represents how installments are calculated. (EN)<br />
///     Biểu thị cách tính các kỳ. (VI)
/// </summary>
public enum DebtScheduleMethod
{
    /// <summary>
    ///     The same principal every installment. (EN)<br />
    ///     Gốc đều mỗi kỳ. (VI)
    /// </summary>
    EqualPrincipal = 0,

    /// <summary>
    ///     The same total every installment. (EN)<br />
    ///     Tổng trả đều mỗi kỳ. (VI)
    /// </summary>
    EqualPayment = 1
}
