using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Tests.Integration;

/// <summary>
///     Payments of a debt on the real host, with the real CoreFinance of the running stack behind it. (EN)<br />
///     Thanh toán của khoản nợ trên host thật, với CoreFinance thật của stack đang chạy phía sau. (VI)
/// </summary>
[Trait("Category", "Characterization")]
public class DebtPaymentIntegrationTests
{
    // ------------------------------------------------------------------ new transaction

    [Fact]
    public async Task Create_Should_Record_One_Expense_And_Take_Only_The_Principal_Off_A_Borrowed_Debt()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 10_000_000m);

        var payment = await PaidAsync(user, debt, NewPayment(account, 2_000_000m, 100_000m));

        (payment.Text("status"), payment.Text("paymentDate"), payment.Number("principal"), payment.Number("interest"))
            .Should().Be(("Applied", "2026-02-03", 2_000_000m, 100_000m));
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.Spent, row.Received, row.Day).Should().Be((payment.Guid("transactionId"), 2_100_000m, 0m, "2026-02-03"));
        (row.DebtId, row.DebtLinkId, row.CreationRef).Should().Be((debt, payment.Id(), payment.Id()));
        var stored = (await user.GetAsync($"/{debt}")).Body;
        (stored.Number("currentBalance"), stored.Text("status"), stored.Number("progress"), stored.Number("activePaymentCount"))
            .Should().Be((8_000_000m, "Active", 20m, 1m));
        (await HistoryAsync(user, debt)).Should().ContainSingle().Which.ToString().Should().Be(payment.ToString());
        (await user.DeleteCoreTransactionAsync(row.Id)).Should().Be(HttpStatusCode.Conflict, "the transaction is locked");
    }

    [Fact]
    public async Task Create_Should_Record_One_Income_And_Settle_A_Lent_Debt_That_Is_Paid_Back()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 3_000_000m, direction: "Lend", type: "PersonalLending");

        (await PaidAsync(user, debt, NewPayment(account, 3_000_000m))).Text("status").Should().Be("Applied");

        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Received, row.Spent).Should().Be((3_000_000m, 0m));
        await ShouldBeAsync(user, debt, "Settled", "None", 0m);
        (await user.TotalsAsync()).Should().Be((0m, 0m));
    }

    [Fact]
    public async Task Create_Should_Keep_Cents_And_Never_Round()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 10.50m);

        (await PayAsync(user, debt, NewPayment(account, 0.505m))).ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);
        await PaidAsync(user, debt, NewPayment(account, 0.50m, 0.25m));

        (await user.CoreRowsAsync()).Should().ContainSingle().Which.Spent.Should().Be(0.75m);
        await ShouldBeAsync(user, debt, "Active", "None", 10.00m);
    }

    [Fact]
    public async Task Create_Should_Change_Nothing_When_CoreFinance_Refuses()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser user = world.NewUser(), other = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        var otherDebt = await NewDebtAsync(user, 1000m);
        await user.CreateCoreScheduleAsync(otherDebt, "Other", "Party");
        var foreignInstallment = (await InstallmentsAsync(user, otherDebt))[0].Id;
        var account = await user.CreateAccountAsync();

        foreach (var (body, status, code) in new (JsonObjectBody, HttpStatusCode, string)[]
                 {
                     (NewPayment(Guid.NewGuid(), 100m), HttpStatusCode.NotFound, "account_not_found"),
                     (NewPayment(await other.CreateAccountAsync(), 100m), HttpStatusCode.NotFound, "account_not_found"),
                     (NewPayment(await user.CreateAccountAsync("USD"), 100m), HttpStatusCode.BadRequest, "debt_account_not_vnd"),
                     (NewPayment(account, 100m).With("installmentId", Guid.NewGuid()), HttpStatusCode.NotFound, "debt_installment_not_found"),
                     (NewPayment(account, 100m).With("installmentId", foreignInstallment), HttpStatusCode.NotFound, "debt_installment_not_found")
                 })
        {
            (await PayAsync(user, debt, body)).ShouldBeRefused(status, code);
            (await PayAsync(user, debt, body)).ShouldBeRefused(status, code, "the refused attempt left no row behind its key");
        }

        (await HistoryAsync(user, debt)).Should().BeEmpty();
        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debt_payments")).Should().Be(0);
        (await user.CoreRowsAsync()).Should().BeEmpty();
        await ShouldBeAsync(user, debt, "Active", "None", 1000m);
    }

    [Theory]
    [InlineData("Borrow", "PersonalLoan")]
    [InlineData("Lend", "PersonalLending")]
    public async Task Create_Should_Leave_No_Waiting_Payment_When_The_Date_Is_Before_The_Start_Of_The_Account(string direction, string type)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync(initDate: "2026-02-03");
        var debt = await NewDebtAsync(user, 1000m, direction: direction, type: type);
        var body = NewPayment(account, 100m).With("paymentDate", "2026-02-02");

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var refusal = await PayAsync(user, debt, body);
            refusal.ShouldBeRefused(HttpStatusCode.Conflict, "transaction_before_init_date", "the refused attempt left no row behind its key");
            refusal.Body.Text("message").Should().Contain("2026-02-03");
        }

        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debt_payments")).Should().Be(0);
        (await user.GetAsync($"/{debt}")).Body.Flag("hasPendingPayments").Should().BeFalse();
        (await user.CoreRowsAsync()).Should().BeEmpty();
        await ShouldBeAsync(user, debt, "Active", "None", 1000m);

        var corrected = await PaidAsync(user, debt, body.With("paymentDate", "2026-02-03"));
        corrected.Text("status").Should().Be("Applied", "the first day of the account is allowed, and the key is free again");
        (await user.CoreRowsAsync()).Should().ContainSingle().Which.Day.Should().Be("2026-02-03");
        await ShouldBeAsync(user, debt, "Active", "None", 900m);
    }

    [Fact]
    public async Task Create_Should_Leave_No_Waiting_Payment_When_The_Date_Is_In_The_Locked_Region()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        await user.LockCoreBalanceAsync(account);
        var rows = await user.CoreRowsAsync();
        var debt = await NewDebtAsync(user, 1000m);
        var body = NewPayment(account, 100m);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var refusal = await PayAsync(user, debt, body);
            refusal.ShouldBeRefused(HttpStatusCode.Conflict, "transaction_balance_locked", "the refused attempt left no row behind its key");
            refusal.Body.Text("message").Should().Contain(DebtApiUser.LockedThrough);
        }

        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debt_payments")).Should().Be(0);
        (await user.GetAsync($"/{debt}")).Body.Flag("hasPendingPayments").Should().BeFalse();
        (await user.CoreRowsAsync()).Should().Equal(rows);
        await ShouldBeAsync(user, debt, "Active", "None", 1000m);

        var corrected = await PaidAsync(user, debt, body.With("paymentDate", DebtApiUser.LockedThrough));
        corrected.Text("status").Should().Be("Applied", "a new transaction comes after the last locked one of its day, and the key is free again");
        await ShouldBeAsync(user, debt, "Active", "None", 900m);
    }

    public static TheoryData<string, string> InvalidCreates() => new()
    {
        { "principal", "-1" }, { "principal", "0.001" }, { "principal", "10000000000000000" }, { "principal", "1e40" },
        { "principal", "\"abc\"" }, { "principal", "0" }, { "principal", "null" }, { "interest", "-0.01" }, { "interest", "0.001" },
        { "accountId", "null" }, { "accountId", "\"00000000-0000-0000-0000-000000000000\"" }, { "accountId", "\"x\"" },
        { "paymentDate", "null" }, { "paymentDate", "\"2026-02-30\"" }, { "paymentDate", "\"2026-02-03T00:00:00Z\"" },
        { "paymentDate", "\"0001-01-01\"" }, { "paymentDate", "\"9999-12-31\"" },
        { "clientIdempotencyKey", "null" }, { "clientIdempotencyKey", "\"00000000-0000-0000-0000-000000000000\"" },
        { "installmentId", "\"x\"" }
    };

    [Theory]
    [MemberData(nameof(InvalidCreates))]
    public async Task Create_Should_Return_400_With_A_Code_And_Store_Nothing_When_A_Value_Is_Invalid(string field, string json)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);

        (await PayAsync(user, debt, NewPayment(Guid.NewGuid(), 100m).With(field, Json(json))))
            .ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);

        (await HistoryAsync(user, debt)).Should().BeEmpty();
        world.Faults.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_Should_Refuse_More_Principal_Than_The_Balance_Less_What_Is_Pending()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 10_000_000m);
        (await PayAsync(user, debt, NewPayment(account, 10_000_000.01m))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.PrincipalTooLarge);
        world.Faults.Break("/record", afterSend: false);
        var pending = (await PaidAsync(user, debt, NewPayment(account, 8_000_000m))).Id();
        world.Faults.Clear();

        var refusal = await PayAsync(user, debt, NewPayment(account, 8_000_000m));

        refusal.ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.PrincipalTooLarge);
        refusal.Body.Text("message").Should().Contain("10000000").And.Contain("8000000");
        (await PayAsync(user, debt, NewPayment(account, 2_000_000.01m))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.PrincipalTooLarge);
        (await PaidAsync(user, debt, NewPayment(account, 2_000_000m))).Text("status").Should().Be("Applied");
        await ShouldBeAsync(user, debt, "Active", "None", 8_000_000m);
        (await user.PostAsync($"/{debt}/payments/{pending}/resync")).Body.Text("status").Should().Be("Applied");
        await ShouldBeAsync(user, debt, "Settled", "None", 0m);
        (await user.CoreRowsAsync()).Should().HaveCount(2);
    }

    // ------------------------------------------------------------------ waiting to be synced

    public static TheoryData<string, bool> LostAnswers() => new()
    {
        { "create", false }, { "create", true }, { "link", false }, { "link", true }, { "counted", false }, { "counted", true }
    };

    [Theory]
    [MemberData(nameof(LostAnswers))]
    public async Task A_Payment_Of_Unknown_Outcome_Should_Wait_And_Be_Applied_Exactly_Once(string mode, bool afterSend)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 10_000_000m, initial: 5_000_000m);
        var body = await BodyAsync(user, account, mode, 2_000_000m);
        world.Faults.Break("/record", afterSend);

        var payment = await PaidAsync(user, debt, mode, body);

        var id = payment.Id();
        payment.Text("status").Should().Be("Pending");
        payment.Flag("countedInInitialBalance").Should().Be(mode == "counted");
        var waiting = (await user.GetAsync($"/{debt}")).Body;
        (waiting.Number("currentBalance"), waiting.Flag("hasPendingPayments")).Should().Be((5_000_000m, true));
        (await user.PostAsync($"/{debt}/payments/{id}/resync")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);
        (await HistoryAsync(user, debt)).Single().Text("status").Should().Be("Pending");
        (await user.PostAsync($"/{debt}/close")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
        (await user.PutAsync($"/{debt}", DebtBody(10_000_000m, "Renamed").With("initialBalance", null))).Status
            .Should().Be(HttpStatusCode.OK, "other operations still work");

        world.Faults.Clear();
        for (var wave = 0; wave < 5; wave++)
        {
            var replies = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => user.PostAsync($"/{debt}/payments/{id}/resync")));
            replies.Should().AllSatisfy(reply => reply.Status.Should().Be(HttpStatusCode.OK));
        }

        (await PaidAsync(user, debt, mode, body)).Id().Should().Be(id, "a repeat of the first request finds its payment");
        var synced = (await HistoryAsync(user, debt)).Should().ContainSingle().Subject;
        synced.Text("status").Should().Be(mode == "counted" ? "CountedInInitialBalance" : "Applied");
        synced.Text("paymentDate").Should().Be(mode == "create" ? "2026-02-03" : "2026-01-20");
        await ShouldBeAsync(user, debt, "Active", "None", mode == "counted" ? 5_000_000m : 3_000_000m);
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.DebtId, row.DebtLinkId).Should().Be((synced.Guid("transactionId"), debt, id));
    }

    [Fact]
    public async Task Resync_Should_Keep_The_Payment_Waiting_When_CoreFinance_Refuses()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        world.Faults.Break("/record", afterSend: false);
        var id = (await PaidAsync(user, debt, NewPayment(Guid.NewGuid(), 100m))).Id();
        world.Faults.Clear();

        (await user.PostAsync($"/{debt}/payments/{id}/resync")).ShouldBeRefused(HttpStatusCode.NotFound, "account_not_found");

        (await HistoryAsync(user, debt)).Single().Text("status").Should().Be("Pending");
        await AgePaymentAsync(world, id, 61);
        (await CancelAsync(user, debt, id)).Body.Text("status").Should().Be("Cancelled");
        (await user.PostAsync($"/{debt}/payments/{id}/resync")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
        await ShouldBeAsync(user, debt, "Active", "None", 1000m);
    }

    [Fact]
    public async Task Resync_Should_Return_An_Applied_Payment_Unchanged_Without_Calling_CoreFinance()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        var payment = await PaidAsync(user, debt, NewPayment(await user.CreateAccountAsync(), 100m));
        var calls = world.Faults.Calls.Count;

        var resynced = await user.PostAsync($"/{debt}/payments/{payment.Id()}/resync");

        resynced.Body.ToString().Should().Be(payment.ToString());
        world.Faults.Calls.Should().HaveCount(calls);
        await ShouldBeAsync(user, debt, "Active", "None", 900m);
    }

    [Fact]
    public async Task Create_Should_Leave_The_Payment_Waiting_When_Another_Operation_Took_The_Debt_Meanwhile()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 1000m);
        world.Faults.Intercept = async (_, send) =>
        {
            var response = await send();
            await SetSlotAsync(world, debt, DebtPendingOperation.Restoring);
            return response;
        };

        (await PayAsync(user, debt, NewPayment(account, 100m))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);

        var waiting = (await HistoryAsync(user, debt)).Single();
        waiting.Text("status").Should().Be("Pending");
        world.Faults.Clear();
        await ShouldBeAsync(user, debt, "Active", "Restoring", 1000m);
        (await user.PostAsync($"/{debt}/resync")).Status.Should().Be(HttpStatusCode.OK);
        (await user.PostAsync($"/{debt}/payments/{waiting.Id()}/resync")).Body.Text("status").Should().Be("Applied");
        await ShouldBeAsync(user, debt, "Active", "None", 900m);
        (await user.CoreRowsAsync()).Should().ContainSingle();
    }

    // ------------------------------------------------------------------ existing transaction

    [Fact]
    public async Task Link_Should_Take_The_Principal_Off_Without_A_New_Transaction()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var transaction = await user.CreateCoreTransactionAsync(await user.CreateAccountAsync(), spent: 1_500_000m);
        var debt = await NewDebtAsync(user, 5_000_000m);

        foreach (var (principal, interest) in new[] { (1_400_000m, 0m), (1_500_000m, 0.01m), (0m, 1_499_999.99m) })
            (await PayAsync(user, debt, NewLink(transaction, principal, interest), "/link"))
                .ShouldBeRefused(HttpStatusCode.BadRequest, "debt_transaction_amount_mismatch");
        var payment = await PaidAsync(user, debt, "link", NewLink(transaction, 1_400_000m, 100_000m));

        (payment.Text("status"), payment.Text("paymentDate"), payment.Guid("transactionId"), payment.IsNull("accountId"))
            .Should().Be(("Applied", "2026-01-20", transaction, true));
        await ShouldBeAsync(user, debt, "Active", "None", 3_600_000m);
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.DebtId, row.DebtLinkId, row.CreationRef).Should().Be((transaction, debt, payment.Id(), null));
        (await user.DeleteCoreTransactionAsync(transaction)).Should().Be(HttpStatusCode.Conflict, "the transaction is locked");
    }

    [Fact]
    public async Task Link_Should_Change_Nothing_When_The_Transaction_Does_Not_Fit()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser user = world.NewUser(), other = world.NewUser();
        Guid account = await user.CreateAccountAsync(), usd = await user.CreateAccountAsync("USD");
        Guid borrowed = await NewDebtAsync(user, 1000m), lent = await NewDebtAsync(user, 1000m, direction: "Lend", type: "PersonalLending");
        var taken = await user.CreateCoreTransactionAsync(account, spent: 100m);
        await PaidAsync(user, borrowed, "link", NewLink(taken, 100m));
        Guid expense = await user.CreateCoreTransactionAsync(account, spent: 100m), income = await user.CreateCoreTransactionAsync(account, received: 100m),
            both = await user.CreateCoreTransactionAsync(account, 100m, 100m), neither = await user.CreateCoreTransactionAsync(account),
            foreignCurrency = await user.CreateCoreTransactionAsync(usd, spent: 100m),
            foreign = await other.CreateCoreTransactionAsync(await other.CreateAccountAsync(), spent: 100m);
        var rows = await user.CoreRowsAsync();

        foreach (var (debt, transaction, status, code) in new (Guid, Guid, HttpStatusCode, string)[]
                 {
                     (borrowed, taken, HttpStatusCode.Conflict, "already_linked"),
                     (lent, taken, HttpStatusCode.Conflict, "already_linked"),
                     (borrowed, foreign, HttpStatusCode.NotFound, "actual_transaction_not_found"),
                     (borrowed, Guid.NewGuid(), HttpStatusCode.NotFound, "actual_transaction_not_found"),
                     (borrowed, income, HttpStatusCode.BadRequest, "debt_transaction_direction_mismatch"),
                     (lent, expense, HttpStatusCode.BadRequest, "debt_transaction_direction_mismatch"),
                     (borrowed, both, HttpStatusCode.BadRequest, "debt_transaction_direction_mismatch"),
                     (lent, both, HttpStatusCode.BadRequest, "debt_transaction_direction_mismatch"),
                     (borrowed, neither, HttpStatusCode.BadRequest, "debt_transaction_direction_mismatch"),
                     (lent, neither, HttpStatusCode.BadRequest, "debt_transaction_direction_mismatch"),
                     (borrowed, foreignCurrency, HttpStatusCode.BadRequest, "debt_account_not_vnd")
                 })
            (await PayAsync(user, debt, NewLink(transaction, 100m), "/link")).ShouldBeRefused(status, code);

        (await user.CoreRowsAsync()).Should().Equal(rows);
        (await HistoryAsync(user, borrowed)).Should().ContainSingle();
        (await HistoryAsync(user, lent)).Should().BeEmpty();
        await ShouldBeAsync(user, borrowed, "Active", "None", 900m);
        await ShouldBeAsync(user, lent, "Active", "None", 1000m);
    }

    [Fact]
    public async Task Link_Should_Accept_A_Transfer_As_An_Expense()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var transfer = await user.CreateCoreTransactionAsync(await user.CreateAccountAsync(), spent: 1_000_000m, category: "Transfer");
        var debt = await NewDebtAsync(user, 5_000_000m);

        (await PaidAsync(user, debt, "link", NewLink(transfer, 1_000_000m))).Text("status").Should().Be("Applied");

        await ShouldBeAsync(user, debt, "Active", "None", 4_000_000m);
    }

    [Fact]
    public async Task Link_Should_Accept_A_Locked_Transaction_And_Let_The_Debt_Close()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var transaction = await user.CreateCoreTransactionAsync(account, spent: 100m);
        await user.LockCoreBalanceAsync(account);
        var debt = await NewDebtAsync(user, 1000m);

        var payment = await PaidAsync(user, debt, "link", NewLink(transaction, 100m));

        payment.Text("status").Should().Be("Applied");
        (await user.PostAsync($"/{debt}/close")).Status.Should().Be(HttpStatusCode.OK);
        await ShouldBeAsync(user, debt, "Closed", "None", 900m);
        var row = (await user.CoreRowsAsync()).Single(row => row.Id == transaction);
        (row.DebtId, row.DebtLinkId, row.Permanent, row.Deleted, row.BalanceLocked).Should().Be((debt, payment.Id(), true, false, true));
    }

    [Theory]
    [InlineData(true, 300)]
    [InlineData(false, 280)]
    public async Task Link_Should_Keep_The_Balance_Only_When_The_Principal_Is_Counted_In_The_Initial_Balance(bool counted, int millions)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var transaction = await user.CreateCoreTransactionAsync(await user.CreateAccountAsync(), spent: 20_000_000m);
        var debt = await NewDebtAsync(user, 500_000_000m, initial: 300_000_000m);

        var payment = await PaidAsync(user, debt, "link", NewLink(transaction, 20_000_000m, counted: counted));

        payment.Text("status").Should().Be(counted ? "CountedInInitialBalance" : "Applied");
        await ShouldBeAsync(user, debt, "Active", "None", millions * 1_000_000m);
        (await HistoryAsync(user, debt)).Should().ContainSingle().Which.Guid("transactionId").Should().Be(transaction);
        (await user.DeleteCoreTransactionAsync(transaction)).Should().Be(HttpStatusCode.Conflict, "the transaction is locked");

        (await CancelAsync(user, debt, payment.Id())).Body.Text("status").Should().Be("Cancelled");
        await ShouldBeAsync(user, debt, "Active", "None", 300_000_000m);
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.DebtId, row.DebtLinkId, row.Deleted).Should().Be((transaction, null, null, false));
        (await user.DeleteCoreTransactionAsync(transaction)).Should().NotBe(HttpStatusCode.Conflict, "the transaction is unlocked");
    }

    [Fact]
    public async Task Link_Should_Refuse_More_Counted_Principal_Than_The_Initial_Balance_Leaves_Room_For()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 500m, initial: 300m);
        Guid first = await user.CreateCoreTransactionAsync(account, spent: 150m), second = await user.CreateCoreTransactionAsync(account, spent: 60m),
            third = await user.CreateCoreTransactionAsync(account, spent: 50m);
        world.Faults.Break("/record", afterSend: false);
        var waiting = (await PaidAsync(user, debt, "link", NewLink(first, 150m, counted: true))).Id();
        world.Faults.Clear();

        var refusal = await PayAsync(user, debt, NewLink(second, 60m, counted: true), "/link");
        refusal.ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.PrincipalTooLarge);
        refusal.Body.Text("message").Should().Contain("50");
        (await PaidAsync(user, debt, "link", NewLink(third, 50m, counted: true))).Text("status").Should().Be("CountedInInitialBalance");
        (await user.PostAsync($"/{debt}/payments/{waiting}/resync")).Body.Text("status").Should().Be("CountedInInitialBalance");
        (await PayAsync(user, debt, NewLink(second, 60m, counted: true), "/link"))
            .ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.PrincipalTooLarge);
        await ShouldBeAsync(user, debt, "Active", "None", 300m);

        await CancelAsync(user, debt, waiting);
        (await PaidAsync(user, debt, "link", NewLink(second, 60m, counted: true))).Text("status").Should().Be("CountedInInitialBalance");
    }

    [Theory]
    [InlineData("transactionId", "null")]
    [InlineData("countedInInitialBalance", "null")]
    [InlineData("clientIdempotencyKey", "null")]
    [InlineData("principal", "0")]
    [InlineData("principal", "0.001")]
    public async Task Link_Should_Return_400_And_Store_Nothing_When_A_Value_Is_Invalid(string field, string json)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);

        (await PayAsync(user, debt, NewLink(Guid.NewGuid(), 100m).With(field, Json(json)), "/link"))
            .ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);

        (await HistoryAsync(user, debt)).Should().BeEmpty();
        world.Faults.Calls.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ idempotency

    [Fact]
    public async Task A_Key_Should_Record_One_Payment_However_Often_It_Is_Sent()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser user = world.NewUser(), other = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 1000m);
        var body = NewPayment(account, 1000m, 5m);

        var replies = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => PayAsync(user, debt, body)));

        replies.Should().AllSatisfy(reply => reply.Status.Should().Be(HttpStatusCode.Created));
        replies.Select(reply => reply.Body.Id()).Distinct().Should().ContainSingle();
        (await PaidAsync(user, debt, body)).Text("status").Should().Be("Applied", "a repeat works although the debt is settled now");
        await ShouldBeAsync(user, debt, "Settled", "None", 0m);
        (await user.CoreRowsAsync()).Should().ContainSingle();

        var otherDebt = await NewDebtAsync(other, 1000m);
        var sameKey = NewPayment(await other.CreateAccountAsync(), 100m).With("clientIdempotencyKey", body.Fields["clientIdempotencyKey"]);
        (await PaidAsync(other, otherDebt, sameKey)).Text("status").Should().Be("Applied", "a key belongs to its owner");
    }

    [Fact]
    public async Task A_Key_Should_Be_Refused_When_The_Content_Changed()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        Guid account = await user.CreateAccountAsync(), otherAccount = await user.CreateAccountAsync();
        Guid debt = await NewDebtAsync(user, 1000m, initial: 800m), otherDebt = await NewDebtAsync(user, 1000m);
        Guid transaction = await user.CreateCoreTransactionAsync(account, spent: 100m), otherTransaction = await user.CreateCoreTransactionAsync(account, spent: 100m);
        JsonObjectBody created = NewPayment(account, 90m, 10m), linked = NewLink(transaction, 90m, 10m);
        await PaidAsync(user, debt, created);
        await PaidAsync(user, debt, "link", linked);
        var rows = await user.CoreRowsAsync();

        foreach (var (target, body, path) in new[]
                 {
                     (debt, created.With("principal", 91m), ""),
                     (debt, created.With("interest", 11m), ""),
                     (debt, created.With("paymentDate", "2026-02-04"), ""),
                     (debt, created.With("accountId", otherAccount), ""),
                     (debt, created.With("installmentId", Guid.NewGuid()), ""),
                     (otherDebt, created, ""),
                     (debt, linked.With("principal", 91m), "/link"),
                     (debt, linked.With("transactionId", otherTransaction), "/link"),
                     (debt, linked.With("countedInInitialBalance", true), "/link"),
                     (debt, linked.With("clientIdempotencyKey", created.Fields["clientIdempotencyKey"]), "/link")
                 })
            (await PayAsync(user, target, body, path)).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.IdempotencyKeyReused);

        (await user.CoreRowsAsync()).Should().Equal(rows);
        (await HistoryAsync(user, debt)).Should().HaveCount(2);
        (await HistoryAsync(user, otherDebt)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_Key_Or_A_Transaction_Should_Be_Taken_Once_When_Two_Debts_Ask_For_It_Together()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        for (var round = 0; round < 8; round++)
        {
            Guid first = await NewDebtAsync(user, 1000m), second = await NewDebtAsync(user, 1000m);
            var transaction = await user.CreateCoreTransactionAsync(account, spent: 100m);
            var key = NewPayment(account, 100m);

            var keys = await Task.WhenAll(PayAsync(user, first, key), PayAsync(user, second, key));
            var links = await Task.WhenAll(PayAsync(user, first, NewLink(transaction, 100m), "/link"),
                PayAsync(user, second, NewLink(transaction, 100m), "/link"));

            keys.Where(reply => reply.Status == HttpStatusCode.Created).Should().ContainSingle();
            keys.Single(reply => reply.Status != HttpStatusCode.Created).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.IdempotencyKeyReused);
            links.Where(reply => reply.Status == HttpStatusCode.Created).Should().ContainSingle();
            links.Single(reply => reply.Status != HttpStatusCode.Created).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.AlreadyLinked);
        }
    }

    [Fact]
    public async Task Resync_Should_Be_Refused_Without_500_When_Another_Payment_Holds_The_Same_Transaction()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 1000m);
        world.Faults.Break("/record", afterSend: true);
        var created = (await PaidAsync(user, debt, NewPayment(await user.CreateAccountAsync(), 100m))).Id();
        var transaction = (await user.CoreRowsAsync()).Single().Id;
        world.Faults.Break("/record", afterSend: false);
        var linked = (await PaidAsync(user, debt, "link", NewLink(transaction, 100m))).Id();
        world.Faults.Clear();

        (await user.PostAsync($"/{debt}/payments/{created}/resync")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.AlreadyLinked);

        await AgePaymentAsync(world, linked, 61);
        await CancelAsync(user, debt, linked);
        (await user.PostAsync($"/{debt}/payments/{created}/resync")).Body.Text("status").Should().Be("Applied");
        await ShouldBeAsync(user, debt, "Active", "None", 900m);
    }

    // ------------------------------------------------------------------ cancel

    [Theory]
    [InlineData("create")]
    [InlineData("link")]
    public async Task Cancel_Should_Restore_The_Balance_And_Keep_The_Transaction_Unlocked(string mode)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 5_000_000m);
        var payment = await PaidAsync(user, debt, mode, await BodyAsync(user, account, mode, 1_500_000m));
        await ShouldBeAsync(user, debt, "Active", "None", 3_500_000m);

        var cancelled = await CancelAsync(user, debt, payment.Id());

        (cancelled.Status, cancelled.Body.Text("status"), cancelled.Body.IsNull("pendingOperation")).Should().Be((HttpStatusCode.OK, "Cancelled", true));
        await ShouldBeAsync(user, debt, "Active", "None", 5_000_000m);
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.DebtId, row.DebtLinkId, row.Deleted).Should().Be((payment.Guid("transactionId"), null, null, false));
        (await CancelAsync(user, debt, payment.Id())).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
        await ShouldBeAsync(user, debt, "Active", "None", 5_000_000m);

        var again = await PaidAsync(user, debt, "link", NewLink(row.Id, 1_500_000m));
        again.Text("status").Should().Be("Applied", "the transaction is free again");
        (await HistoryAsync(user, debt)).Select(p => p.Text("status")).Should().Equal("Applied", "Cancelled");
    }

    [Theory]
    [InlineData("create")]
    [InlineData("link")]
    public async Task Cancel_Should_Release_A_Transaction_That_Is_In_The_Locked_Region(string mode)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 1000m);
        var payment = await PaidAsync(user, debt, mode, await BodyAsync(user, account, mode, 100m));
        await user.LockCoreBalanceAsync(account);

        var cancelled = await CancelAsync(user, debt, payment.Id());

        (cancelled.Status, cancelled.Body.Text("status")).Should().Be((HttpStatusCode.OK, "Cancelled"));
        await ShouldBeAsync(user, debt, "Active", "None", 1000m);
        var row = (await user.CoreRowsAsync()).Single(row => row.Id == payment.Guid("transactionId"));
        (row.DebtId, row.DebtLinkId, row.Deleted, row.BalanceLocked).Should().Be((null, null, false, true));
    }

    public static TheoryData<string, bool> PendingCancels() => LostAnswers();

    [Theory]
    [MemberData(nameof(PendingCancels))]
    public async Task Cancel_Should_Release_A_Waiting_Payment_From_60_Seconds_On(string mode, bool afterSend)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 1000m, initial: 500m);
        await user.CreateCoreScheduleAsync(debt, "Loan", "Party");
        var body = await BodyAsync(user, account, mode, 100m);
        if (mode != "counted") body = body.With("installmentId", (await InstallmentsAsync(user, debt))[0].Id);
        world.Faults.Break("/record", afterSend);
        var id = (await PaidAsync(user, debt, mode, body)).Id();
        world.Faults.Clear();

        await AgePaymentAsync(world, id, 40);
        var early = await CancelAsync(user, debt, id);
        early.ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.CancelTooEarly);
        early.Body.Text("message").Should().MatchRegex(@"\b(1?\d|20) seconds\b");
        await AgePaymentAsync(world, id, 61);
        (await CancelAsync(user, debt, id)).Body.Text("status").Should().Be("Cancelled");

        await ShouldBeAsync(user, debt, "Active", "None", 500m);
        (await InstallmentsAsync(user, debt)).Select(i => i.Status).Should().Equal("Pending", "Pending");
        var rows = await user.CoreRowsAsync();
        rows.Should().HaveCount(mode != "create" || afterSend ? 1 : 0);
        rows.Where(row => row.DebtId != null || row.DebtLinkId != null || row.Deleted).Should().BeEmpty();
        foreach (var row in rows) (await user.DeleteCoreTransactionAsync(row.Id)).Should().NotBe(HttpStatusCode.Conflict, "the transaction is unlocked");
    }

    [Theory]
    [InlineData("/release", false, true)]
    [InlineData("/release", true, true)]
    [InlineData("/restore", false, false)]
    [InlineData("/restore", true, false)]
    public async Task Cancel_On_A_Settled_Debt_Should_Reopen_It_And_Be_Finished_By_Resync_When_It_Breaks(string call, bool afterSend,
        bool cancelFails)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 500m);
        await user.CreateCoreScheduleAsync(debt, "Loan", "Party");
        var payment = (await PaidAsync(user, debt, NewPayment(account, 500m))).Id();
        await ShouldBeAsync(user, debt, "Settled", "None", 0m);
        (await InstallmentsAsync(user, debt)).Select(i => i.Status).Should().Equal("Cancelled", "Cancelled");
        world.Faults.Break(call, afterSend);

        var cancel = await CancelAsync(user, debt, payment);

        if (cancelFails) cancel.ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);
        else (cancel.Status, cancel.Body.Text("status")).Should().Be((HttpStatusCode.OK, "Cancelled"));
        if (cancelFails) await ShouldBeAsync(user, debt, "Settled", "Cancelling", 0m);
        else await ShouldBeAsync(user, debt, "Active", "Restoring", 500m);
        (await HistoryAsync(user, debt)).Single().Text("pendingOperation").Should().Be(cancelFails ? "Cancelling" : null);
        (await CancelAsync(user, debt, payment)).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await user.PostAsync($"/{debt}/close")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await PayAsync(user, debt, NewPayment(account, 1m)))
            .ShouldBeRefused(HttpStatusCode.Conflict, cancelFails ? DebtErrorCodes.InvalidState : DebtErrorCodes.Busy);
        (await user.PostAsync($"/{debt}/resync")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);

        world.Faults.Clear();
        var resyncs = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => user.PostAsync($"/{debt}/resync")));
        resyncs.Should().AllSatisfy(reply => reply.Status.Should().Be(HttpStatusCode.OK));

        await ShouldBeAsync(user, debt, "Active", "None", 500m);
        (await HistoryAsync(user, debt)).Single().Text("status").Should().Be("Cancelled");
        (await InstallmentsAsync(user, debt)).Select(i => i.Status).Should().Equal("Pending", "Pending");
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.DebtId, row.DebtLinkId, row.Deleted).Should().Be((null, null, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancel_Of_An_Interest_Payment_Should_Settle_Again_When_The_Debt_Stays_Settled(bool settleBreaks)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 500m);
        await user.CreateCoreScheduleAsync(debt, "Loan", "Party");
        var installment = (await InstallmentsAsync(user, debt))[0].Id;
        var interest = (await PaidAsync(user, debt, NewPayment(account, 0m, 5m).With("installmentId", installment))).Id();
        await PaidAsync(user, debt, NewPayment(account, 500m));
        (await InstallmentsAsync(user, debt)).Select(i => i.Status).Should().Equal("Confirmed", "Cancelled");
        if (settleBreaks) world.Faults.Break("/settle", afterSend: false);

        (await CancelAsync(user, debt, interest)).Body.Text("status").Should().Be("Cancelled");

        if (settleBreaks)
        {
            await ShouldBeAsync(user, debt, "Settled", "Settling", 0m);
            world.Faults.Clear();
            (await user.PostAsync($"/{debt}/resync")).Status.Should().Be(HttpStatusCode.OK);
        }

        await ShouldBeAsync(user, debt, "Settled", "None", 0m);
        (await InstallmentsAsync(user, debt)).Select(i => i.Status).Should().Equal("Cancelled", "Cancelled");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settling_Should_Be_Finished_By_Resync_When_It_Breaks(bool afterSend)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 500m);
        await user.CreateCoreScheduleAsync(debt, "Loan", "Party");
        world.Faults.Break("/settle", afterSend);

        var payment = await PaidAsync(user, debt, NewPayment(account, 500m));

        payment.Text("status").Should().Be("Applied", "the payment itself is done");
        await ShouldBeAsync(user, debt, "Settled", "Settling", 0m);
        (await CancelAsync(user, debt, payment.Id())).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await user.PostAsync($"/{debt}/resync")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);

        world.Faults.Clear();
        (await user.PostAsync($"/{debt}/resync")).Body.Text("pendingOperation").Should().Be("None");
        (await InstallmentsAsync(user, debt)).Select(i => i.Status).Should().Equal("Cancelled", "Cancelled");
        (await user.PostAsync($"/{debt}/resync")).Body.Text("status").Should().Be("Settled", "resync of a finished debt changes nothing");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Payment_Should_Count_As_Applied_When_Only_Settling_Failed(bool resynced)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 500m);
        if (resynced) world.Faults.Break("/record", afterSend: false);
        else world.Faults.Intercept = (request, send) => request.RequestUri!.AbsolutePath.EndsWith("/settle", StringComparison.Ordinal)
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(new { code = "concurrency_conflict", message = "refused by the test" })
            })
            : send();

        var payment = await PaidAsync(user, debt, NewPayment(account, 500m));
        if (resynced)
        {
            world.Faults.Break("/settle", afterSend: false);
            payment = (await user.PostAsync($"/{debt}/payments/{payment.Id()}/resync")).Body;
        }

        payment.Text("status").Should().Be("Applied");
        await ShouldBeAsync(user, debt, "Settled", "Settling", 0m);
        world.Faults.Clear();
        (await user.PostAsync($"/{debt}/resync")).Status.Should().Be(HttpStatusCode.OK);
        await ShouldBeAsync(user, debt, "Settled", "None", 0m);
    }

    [Fact]
    public async Task Cancel_Should_Keep_The_Pending_Operation_When_CoreFinance_Refuses_The_Release()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user, 500m);
        var payment = (await PaidAsync(user, debt, NewPayment(await user.CreateAccountAsync(), 100m))).Id();
        world.Faults.Refuse(HttpStatusCode.Conflict, "concurrency_conflict");

        (await CancelAsync(user, debt, payment)).ShouldBeRefused(HttpStatusCode.Conflict, "concurrency_conflict");

        await ShouldBeAsync(user, debt, "Active", "Cancelling", 400m);
        world.Faults.Clear();
        (await user.PostAsync($"/{debt}/resync")).Body.Number("currentBalance").Should().Be(500m);
    }

    [Fact]
    public async Task An_Installment_Should_Have_One_Live_Payment_And_Be_Free_Again_After_Its_Cancellation()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 500m);
        await user.CreateCoreScheduleAsync(debt, "Loan", "Party");
        var installment = (await InstallmentsAsync(user, debt))[0].Id;
        var body = NewPayment(account, 240m, 5m).With("installmentId", installment);

        var payment = await PaidAsync(user, debt, body);

        payment.Guid("installmentId").Should().Be(installment);
        (await InstallmentsAsync(user, debt))[0].Should().Be(new Installment(installment, "Confirmed", payment.Guid("transactionId")));
        (await PayAsync(user, debt, body.With("clientIdempotencyKey", Guid.NewGuid()))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.AlreadyLinked);
        (await PayAsync(user, debt, NewLink(await user.CreateCoreTransactionAsync(account, spent: 1m), 1m).With("installmentId", installment), "/link"))
            .ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.AlreadyLinked);
        await ShouldBeAsync(user, debt, "Active", "None", 260m);

        await CancelAsync(user, debt, payment.Id());
        (await InstallmentsAsync(user, debt))[0].Should().Be(new Installment(installment, "Pending", null));
        (await PaidAsync(user, debt, body.With("clientIdempotencyKey", Guid.NewGuid()))).Text("status").Should().Be("Applied");
        await ShouldBeAsync(user, debt, "Active", "None", 260m);
    }

    // ------------------------------------------------------------------ races

    [Theory]
    [InlineData("create", false, false)]
    [InlineData("create", true, false)]
    [InlineData("link", false, false)]
    [InlineData("link", true, false)]
    [InlineData("link", false, true)]
    [InlineData("link", true, true)]
    public async Task Cancel_And_Resync_Should_Leave_No_Locked_Transaction_When_They_Run_Together(string mode, bool arrivesFirst,
        bool answerIsLost)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 1000m);
        var body = await BodyAsync(user, account, mode, 100m);
        world.Faults.Break("/record", afterSend: false);
        var id = (await PaidAsync(user, debt, mode, body)).Id();
        await AgePaymentAsync(world, id, 61);
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        world.Faults.Intercept = async (request, send) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/record", StringComparison.Ordinal)) return await send();
            var response = arrivesFirst ? await send() : null;
            started.SetResult();
            await release.Task;
            response ??= await send();
            return answerIsLost ? throw new HttpRequestException("lost") : response;
        };

        var resync = user.PostAsync($"/{debt}/payments/{id}/resync");
        await started.Task;
        (await CancelAsync(user, debt, id)).Body.Text("status").Should().Be("Cancelled");
        release.SetResult();

        if (answerIsLost) (await resync).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);
        else (await resync).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.DebtId, row.DebtLinkId, row.Deleted).Should().Be((null, null, false));
        (await user.DeleteCoreTransactionAsync(row.Id)).Should().NotBe(HttpStatusCode.Conflict, "the transaction is not locked");
        await ShouldBeAsync(user, debt, "Active", "None", 1000m);
    }

    [Fact]
    public async Task Parallel_Payments_Should_Never_Take_Off_More_Than_The_Balance()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 500m);

        var replies = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => PayAsync(user, debt, NewPayment(account, 100m, 1m))));

        replies.Count(reply => reply.Status == HttpStatusCode.Created).Should().Be(5);
        replies.Where(reply => reply.Status != HttpStatusCode.Created).Select(reply => (reply.Status, reply.Body.Text("code")))
            .Should().OnlyContain(refusal => refusal.Status == HttpStatusCode.Conflict
                                             && (refusal.Item2 == DebtErrorCodes.PrincipalTooLarge || refusal.Item2 == DebtErrorCodes.InvalidState
                                                                                                   || refusal.Item2 == DebtErrorCodes.Busy));
        var history = await HistoryAsync(user, debt);
        history.Should().HaveCount(5);
        history.Select(payment => payment.Text("status")).Should().OnlyContain(status => status == "Applied");
        await ShouldBeAsync(user, debt, "Settled", "None", 0m);
        (await user.CoreRowsAsync()).Select(row => row.DebtLinkId).Should().BeEquivalentTo(history.Select(payment => (Guid?)payment.Id()));
    }

    [Fact]
    public async Task Parallel_Records_Cancels_And_Resyncs_Should_Never_Fail_Or_Lose_Money()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, 100_000m);
        var payments = new List<Guid>();
        for (var i = 0; i < 6; i++) payments.Add((await PaidAsync(user, debt, NewPayment(account, 100m + i))).Id());

        for (var round = 0; round < 6; round++)
        {
            var target = payments[round];
            var replies = await Task.WhenAll(
                CancelAsync(user, debt, target), CancelAsync(user, debt, target),
                PayAsync(user, debt, NewPayment(account, 10m)), PayAsync(user, debt, NewPayment(account, 20m)),
                user.PostAsync($"/{debt}/payments/{target}/resync"), user.PostAsync($"/{debt}/resync"));
            replies.Should().AllSatisfy(reply => ((int)reply.Status).Should().BeOneOf(200, 201, 409));
        }

        (await user.PostAsync($"/{debt}/resync")).Status.Should().Be(HttpStatusCode.OK);
        foreach (var waiting in (await HistoryAsync(user, debt)).Where(payment => payment.Text("status") == "Pending"))
            (await user.PostAsync($"/{debt}/payments/{waiting.Id()}/resync")).Body.Text("status").Should().Be("Applied");
        var history = await HistoryAsync(user, debt);
        history.Where(payment => payments.Contains(payment.Id())).Select(payment => payment.Text("status")).Distinct()
            .Should().BeSubsetOf(["Cancelled", "Applied"]);
        var applied = history.Where(payment => payment.Text("status") == "Applied").ToList();
        await ShouldBeAsync(user, debt, "Active", "None", 100_000m - applied.Sum(payment => payment.Number("principal")));
        (await user.CoreRowsAsync()).Where(row => row.DebtLinkId != null).Select(row => row.DebtLinkId)
            .Should().BeEquivalentTo(applied.Select(payment => (Guid?)payment.Id()), "only applied payments hold a transaction");
    }

    // ------------------------------------------------------------------ owner and status

    [Fact]
    public async Task Every_Endpoint_Should_Return_404_For_A_Debt_Or_A_Payment_Of_Someone_Else()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser owner = world.NewUser(), stranger = world.NewUser();
        var account = await owner.CreateAccountAsync();
        Guid debt = await NewDebtAsync(owner, 1000m), otherDebt = await NewDebtAsync(owner, 1000m), strangersDebt = await NewDebtAsync(stranger, 1000m);
        var payment = (await PaidAsync(owner, debt, NewPayment(account, 100m))).Id();
        var calls = world.Faults.Calls.Count;

        foreach (var (user, debtId, code) in new[]
                 {
                     (stranger, debt, DebtErrorCodes.NotFound), (stranger, strangersDebt, DebtErrorCodes.PaymentNotFound),
                     (owner, strangersDebt, DebtErrorCodes.NotFound), (owner, otherDebt, DebtErrorCodes.PaymentNotFound)
                 })
        {
            (await user.PostAsync($"/{debtId}/payments/{payment}/resync")).ShouldBeRefused(HttpStatusCode.NotFound, code);
            (await CancelAsync(user, debtId, payment)).ShouldBeRefused(HttpStatusCode.NotFound, code);
        }

        (await stranger.GetAsync($"/{debt}/payments")).ShouldBeRefused(HttpStatusCode.NotFound, DebtErrorCodes.NotFound);
        (await PayAsync(stranger, debt, NewPayment(account, 1m))).ShouldBeRefused(HttpStatusCode.NotFound, DebtErrorCodes.NotFound);
        (await PayAsync(stranger, debt, NewLink(Guid.NewGuid(), 1m), "/link")).ShouldBeRefused(HttpStatusCode.NotFound, DebtErrorCodes.NotFound);
        world.Faults.Calls.Should().HaveCount(calls);
        await ShouldBeAsync(owner, debt, "Active", "None", 900m);
        (await HistoryAsync(owner, debt)).Single().Text("status").Should().Be("Applied");
    }

    [Fact]
    public async Task Record_Resync_And_Cancel_Should_Follow_The_Table_In_Every_Status_And_Pending_Operation()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        foreach (var status in Enum.GetValues<DebtStatus>())
        foreach (var slot in Enum.GetValues<DebtPendingOperation>())
        foreach (var (operation, allowed) in new[]
                 {
                     ("create", status == DebtStatus.Active),
                     ("link", status == DebtStatus.Active),
                     ("resync", status == DebtStatus.Active),
                     ("resync counted", status is DebtStatus.Active or DebtStatus.Settled),
                     ("cancel", status is DebtStatus.Active or DebtStatus.Settled)
                 })
        {
            var cell = $"{operation} on a {status} debt with pending operation {slot}";
            var debt = await NewDebtAsync(user, 1000m, initial: 900m);
            var transaction = await user.CreateCoreTransactionAsync(account, spent: 10m);
            var payment = operation == "cancel"
                ? (await PaidAsync(user, debt, NewPayment(account, 10m))).Id()
                : operation.StartsWith("resync", StringComparison.Ordinal)
                    ? await WaitingAsync(world, user, debt, NewLink(transaction, 10m, counted: operation.EndsWith("counted", StringComparison.Ordinal)))
                    : Guid.Empty;
            await world.Fixture.ExecuteAsync($"UPDATE debts SET status = {(int)status}, pending_operation = {(int)slot} WHERE id = '{debt}'");
            var before = await world.RowAsync(debt);

            var reply = operation switch
            {
                "create" => await PayAsync(user, debt, NewPayment(account, 10m)),
                "link" => await PayAsync(user, debt, NewLink(transaction, 10m), "/link"),
                "cancel" => await CancelAsync(user, debt, payment),
                _ => await user.PostAsync($"/{debt}/payments/{payment}/resync")
            };

            if (allowed && slot == DebtPendingOperation.None)
            {
                ((int)reply.Status).Should().BeOneOf([200, 201], cell);
                continue;
            }

            reply.ShouldBeRefused(HttpStatusCode.Conflict, allowed ? DebtErrorCodes.Busy : DebtErrorCodes.InvalidState, cell);
            (await world.RowAsync(debt)).Should().Be(before, cell);
            (await user.GetAsync($"/{debt}/payments")).Status.Should().Be(HttpStatusCode.OK, "the history can always be read");
        }
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<Guid> NewDebtAsync(DebtApiUser user, decimal amount, decimal? initial = null, string direction = "Borrow",
        string type = "PersonalLoan") =>
        (await user.CreateAsync(DebtBody(amount).With("initialBalance", initial).With("direction", direction).With("debtType", type))).Id();

    private static JsonObjectBody DebtBody(decimal amount, string name = "Loan") => new(new Dictionary<string, object?>
    {
        ["name"] = name, ["direction"] = "Borrow", ["debtType"] = "PersonalLoan", ["originalAmount"] = amount,
        ["counterparty"] = "Party", ["startDate"] = "2026-01-15"
    });

    private static JsonObjectBody NewPayment(Guid accountId, decimal principal, decimal interest = 0) => new(new Dictionary<string, object?>
    {
        ["accountId"] = accountId, ["principal"] = principal, ["interest"] = interest, ["paymentDate"] = "2026-02-03",
        ["clientIdempotencyKey"] = Guid.NewGuid()
    });

    private static JsonObjectBody NewLink(Guid transactionId, decimal principal, decimal interest = 0, bool counted = false) =>
        new(new Dictionary<string, object?>
        {
            ["transactionId"] = transactionId, ["principal"] = principal, ["interest"] = interest,
            ["countedInInitialBalance"] = counted, ["clientIdempotencyKey"] = Guid.NewGuid()
        });

    private static async Task<JsonObjectBody> BodyAsync(DebtApiUser user, Guid account, string mode, decimal principal) => mode == "create"
        ? NewPayment(account, principal)
        : NewLink(await user.CreateCoreTransactionAsync(account, spent: principal), principal, counted: mode == "counted");

    private static Task<Reply> PayAsync(DebtApiUser user, Guid debtId, JsonObjectBody body, string path = "") =>
        user.PostAsync($"/{debtId}/payments{path}", body);

    private static Task<JsonElement> PaidAsync(DebtApiUser user, Guid debtId, JsonObjectBody body) => PaidAsync(user, debtId, "create", body);

    private static async Task<JsonElement> PaidAsync(DebtApiUser user, Guid debtId, string mode, JsonObjectBody body)
    {
        var reply = await PayAsync(user, debtId, body, mode == "create" ? "" : "/link");
        reply.Status.Should().Be(HttpStatusCode.Created, reply.Body.ToString());
        return reply.Body;
    }

    private static async Task<Guid> WaitingAsync(DebtApiWorld world, DebtApiUser user, Guid debtId, JsonObjectBody body)
    {
        world.Faults.Break("/record", afterSend: false);
        var payment = (await PaidAsync(user, debtId, "link", body)).Id();
        world.Faults.Clear();
        return payment;
    }

    private static Task<Reply> CancelAsync(DebtApiUser user, Guid debtId, Guid paymentId) =>
        user.PostAsync($"/{debtId}/payments/{paymentId}/cancel");

    private static async Task<List<JsonElement>> HistoryAsync(DebtApiUser user, Guid debtId) =>
        (await user.GetAsync($"/{debtId}/payments")).Body.EnumerateArray().ToList();

    private static async Task ShouldBeAsync(DebtApiUser user, Guid debtId, string status, string slot, decimal balance)
    {
        var debt = (await user.GetAsync($"/{debtId}")).Body;
        (debt.Text("status"), debt.Text("pendingOperation"), debt.Number("currentBalance")).Should().Be((status, slot, balance));
    }

    private static Task AgePaymentAsync(DebtApiWorld world, Guid paymentId, int seconds) => world.Fixture.ExecuteAsync(
        $"UPDATE debt_payments SET created_at = now() - interval '{seconds} seconds' WHERE id = '{paymentId}'");

    private static Task SetSlotAsync(DebtApiWorld world, Guid debtId, DebtPendingOperation slot) =>
        world.Fixture.ExecuteAsync($"UPDATE debts SET pending_operation = {(int)slot} WHERE id = '{debtId}'");

    private static Task<List<Installment>> InstallmentsAsync(DebtApiUser user, Guid debtId) => user.QueryCoreAsync($"""
        SELECT id, CASE status WHEN 0 THEN 'Pending' WHEN 1 THEN 'Confirmed' WHEN 2 THEN 'Cancelled' ELSE 'Completed' END,
               actual_transaction_id
        FROM expected_transactions WHERE user_id = @user AND debt_id = '{debtId}' ORDER BY expected_date
        """, reader => new Installment(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2)));

    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private sealed record Installment(Guid Id, string Status, Guid? TransactionId);
}
