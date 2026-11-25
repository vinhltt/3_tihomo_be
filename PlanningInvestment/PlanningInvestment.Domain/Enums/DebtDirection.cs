namespace PlanningInvestment.Domain.Enums;

/// <summary>
///     Represents who owes whom. (EN)<br />
///     Biểu thị ai nợ ai. (VI)
/// </summary>
public enum DebtDirection
{
    /// <summary>
    ///     The owner borrowed the money. (EN)<br />
    ///     Chủ khoản đi vay. (VI)
    /// </summary>
    Borrow = 0,

    /// <summary>
    ///     The owner lent the money. (EN)<br />
    ///     Chủ khoản cho vay. (VI)
    /// </summary>
    Lend = 1
}
