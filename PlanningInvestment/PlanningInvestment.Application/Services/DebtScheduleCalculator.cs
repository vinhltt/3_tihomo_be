using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Services;

/// <summary>
///     Calculates monthly installments. Amounts keep two decimals, and the last installment takes the difference, so the
///     principal always adds up to the balance. (EN)<br />
///     Tính các kỳ hằng tháng. Số tiền lấy hai chữ số thập phân, kỳ cuối nhận phần chênh, nên tổng gốc luôn bằng dư nợ. (VI)
/// </summary>
public static class DebtScheduleCalculator
{
    /// <summary>
    ///     Largest number of installments. (EN)<br />
    ///     Số kỳ lớn nhất. (VI)
    /// </summary>
    public const int MaxInstallments = 2400;

    private const decimal SmallestInstallment = 0.01m;

    /// <summary>
    ///     Calculates the installments that pay off the balance. (EN)<br />
    ///     Tính các kỳ trả hết dư nợ. (VI)
    /// </summary>
    public static IReadOnlyList<CoreFinanceInstallmentAmounts> Calculate(decimal balance, decimal? annualRate,
        DebtScheduleMethod method, int count)
    {
        if (count is < 1 or > MaxInstallments)
            throw DebtRuleException.Invalid(
                $"InstallmentCount must be from 1 to {MaxInstallments} / Số kỳ phải từ 1 đến {MaxInstallments}");
        var rate = DebtMoneyRules.RequireRate(annualRate) ?? 0;

        try
        {
            // Without interest both methods are the same.
            decimal? payment = method == DebtScheduleMethod.EqualPayment && rate > 0 ? Payment(balance, rate, count) : null;
            var principals = payment is { } exact ? EqualPayments(exact, rate, count) : EqualPrincipals(balance, count);
            var installments = new List<CoreFinanceInstallmentAmounts>(count);
            var remaining = balance;
            for (var i = 0; i < count; i++)
            {
                var last = i == count - 1;
                var principal = last ? remaining : principals[i];
                var interest = payment is { } total && !last ? Round(total) - principal : Round(remaining * rate / 1200);
                if (principal < 0 || interest < 0 || principal + interest < SmallestInstallment) throw TooSmall();
                installments.Add(new CoreFinanceInstallmentAmounts(principal, interest));
                remaining -= principal;
            }

            return installments;
        }
        catch (OverflowException)
        {
            throw DebtRuleException.Invalid("The amounts are too large to calculate / Số tiền quá lớn để tính");
        }
    }

    private static decimal[] EqualPrincipals(decimal balance, int count)
    {
        var principals = new decimal[count];
        Array.Fill(principals, Round(balance / count));
        return principals;
    }

    // The principal of installment k is payment × v^(n−k+1). Subtracting a rounded payment from a balance again and again
    // would instead multiply its rounding error by (1+r)^n, which breaks long schedules.
    private static decimal[] EqualPayments(decimal payment, decimal rate, int count)
    {
        var discount = Discount(rate);
        var principals = new decimal[count];
        var factor = 1m;
        for (var i = count - 1; i >= 0; i--)
        {
            factor *= discount;
            principals[i] = Round(payment * factor);
        }

        return principals;
    }

    // v^n goes to zero where (1+r)^n would overflow.
    private static decimal Payment(decimal balance, decimal rate, int count)
    {
        var discount = Discount(rate);
        var factor = 1m;
        for (var i = 0; i < count; i++) factor *= discount;
        return balance * rate / 1200 / (1 - factor);
    }

    private static decimal Discount(decimal rate) => 1 / (1 + rate / 1200);

    private static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    private static DebtRuleException TooSmall() => DebtRuleException.Invalid(
        "The balance is too small for this number of installments; use fewer / Dư nợ quá nhỏ so với số kỳ này; hãy giảm số kỳ");
}
