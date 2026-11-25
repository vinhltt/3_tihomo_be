using System.Globalization;
using FluentAssertions;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Application.Services;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Tests;

/// <summary>
///     Amounts of the installments. (EN)<br />
///     Số tiền các kỳ. (VI)
/// </summary>
public class DebtScheduleCalculatorTests
{
    private const decimal MaxAmount = 9_999_999_999_999_999.99m;

    [Fact]
    public void Equal_Principal_Should_Pay_Ten_Million_A_Month_And_Interest_On_What_Is_Left()
    {
        var installments = DebtScheduleCalculator.Calculate(120_000_000m, 12m, DebtScheduleMethod.EqualPrincipal, 12);

        installments.Should().Equal(Enumerable.Range(0, 12)
            .Select(i => new CoreFinanceInstallmentAmounts(10_000_000m, (120_000_000m - 10_000_000m * i) * 0.01m)));
        (installments[0].Interest, installments[11].Interest).Should().Be((1_200_000m, 100_000m));
        installments.Sum(i => i.Principal).Should().Be(120_000_000m);
    }

    [Fact]
    public void Equal_Payment_Should_Pay_The_Same_Total_A_Month_And_Interest_On_What_Is_Left()
    {
        var installments = DebtScheduleCalculator.Calculate(120_000_000m, 12m, DebtScheduleMethod.EqualPayment, 12);

        installments.Sum(i => i.Principal).Should().Be(120_000_000m);
        installments.Take(11).Select(Total).Should().OnlyContain(total => total == 10_661_854.64m);
        Total(installments[11]).Should().BeApproximately(10_661_854.64m, 0.12m);
        ShouldFollowTheFormula(installments, 120_000_000m, 12m, 0.01m);
    }

    [Theory]
    [InlineData(DebtScheduleMethod.EqualPrincipal, null)]
    [InlineData(DebtScheduleMethod.EqualPrincipal, "0")]
    [InlineData(DebtScheduleMethod.EqualPayment, null)]
    [InlineData(DebtScheduleMethod.EqualPayment, "0")]
    public void Without_Interest_Both_Methods_Should_Split_The_Principal_Evenly(DebtScheduleMethod method, string? rate)
    {
        DebtScheduleCalculator.Calculate(100m, Rate(rate), method, 3).Should().Equal(
            new CoreFinanceInstallmentAmounts(33.33m, 0), new CoreFinanceInstallmentAmounts(33.33m, 0), new CoreFinanceInstallmentAmounts(33.34m, 0));
        DebtScheduleCalculator.Calculate(200m, Rate(rate), method, 3).Select(i => i.Principal).Should().Equal(66.67m, 66.67m, 66.66m);
        DebtScheduleCalculator.Calculate(100.05m, Rate(rate), method, 2).Select(i => i.Principal).Should().Equal(50.03m, 50.02m);
        DebtScheduleCalculator.Calculate(120_000_000m, Rate(rate), method, 12).Should().OnlyContain(i => i.Principal == 10_000_000m && i.Interest == 0);
    }

    [Theory]
    [InlineData(DebtScheduleMethod.EqualPrincipal)]
    [InlineData(DebtScheduleMethod.EqualPayment)]
    public void One_Installment_Should_Pay_Everything(DebtScheduleMethod method)
    {
        DebtScheduleCalculator.Calculate(120_000_000m, 12m, method, 1).Should().Equal(new CoreFinanceInstallmentAmounts(120_000_000m, 1_200_000m));
        DebtScheduleCalculator.Calculate(0.01m, null, method, 1).Should().Equal(new CoreFinanceInstallmentAmounts(0.01m, 0));
    }

    public static TheoryData<DebtScheduleMethod, string, int> Schedules()
    {
        var schedules = new TheoryData<DebtScheduleMethod, string, int>();
        foreach (var method in Enum.GetValues<DebtScheduleMethod>())
        foreach (var rate in new[] { "0.01", "1", "5", "8.75", "12", "24", "36", "60", "99.99", "100" })
        foreach (var count in new[] { 1, 2, 12, 240, 360, 600, 601, 900, 1600, 1700, 2400 })
            schedules.Add(method, rate, count);
        return schedules;
    }

    [Theory]
    [MemberData(nameof(Schedules))]
    public void Every_Schedule_Should_Add_Up_And_Stay_Even_However_Long_It_Is(DebtScheduleMethod method, string rate, int count)
    {
        foreach (var balance in new[] { 120_000_000m, 87_654_321.09m, MaxAmount })
        {
            var installments = DebtScheduleCalculator.Calculate(balance, Rate(rate), method, count);

            installments.Should().HaveCount(count);
            installments.Sum(i => i.Principal).Should().Be(balance);
            installments.Should().OnlyContain(i => i.Principal >= 0 && i.Interest >= 0 && Total(i) >= 0.01m
                                                   && decimal.Round(i.Principal, 2) == i.Principal && decimal.Round(i.Interest, 2) == i.Interest);
            var even = installments.Take(count - 1).Select(i => method == DebtScheduleMethod.EqualPayment ? Total(i) : i.Principal).Distinct().ToList();
            even.Count.Should().BeLessThanOrEqualTo(1, "only the last installment takes the difference");
            foreach (var amount in even)
                (method == DebtScheduleMethod.EqualPayment ? Total(installments[^1]) : installments[^1].Principal)
                    .Should().BeApproximately(amount, 0.01m * count, "the difference is rounding, not a second loan");
            ShouldFollowTheFormula(installments, balance, Rate(rate)!.Value, method == DebtScheduleMethod.EqualPrincipal ? 0.005m : 0.02m);
        }
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2401)]
    [InlineData(int.MaxValue)]
    public void Calculate_Should_Refuse_A_Number_Of_Installments_Out_Of_Range(int count)
    {
        foreach (var method in Enum.GetValues<DebtScheduleMethod>())
            ShouldBeInvalid(() => DebtScheduleCalculator.Calculate(120_000_000m, 12m, method, count));
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("100.01")]
    [InlineData("8.755")]
    [InlineData("79228162514264337593543950335")]
    public void Calculate_Should_Refuse_A_Rate_Out_Of_Range(string rate)
    {
        foreach (var method in Enum.GetValues<DebtScheduleMethod>())
            ShouldBeInvalid(() => DebtScheduleCalculator.Calculate(120_000_000m, Rate(rate), method, 12));
    }

    [Theory]
    [InlineData("0", 1)]
    [InlineData("0.01", 2)]
    [InlineData("0.05", 12)]
    [InlineData("1", 2400)]
    public void Calculate_Should_Refuse_Installments_Below_One_Cent(string balance, int count)
    {
        foreach (var method in Enum.GetValues<DebtScheduleMethod>())
            ShouldBeInvalid(() => DebtScheduleCalculator.Calculate(Rate(balance)!.Value, null, method, count), "use fewer");
    }

    [Fact]
    public void Calculate_Should_Refuse_And_Not_Fail_When_The_Numbers_Overflow()
    {
        ShouldBeInvalid(() => DebtScheduleCalculator.Calculate(decimal.MaxValue, 100m, DebtScheduleMethod.EqualPayment, 12));
        ShouldBeInvalid(() => DebtScheduleCalculator.Calculate(decimal.MaxValue, 100m, DebtScheduleMethod.EqualPrincipal, 12));
    }

    private static void ShouldFollowTheFormula(IReadOnlyList<CoreFinanceInstallmentAmounts> installments, decimal balance, decimal rate,
        decimal tolerance)
    {
        var remaining = balance;
        foreach (var installment in installments)
        {
            installment.Interest.Should().BeApproximately(remaining * rate / 1200, tolerance);
            remaining -= installment.Principal;
        }

        remaining.Should().Be(0);
    }

    private static void ShouldBeInvalid(Action act, string message = "/")
    {
        var refusal = act.Should().Throw<DebtRuleException>().Which;
        refusal.Code.Should().Be(DebtErrorCodes.InvalidRequest);
        refusal.Message.Should().Contain(message);
    }

    private static decimal Total(CoreFinanceInstallmentAmounts installment) => installment.Principal + installment.Interest;

    private static decimal? Rate(string? value) => value == null ? null : decimal.Parse(value, CultureInfo.InvariantCulture);
}
