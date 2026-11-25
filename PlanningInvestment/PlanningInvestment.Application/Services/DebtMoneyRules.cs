using PlanningInvestment.Application.Exceptions;

namespace PlanningInvestment.Application.Services;

/// <summary>
///     Money and rate rules. A value with too many decimals is refused, never rounded, and a value the columns cannot hold
///     is refused before it reaches them. (EN)<br />
///     Quy tắc về số tiền và lãi suất. Giá trị có quá nhiều chữ số thập phân bị từ chối, không làm tròn, và giá trị vượt cột
///     bị từ chối trước khi tới cột. (VI)
/// </summary>
public static class DebtMoneyRules
{
    /// <summary>
    ///     Largest amount of a decimal(18,2) column. (EN)<br />
    ///     Số tiền lớn nhất của cột decimal(18,2). (VI)
    /// </summary>
    public const decimal MaxAmount = 9_999_999_999_999_999.99m;

    private const decimal MaxRate = 100m;

    /// <summary>
    ///     Requires an amount above zero. (EN)<br />
    ///     Bắt buộc số tiền lớn hơn 0. (VI)
    /// </summary>
    public static decimal RequirePositive(decimal? amount, string field) =>
        amount is > 0
            ? RequireAmount(amount.Value, field)
            : throw DebtRuleException.Invalid($"{field} must be greater than 0 / {field} phải lớn hơn 0");

    /// <summary>
    ///     Requires an amount that the columns hold exactly. (EN)<br />
    ///     Bắt buộc số tiền lưu được chính xác. (VI)
    /// </summary>
    public static decimal RequireAmount(decimal amount, string field)
    {
        if (amount < 0) throw DebtRuleException.Invalid($"{field} must not be negative / {field} không được âm");
        if (amount > MaxAmount) throw DebtRuleException.Invalid($"{field} is too large / {field} quá lớn");
        if (!HasTwoDecimals(amount))
            throw DebtRuleException.Invalid($"{field} allows at most 2 decimals / {field} tối đa 2 chữ số thập phân");
        return amount;
    }

    /// <summary>
    ///     Requires an initial balance above zero and not above the original amount. (EN)<br />
    ///     Bắt buộc dư nợ ban đầu lớn hơn 0 và không lớn hơn số gốc. (VI)
    /// </summary>
    public static decimal RequireInitialBalance(decimal initialBalance, decimal originalAmount) =>
        RequirePositive(initialBalance, "InitialBalance") <= originalAmount
            ? initialBalance
            : throw DebtRuleException.Invalid(
                "InitialBalance must not exceed OriginalAmount / Dư nợ ban đầu không được lớn hơn số gốc");

    /// <summary>
    ///     Requires an annual rate from 0 to 100 with at most two decimals. (EN)<br />
    ///     Bắt buộc lãi suất năm từ 0 đến 100, tối đa hai chữ số thập phân. (VI)
    /// </summary>
    public static decimal? RequireRate(decimal? rate) =>
        rate is null || (rate is >= 0 and <= MaxRate && HasTwoDecimals(rate.Value))
            ? rate
            : throw DebtRuleException.Invalid(
                "InterestRate must be from 0 to 100 with at most 2 decimals / Lãi suất phải từ 0 đến 100, tối đa 2 chữ số thập phân");

    private static bool HasTwoDecimals(decimal value) => decimal.Round(value, 2) == value;
}
