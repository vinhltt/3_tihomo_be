using System.Diagnostics;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Tests.Integration;

/// <summary>
///     The schedule of a debt on the real host, with the real CoreFinance of the running stack behind it. (EN)<br />
///     Lịch trả góp của khoản nợ trên host thật, với CoreFinance thật của stack đang chạy phía sau. (VI)
/// </summary>
[Trait("Category", "Characterization")]
public class DebtScheduleIntegrationTests
{
    // ------------------------------------------------------------------ create

    [Theory]
    [InlineData("EqualPrincipal")]
    [InlineData("EqualPayment")]
    public async Task Create_Should_Store_The_Calculated_Installments_In_CoreFinance(string method)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 120_000_000m, 12m);

        var reply = await ScheduleAsync(user, debt, NewSchedule(12, method: method));

        reply.Status.Should().Be(HttpStatusCode.Created, reply.Body.ToString());
        reply.Body.Number("version").Should().Be(1);
        var installments = await InstallmentsAsync(user, debt);
        reply.Body.GetProperty("installments").ToString().Should().Be(JsonSerializer.Serialize(installments));
        installments.Should().HaveCount(12);
        installments.Sum(i => i.Number("principal")).Should().Be(120_000_000m);
        installments[0].Number("interest").Should().Be(1_200_000m);
        installments.Select(i => i.Number("amount")).Should().Equal(installments.Select(i => i.Number("principal") + i.Number("interest")));
        if (method == "EqualPrincipal") installments.Should().OnlyContain(i => i.Number("principal") == 10_000_000m);
        else installments.Take(11).Should().OnlyContain(i => i.Number("amount") == 10_661_854.64m);
        installments.Select(i => i.Number("installmentNo")).Should().Equal(Enumerable.Range(1, 12).Select(i => (decimal)i));
        installments.Should().OnlyContain(i => i.Text("status") == "Pending" && i.Number("scheduleVersion") == 1
                                                                            && !i.Flag("isAdjusted") && i.IsNull("payment"));
        var stored = (await user.GetAsync($"/{debt}")).Body;
        (stored.Number("scheduleVersion"), stored.Text("scheduleMethod"), stored.Text("pendingOperation")).Should().Be((1m, method, "None"));
        (await PendingRequestAsync(world, debt)).Should().BeNull();
        (await user.CoreLabelsAsync(debt)).Should().Equal("Loan / Party");
    }

    [Fact]
    public async Task Create_Should_Keep_The_Day_Of_The_Month_And_Use_The_Last_Day_Of_Short_Months()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);

        await ScheduledAsync(user, debt, NewSchedule(5, "2026-01-31"));

        (await InstallmentsAsync(user, debt)).Select(i => i.Text("dueDate"))
            .Should().Equal("2026-01-31", "2026-02-28", "2026-03-31", "2026-04-30", "2026-05-31");
    }

    [Fact]
    public async Task Create_Should_Leave_Out_The_Principal_That_Waits_To_Be_Synced()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        await world.AddPaymentAsync(user, debt, DebtPaymentStatus.Pending);

        await ScheduledAsync(user, debt, NewSchedule(3));

        (await InstallmentsAsync(user, debt)).Select(i => i.Number("principal")).Should().Equal(300m, 300m, 300m);
    }

    [Fact]
    public async Task Create_Should_Be_Refused_When_The_Debt_Already_Has_A_Schedule()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        await ScheduledAsync(user, debt, NewSchedule(2));
        var before = await InstallmentsAsync(user, debt);

        var refusal = await ScheduleAsync(user, debt, NewSchedule(4));

        refusal.ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.ScheduleExists);
        refusal.Body.Text("message").Should().Contain("recalculate");
        (await InstallmentsAsync(user, debt)).Select(i => i.ToString()).Should().Equal(before.Select(i => i.ToString()));
    }

    [Fact]
    public async Task Create_Should_Store_2400_Installments_Within_The_Timeout()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 120_000_000m, 100m);
        var clock = Stopwatch.StartNew();

        await ScheduledAsync(user, debt, NewSchedule(2400, method: "EqualPayment"));

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
        var installments = await InstallmentsAsync(user, debt);
        installments.Should().HaveCount(2400);
        installments.Sum(i => i.Number("principal")).Should().Be(120_000_000m);
        (await RecalculateAsync(user, debt, NewRecalculation(601, 1))).Status.Should().Be(HttpStatusCode.OK);
        (await InstallmentsAsync(user, debt)).Should().HaveCount(601);
    }

    public static TheoryData<string, string> InvalidSchedules() => new()
    {
        { "method", "null" }, { "method", "9" }, { "method", "\"Magic\"" },
        { "firstDueDate", "null" }, { "firstDueDate", "\"2026-02-30\"" }, { "firstDueDate", "\"0001-01-01\"" },
        { "firstDueDate", "\"9999-12-31\"" }, { "firstDueDate", "\"9998-06-01\"" },
        { "installmentCount", "null" }, { "installmentCount", "0" }, { "installmentCount", "-1" }, { "installmentCount", "2401" },
        { "installmentCount", "2147483647" }, { "installmentCount", "1.5" }, { "installmentCount", "99999999999" }
    };

    [Theory]
    [MemberData(nameof(InvalidSchedules))]
    public async Task Create_Should_Return_400_And_Store_Nothing_When_A_Value_Is_Invalid(string field, string json)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 120_000_000m, 12m);
        var before = await world.RowAsync(debt);

        (await ScheduleAsync(user, debt, NewSchedule(24).With(field, Json(json)))).ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);

        (await world.RowAsync(debt)).Should().Be(before);
        world.Faults.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_Should_Ask_For_Fewer_Installments_When_One_Would_Be_Below_A_Cent()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 0.05m);

        var refusal = await ScheduleAsync(user, debt, NewSchedule(12));

        refusal.ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);
        refusal.Body.Text("message").Should().Contain("use fewer");
        await ScheduledAsync(user, debt, NewSchedule(5));
    }

    // ------------------------------------------------------------------ adjust

    [Fact]
    public async Task Adjust_Should_Keep_The_First_Expected_Amounts_And_Leave_The_Others_Alone()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 120_000_000m, 12m);
        await ScheduledAsync(user, debt, NewSchedule(12));
        var before = await InstallmentsAsync(user, debt);
        var third = before[2].Id();

        var adjusted = await AdjustAsync(user, debt, third, NewAdjustment(10_000_000m, 950_000m, " Lãi thực tế "));
        adjusted.Status.Should().Be(HttpStatusCode.OK, adjusted.Body.ToString());
        (adjusted.Body.Number("principal"), adjusted.Body.Number("interest"), adjusted.Body.Number("amount"), adjusted.Body.Text("adjustmentReason"))
            .Should().Be((10_000_000m, 950_000m, 10_950_000m, "Lãi thực tế"));
        (adjusted.Body.Number("originalPrincipal"), adjusted.Body.Number("originalInterest"), adjusted.Body.Flag("isAdjusted"))
            .Should().Be((10_000_000m, 1_000_000m, true));
        var again = (await AdjustAsync(user, debt, third, NewAdjustment(9_000_000m, 0m, "Again"))).Body;
        (again.Number("principal"), again.Number("interest"), again.Number("originalInterest")).Should().Be((9_000_000m, 0m, 1_000_000m));

        var after = await InstallmentsAsync(user, debt);
        (after[2].Number("principal"), after[2].Number("interest"), after[2].Number("amount"), after[2].Text("adjustmentReason"))
            .Should().Be((9_000_000m, 0m, 9_000_000m, "Again"));
        (after[2].Number("originalPrincipal"), after[2].Number("originalInterest"), after[2].Flag("isAdjusted"))
            .Should().Be((10_000_000m, 1_000_000m, true));
        after.Where((_, i) => i != 2).Select(i => i.ToString()).Should().Equal(before.Where((_, i) => i != 2).Select(i => i.ToString()));
        (await user.GetAsync($"/{debt}")).Body.Number("currentBalance").Should().Be(120_000_000m);
    }

    [Fact]
    public async Task Adjust_Should_Be_Refused_When_The_Installment_Or_A_Value_Does_Not_Fit()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser user = world.NewUser(), stranger = world.NewUser();
        Guid debt = await NewDebtAsync(user, 1000m), otherDebt = await NewDebtAsync(user, 1000m);
        await ScheduledAsync(user, debt, NewSchedule(2));
        await ScheduledAsync(user, otherDebt, NewSchedule(2));
        var installments = await InstallmentsAsync(user, debt);
        Guid paid = installments[0].Id(), pending = installments[1].Id();
        await PayAsync(user, debt, await user.CreateAccountAsync(), 500m, 0m, paid);

        foreach (var body in new[]
                 {
                     NewAdjustment(-1m, 2m), NewAdjustment(2m, -1m), NewAdjustment(0m, 0m), NewAdjustment(0.001m, 1m), NewAdjustment(1m, 0.001m),
                     NewAdjustment(10_000_000_000_000_000m, 0m), NewAdjustment(1m, 1m, null), NewAdjustment(1m, 1m, "  "),
                     NewAdjustment(1m, 1m, new string('a', 501))
                 })
            (await AdjustAsync(user, debt, pending, body)).ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);
        (await AdjustAsync(user, debt, pending, NewAdjustment(1m, 1m, new string('a', 500)))).Status.Should().Be(HttpStatusCode.OK);

        (await AdjustAsync(user, debt, paid, NewAdjustment(1m, 1m))).ShouldBeRefused(HttpStatusCode.Conflict, "debt_installment_not_pending");
        (await AdjustAsync(user, otherDebt, pending, NewAdjustment(1m, 1m))).ShouldBeRefused(HttpStatusCode.NotFound, "debt_installment_not_found");
        (await AdjustAsync(user, debt, Guid.NewGuid(), NewAdjustment(1m, 1m))).ShouldBeRefused(HttpStatusCode.NotFound, "debt_installment_not_found");
        (await AdjustAsync(stranger, debt, pending, NewAdjustment(1m, 1m))).ShouldBeRefused(HttpStatusCode.NotFound, DebtErrorCodes.NotFound);
        var strangersDebt = await NewDebtAsync(stranger, 1000m);
        (await AdjustAsync(stranger, strangersDebt, pending, NewAdjustment(1m, 1m))).ShouldBeRefused(HttpStatusCode.NotFound, "debt_installment_not_found");
    }

    // ------------------------------------------------------------------ installments with payments

    [Fact]
    public async Task Installments_Should_Show_What_Was_Expected_And_What_Was_Paid()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 120_000_000m, 12m);
        await ScheduledAsync(user, debt, NewSchedule(12));
        var before = await InstallmentsAsync(user, debt);

        var payment = await PayAsync(user, debt, account, 8_000_000m, 1_200_000m, before[0].Id());

        var after = await InstallmentsAsync(user, debt);
        (after[0].Text("status"), after[0].Number("principal"), after[0].Number("interest")).Should().Be(("Confirmed", 10_000_000m, 1_200_000m));
        after[0].GetProperty("payment").ToString().Should().Be(payment.ToString());
        (payment.Number("principal"), payment.Text("status")).Should().Be((8_000_000m, "Applied"));
        after.Skip(1).Select(i => i.ToString()).Should().Equal(before.Skip(1).Select(i => i.ToString()), "the other installments do not change");
        (await user.GetAsync($"/{debt}")).Body.Number("currentBalance").Should().Be(112_000_000m);

        await user.PostAsync($"/{debt}/payments/{payment.Id()}/cancel");
        (await InstallmentsAsync(user, debt)).Select(i => i.ToString()).Should().Equal(before.Select(i => i.ToString()));
    }

    // ------------------------------------------------------------------ recalculate

    [Fact]
    public async Task Recalculate_Should_Follow_The_Current_Balance_And_Rate_Only_When_Asked()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 120_000_000m, 12m);
        await ScheduledAsync(user, debt, NewSchedule(12));
        var first = (await InstallmentsAsync(user, debt))[0];
        await PayAsync(user, debt, account, 10_000_000m, 1_200_000m, first.Id());
        await PayAsync(user, debt, account, 20_000_000m, 0m);
        var before = await InstallmentsAsync(user, debt);
        (await user.PutAsync($"/{debt}", DebtBody(120_000_000m, 6m))).Status.Should().Be(HttpStatusCode.OK);
        await AdjustAsync(user, debt, before[4].Id(), NewAdjustment(1m, 1m));
        (await InstallmentsAsync(user, debt)).Where((_, i) => i != 4).Select(i => i.ToString())
            .Should().Equal(before.Where((_, i) => i != 4).Select(i => i.ToString()), "a new rate changes no installment");

        var preview = (await PreviewAsync(user, debt)).Body;
        (preview.Number("version"), preview.Number("balance"), preview.Number("pendingPrincipal")).Should().Be((1m, 90_000_000m, 0m));
        (preview.Number("replacedCount"), preview.Number("adjustedCount"), preview.Number("installmentCount"), preview.Text("nextDueDate"))
            .Should().Be((11m, 1m, 11m, "2026-03-15"));
        var reply = await RecalculateAsync(user, debt, NewRecalculation(11, 1, "2026-03-15"));

        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body.ToString());
        reply.Body.Number("version").Should().Be(2);
        var after = await InstallmentsAsync(user, debt);
        after[0].ToString().Should().Be(before[0].ToString(), "a processed installment is kept");
        var replaced = after.Skip(1).ToList();
        replaced.Should().HaveCount(11).And.OnlyContain(i => i.Number("scheduleVersion") == 2 && !i.Flag("isAdjusted"));
        replaced.Sum(i => i.Number("principal")).Should().Be(90_000_000m);
        replaced[0].Number("interest").Should().Be(450_000m);
        replaced.Select(i => i.Number("installmentNo")).Should().Equal(Enumerable.Range(2, 11).Select(i => (decimal)i));
        (await user.GetAsync($"/{debt}")).Body.Text("scheduleMethod").Should().Be("EqualPrincipal");
    }

    [Fact]
    public async Task Recalculate_Should_Change_The_Number_And_The_Days_Of_The_Installments()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 100_000_000m);
        await ScheduledAsync(user, debt, NewSchedule(10));
        foreach (var installment in (await InstallmentsAsync(user, debt)).Take(2))
            await PayAsync(user, debt, account, 10_000_000m, 0m, installment.Id());
        var before = await InstallmentsAsync(user, debt);

        await RecalculateAsync(user, debt, NewRecalculation(20, 1, "2026-03-15"));

        var after = await InstallmentsAsync(user, debt);
        after.Take(2).Select(i => i.ToString()).Should().Equal(before.Take(2).Select(i => i.ToString()));
        after.Skip(2).Should().HaveCount(20);
        after.Skip(2).Sum(i => i.Number("principal")).Should().Be(80_000_000m);
        after.Skip(2).Select(i => i.Text("dueDate")).Should().Equal(Enumerable.Range(0, 20)
            .Select(i => new DateOnly(2026, 3, 15).AddMonths(i).ToString("yyyy-MM-dd")));
        (await user.CorePendingInstallmentsAsync(debt)).Should().Be(20, "the replaced installments are gone from reminders");
    }

    [Fact]
    public async Task Recalculate_Should_Schedule_What_Is_Left_After_The_Last_Installment()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 10_000_000m);
        await ScheduledAsync(user, debt, NewSchedule(2, "2026-01-31"));
        foreach (var installment in await InstallmentsAsync(user, debt))
            await PayAsync(user, debt, account, 2_500_000m, 0m, installment.Id());

        var preview = (await PreviewAsync(user, debt)).Body;
        (preview.Number("balance"), preview.Number("replacedCount"), preview.IsNull("installmentCount"), preview.Text("nextDueDate"))
            .Should().Be((5_000_000m, 0m, true, "2026-03-31"), "the 31st comes back after February");
        (await RecalculateAsync(user, debt, NewRecalculation(null, 1, "2026-03-31"))).ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);
        await RecalculateAsync(user, debt, NewRecalculation(2, 1, "2026-03-31"));

        var pending = (await InstallmentsAsync(user, debt)).Where(i => i.Text("status") == "Pending").ToList();
        pending.Select(i => (i.Text("dueDate"), i.Number("principal"))).Should().Equal(("2026-03-31", 2_500_000m), ("2026-04-30", 2_500_000m));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(2401)]
    [InlineData(5)]
    public async Task Recalculate_Should_Only_Cancel_The_Installments_When_Nothing_Is_Left_To_Pay(int? count)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 1000m);
        await ScheduledAsync(user, debt, NewSchedule(4));
        var paid = (await InstallmentsAsync(user, debt))[0].Id();
        await PayAsync(user, debt, account, 250m, 0m, paid);
        world.Faults.Break("/record", afterSend: false);
        var waiting = await PayAsync(user, debt, account, 750m, 0m);
        world.Faults.Clear();
        waiting.Text("status").Should().Be("Pending");

        var preview = (await PreviewAsync(user, debt)).Body;
        (preview.Number("balance"), preview.Number("pendingPrincipal"), preview.Number("replacedCount")).Should().Be((0m, 750m, 3m));
        var reply = await RecalculateAsync(user, debt, NewRecalculation(count, 1, count == 5 ? "2026-05-01" : null));

        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body.ToString());
        reply.Body.GetProperty("installments").GetArrayLength().Should().Be(0);
        (await InstallmentsAsync(user, debt)).Select(i => i.Id()).Should().Equal(paid);
        (await user.GetAsync($"/{debt}")).Body.Number("scheduleVersion").Should().Be(2);

        await world.Fixture.ExecuteAsync($"UPDATE debt_payments SET created_at = now() - interval '2 minutes' WHERE id = '{waiting.Id()}'");
        await user.PostAsync($"/{debt}/payments/{waiting.Id()}/cancel");
        (await RecalculateAsync(user, debt, NewRecalculation(3, 2))).Body.Number("version").Should().Be(3, "a version without installments is not used again");
        (await InstallmentsAsync(user, debt)).Skip(1).Sum(i => i.Number("principal")).Should().Be(750m);
    }

    [Theory]
    [InlineData("installmentCount", "0")]
    [InlineData("installmentCount", "2401")]
    [InlineData("installmentCount", "null")]
    [InlineData("nextDueDate", "null")]
    [InlineData("nextDueDate", "\"9999-01-01\"")]
    [InlineData("expectedVersion", "null")]
    public async Task Recalculate_Should_Return_400_And_Store_Nothing_When_A_Value_Is_Invalid(string field, string json)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        await ScheduledAsync(user, debt, NewSchedule(4));
        var before = await world.RowAsync(debt);

        (await RecalculateAsync(user, debt, NewRecalculation(4, 1).With(field, Json(json)))).ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);

        (await world.RowAsync(debt)).Should().Be(before);
    }

    [Fact]
    public async Task Recalculate_Should_Be_Refused_Without_A_Schedule_Or_With_Another_Version()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        (await PreviewAsync(user, debt)).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
        (await RecalculateAsync(user, debt, NewRecalculation(4, 0))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
        await ScheduledAsync(user, debt, NewSchedule(4));

        foreach (var version in new[] { 0, 2 })
            (await RecalculateAsync(user, debt, NewRecalculation(4, version))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.ScheduleChanged);

        (await InstallmentsAsync(user, debt)).Should().HaveCount(4).And.OnlyContain(i => i.Number("scheduleVersion") == 1);
    }

    [Fact]
    public async Task Recalculate_Should_Happen_Once_When_Two_Requests_Run_Together()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        await ScheduledAsync(user, debt, NewSchedule(4));
        for (var version = 1; version <= 5; version++)
        {
            var replies = await Task.WhenAll(
                RecalculateAsync(user, debt, NewRecalculation(5, version)), RecalculateAsync(user, debt, NewRecalculation(6, version)));

            var done = replies.Where(reply => reply.Status == HttpStatusCode.OK).Should().ContainSingle().Subject;
            var refused = replies.Single(reply => reply.Status != HttpStatusCode.OK);
            refused.Status.Should().Be(HttpStatusCode.Conflict);
            refused.Body.Text("code").Should().BeOneOf(DebtErrorCodes.Busy, DebtErrorCodes.ScheduleChanged);
            (await InstallmentsAsync(user, debt)).Should().HaveCount(done.Body.GetProperty("installments").GetArrayLength());
            (await user.GetAsync($"/{debt}")).Body.Number("scheduleVersion").Should().Be(version + 1);
        }
    }

    // ------------------------------------------------------------------ unfinished schedules

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_Schedule_Of_Unknown_Outcome_Should_Block_The_Debt_Until_Resync_Sends_The_Same_One(bool recalculates, bool afterSend)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 1000m, 12m);
        if (recalculates) await ScheduledAsync(user, debt, NewSchedule(4));
        var version = recalculates ? 2 : 1;
        var bodies = new List<string>();
        var broken = true;
        world.Faults.Intercept = async (request, send) =>
        {
            if (!request.RequestUri!.AbsolutePath.Contains("/schedules/", StringComparison.Ordinal)) return await send();
            lock (bodies) bodies.Add(request.RequestUri.AbsolutePath + " " + request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            if (!broken) return await send();
            if (afterSend) (await send()).Dispose();
            throw new HttpRequestException("cut by the test");
        };

        var reply = recalculates
            ? await RecalculateAsync(user, debt, NewRecalculation(7, 1))
            : await ScheduleAsync(user, debt, NewSchedule(7, method: "EqualPayment"));

        reply.ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);
        var waiting = (await user.GetAsync($"/{debt}")).Body;
        (waiting.Text("pendingOperation"), waiting.Number("scheduleVersion")).Should().Be(("Scheduling", version - 1m));
        (await user.DeleteAsync($"/{debt}")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await user.PostAsync($"/{debt}/close")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await user.PutAsync($"/{debt}", DebtBody(1000m, 50m))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await TryPayAsync(user, debt, account, 100m)).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await ScheduleAsync(user, debt, NewSchedule(3))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await RecalculateAsync(user, debt, NewRecalculation(3, version - 1))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await PreviewAsync(user, debt)).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await user.PostAsync($"/{debt}/resync")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);

        broken = false;
        var resyncs = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => user.PostAsync($"/{debt}/resync")));
        resyncs.Should().AllSatisfy(resync => resync.Status.Should().Be(HttpStatusCode.OK));

        bodies.Distinct().Should().ContainSingle("every attempt sends the same schedule to the same version")
            .Which.Should().StartWith($"/internal/debt/{debt}/schedules/{version} ");
        var done = (await user.GetAsync($"/{debt}")).Body;
        (done.Text("pendingOperation"), done.Number("scheduleVersion"), done.Text("scheduleMethod"))
            .Should().Be(("None", (decimal)version, recalculates ? "EqualPrincipal" : "EqualPayment"));
        (await PendingRequestAsync(world, debt)).Should().BeNull();
        var installments = await InstallmentsAsync(user, debt);
        installments.Should().HaveCount(7).And.OnlyContain(i => i.Number("scheduleVersion") == version);
        installments.Sum(i => i.Number("principal")).Should().Be(1000m);
    }

    [Fact]
    public async Task The_First_Request_Should_Still_Succeed_When_Resync_Finished_Its_Schedule()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        var arrived = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var calls = 0;
        world.Faults.Intercept = async (request, send) =>
        {
            var response = await send();
            if (!request.RequestUri!.AbsolutePath.EndsWith("/schedules/1", StringComparison.Ordinal) || Interlocked.Increment(ref calls) != 1)
                return response;
            arrived.SetResult();
            await release.Task;
            return response;
        };

        var first = ScheduleAsync(user, debt, NewSchedule(4));
        await arrived.Task;
        (await user.PostAsync($"/{debt}/resync")).Body.Number("scheduleVersion").Should().Be(1);
        release.SetResult();

        (await first).Status.Should().Be(HttpStatusCode.Created);
        (await InstallmentsAsync(user, debt)).Should().HaveCount(4);
        (await user.GetAsync($"/{debt}")).Body.Number("scheduleVersion").Should().Be(1);
    }

    [Theory]
    [InlineData("invalid_request", 400, "None")]
    [InlineData("debt_schedule_version_conflict", 409, "None")]
    [InlineData("concurrency_conflict", 409, "Scheduling")]
    public async Task A_Schedule_Should_Be_Taken_Back_Only_When_CoreFinance_Refuses_The_Schedule_Itself(string code, int status, string left)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        world.Faults.Refuse((HttpStatusCode)status, code);

        (await ScheduleAsync(user, debt, NewSchedule(4))).ShouldBeRefused((HttpStatusCode)status, code);

        var stored = (await user.GetAsync($"/{debt}")).Body;
        (stored.Text("pendingOperation"), stored.Number("scheduleVersion"), stored.IsNull("scheduleMethod")).Should().Be((left, 0m, true));
        ((await PendingRequestAsync(world, debt)) == null).Should().Be(left == "None");
        world.Faults.Clear();
        if (left == "None") await ScheduledAsync(user, debt, NewSchedule(3));
        else (await user.PostAsync($"/{debt}/resync")).Status.Should().Be(HttpStatusCode.OK);
        (await InstallmentsAsync(user, debt)).Should().HaveCount(left == "None" ? 3 : 4);
    }

    // ------------------------------------------------------------------ owner, status, dependency

    [Fact]
    public async Task Every_Endpoint_Should_Return_404_When_The_Debt_Belongs_To_Someone_Else()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser owner = world.NewUser(), stranger = world.NewUser();
        var debt = await NewDebtAsync(owner, 1000m);
        await ScheduledAsync(owner, debt, NewSchedule(2));
        var installment = (await InstallmentsAsync(owner, debt))[0].Id();
        var before = await world.RowAsync(debt);
        var calls = world.Faults.Calls.Count;

        Reply[] replies =
        [
            await ScheduleAsync(stranger, debt, NewSchedule(2)),
            await PreviewAsync(stranger, debt),
            await RecalculateAsync(stranger, debt, NewRecalculation(2, 1)),
            await stranger.GetAsync($"/{debt}/installments"),
            await AdjustAsync(stranger, debt, installment, NewAdjustment(1m, 1m))
        ];

        replies.Should().AllSatisfy(reply => reply.ShouldBeRefused(HttpStatusCode.NotFound, DebtErrorCodes.NotFound));
        (await world.RowAsync(debt)).Should().Be(before);
        world.Faults.Calls.Should().HaveCount(calls);
    }

    [Fact]
    public async Task Schedule_Writes_Should_Follow_The_Table_In_Every_Status_And_Pending_Operation()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        foreach (var status in Enum.GetValues<DebtStatus>())
        foreach (var slot in Enum.GetValues<DebtPendingOperation>())
        foreach (var operation in new[] { "create", "recalculate", "preview", "adjust" })
        {
            var cell = $"{operation} on a {status} debt with pending operation {slot}";
            var debt = await NewDebtAsync(user, 1000m);
            if (operation != "create") await ScheduledAsync(user, debt, NewSchedule(2));
            var installment = operation == "adjust" ? (await InstallmentsAsync(user, debt))[0].Id() : Guid.Empty;
            await world.Fixture.ExecuteAsync($"UPDATE debts SET status = {(int)status}, pending_operation = {(int)slot} WHERE id = '{debt}'");
            var before = await world.RowAsync(debt);

            var reply = operation switch
            {
                "create" => await ScheduleAsync(user, debt, NewSchedule(2)),
                "recalculate" => await RecalculateAsync(user, debt, NewRecalculation(2, 1)),
                "preview" => await PreviewAsync(user, debt),
                _ => await AdjustAsync(user, debt, installment, NewAdjustment(1m, 1m))
            };

            if (status == DebtStatus.Active && slot == DebtPendingOperation.None)
            {
                ((int)reply.Status).Should().BeOneOf([200, 201], cell);
                continue;
            }

            reply.ShouldBeRefused(HttpStatusCode.Conflict, status == DebtStatus.Active ? DebtErrorCodes.Busy : DebtErrorCodes.InvalidState, cell);
            (await world.RowAsync(debt)).Should().Be(before, cell);
        }
    }

    [Fact]
    public async Task Installments_Should_Return_503_When_CoreFinance_Is_Down()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        await ScheduledAsync(user, debt, NewSchedule(2));
        world.Faults.Break("", afterSend: false);

        (await user.GetAsync($"/{debt}/installments")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);
        (await PreviewAsync(user, debt)).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);
        (await user.GetAsync($"/{debt}")).Body.Text("pendingOperation").Should().Be("None");
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<Guid> NewDebtAsync(DebtApiUser user, decimal amount, decimal? rate = null) =>
        (await user.CreateAsync(DebtBody(amount, rate))).Id();

    private static JsonObjectBody DebtBody(decimal amount, decimal? rate) => new(new Dictionary<string, object?>
    {
        ["name"] = "Loan", ["direction"] = "Borrow", ["debtType"] = "PersonalLoan", ["originalAmount"] = amount, ["interestRate"] = rate,
        ["counterparty"] = "Party", ["startDate"] = "2026-01-15"
    });

    private static JsonObjectBody NewSchedule(int count, string firstDueDate = "2026-02-15", string method = "EqualPrincipal") =>
        new(new Dictionary<string, object?> { ["method"] = method, ["firstDueDate"] = firstDueDate, ["installmentCount"] = count });

    private static JsonObjectBody NewRecalculation(int? count, int version, string? nextDueDate = "2026-03-15") =>
        new(new Dictionary<string, object?> { ["installmentCount"] = count, ["nextDueDate"] = nextDueDate, ["expectedVersion"] = version });

    private static JsonObjectBody NewAdjustment(decimal principal, decimal interest, string? reason = "Reason") =>
        new(new Dictionary<string, object?> { ["principal"] = principal, ["interest"] = interest, ["reason"] = reason });

    private static Task<Reply> ScheduleAsync(DebtApiUser user, Guid debtId, JsonObjectBody body) => user.PostAsync($"/{debtId}/schedule", body);

    private static async Task ScheduledAsync(DebtApiUser user, Guid debtId, JsonObjectBody body)
    {
        var reply = await ScheduleAsync(user, debtId, body);
        reply.Status.Should().Be(HttpStatusCode.Created, reply.Body.ToString());
    }

    private static Task<Reply> PreviewAsync(DebtApiUser user, Guid debtId) => user.PostAsync($"/{debtId}/schedule/recalculate/preview");

    private static Task<Reply> RecalculateAsync(DebtApiUser user, Guid debtId, JsonObjectBody body) =>
        user.PostAsync($"/{debtId}/schedule/recalculate", body);

    private static Task<Reply> AdjustAsync(DebtApiUser user, Guid debtId, Guid installmentId, JsonObjectBody body) =>
        user.PutAsync($"/{debtId}/installments/{installmentId}", body);

    private static Task<Reply> TryPayAsync(DebtApiUser user, Guid debtId, Guid accountId, decimal principal, decimal interest = 0,
        Guid? installmentId = null) => user.PostAsync($"/{debtId}/payments", new JsonObjectBody(new Dictionary<string, object?>
    {
        ["accountId"] = accountId, ["principal"] = principal, ["interest"] = interest, ["paymentDate"] = "2026-02-03",
        ["installmentId"] = installmentId, ["clientIdempotencyKey"] = Guid.NewGuid()
    }));

    private static async Task<JsonElement> PayAsync(DebtApiUser user, Guid debtId, Guid accountId, decimal principal, decimal interest,
        Guid? installmentId = null)
    {
        var reply = await TryPayAsync(user, debtId, accountId, principal, interest, installmentId);
        reply.Status.Should().Be(HttpStatusCode.Created, reply.Body.ToString());
        return reply.Body;
    }

    private static async Task<List<JsonElement>> InstallmentsAsync(DebtApiUser user, Guid debtId) =>
        (await user.GetAsync($"/{debtId}/installments")).Body.EnumerateArray().ToList();

    private static async Task<string?> PendingRequestAsync(DebtApiWorld world, Guid debtId)
    {
        var stored = await world.Fixture.ScalarAsync<string>(
            $"SELECT COALESCE(pending_schedule_request::text, '') FROM debts WHERE id = '{debtId}'");
        return stored.Length == 0 ? null : stored;
    }

    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);
}
