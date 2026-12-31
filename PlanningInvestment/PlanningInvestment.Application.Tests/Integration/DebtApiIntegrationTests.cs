using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Application.Services;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;
using Tests.Shared.Helpers;

namespace PlanningInvestment.Application.Tests.Integration;

/// <summary>
///     The debt API on the real host, with the real CoreFinance of the running stack behind it. (EN)<br />
///     API khoản nợ trên host thật, với CoreFinance thật của stack đang chạy phía sau. (VI)
/// </summary>
[Trait("Category", "Characterization")]
public class DebtApiIntegrationTests
{
    // ------------------------------------------------------------------ create, list, totals

    [Fact]
    public async Task Create_Should_List_And_Total_Each_Direction_Apart_And_Only_For_Its_Owner()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser owner = world.NewUser(), other = world.NewUser();

        var borrowed = await owner.CreateAsync(NewDebt(amount: 10_000_000m, counterparty: "Ngân hàng A"));
        var lent = await owner.CreateAsync(NewDebt(name: "Cho B vay", direction: "Lend", type: "PersonalLending", amount: 3_000_000m));

        borrowed.Text("direction").Should().Be("Borrow");
        borrowed.Text("status").Should().Be("Active");
        borrowed.Text("counterparty").Should().Be("Ngân hàng A");
        borrowed.Number("currentBalance").Should().Be(10_000_000m);
        borrowed.Number("progress").Should().Be(0);
        borrowed.Number("activePaymentCount").Should().Be(0);
        (await owner.IdsAsync(Where("direction", "Borrow"))).Should().Equal(borrowed.Id());
        (await owner.IdsAsync(Where("direction", "Lend"))).Should().Equal(lent.Id());
        (await owner.TotalsAsync()).Should().Be((10_000_000m, 3_000_000m));
        (await other.IdsAsync(new { })).Should().BeEmpty();
        (await other.TotalsAsync()).Should().Be((0m, 0m));
        (await world.Fixture.ScalarAsync<string>($"SELECT create_by FROM debts WHERE id = '{borrowed.Id()}'"))
            .Should().Be(owner.Id.ToString());
        world.Faults.Calls.Should().BeEmpty("a debt without disbursement needs nothing from CoreFinance");
    }

    [Fact]
    public async Task Create_Should_Keep_The_Initial_Balance_Without_Any_Transaction_Or_Payment()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();

        var debt = await user.CreateAsync(NewDebt(amount: 500_000_000m, initial: 300_000_000m));

        debt.Number("currentBalance").Should().Be(300_000_000m);
        debt.Number("initialBalance").Should().Be(300_000_000m);
        debt.Number("progress").Should().Be(40m);
        (await user.CoreRowsAsync()).Should().BeEmpty();
        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debt_payments")).Should().Be(0);
    }

    [Fact]
    public async Task Create_Should_Keep_Two_Decimals_And_Ignore_An_Owner_In_The_Body()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser user = world.NewUser(), other = world.NewUser();

        var debt = await user.CreateAsync(NewDebt(amount: 10.55m, initial: 0.01m, rate: 8.75m).With("userId", other.Id)
            .With("status", "Closed").With("currentBalance", 1));

        debt.Number("originalAmount").Should().Be(10.55m);
        debt.Number("currentBalance").Should().Be(0.01m);
        debt.Number("interestRate").Should().Be(8.75m);
        debt.Text("status").Should().Be("Active");
        (await other.IdsAsync(new { })).Should().BeEmpty();
        (await user.IdsAsync(new { })).Should().Equal(debt.Id());
    }

    public static TheoryData<string, string> InvalidRequests() => new()
    {
        { "interestRate", "8.755" },
        { "interestRate", "-1" },
        { "interestRate", "100.01" },
        { "interestRate", "1000" },
        { "interestRate", "\"abc\"" },
        { "originalAmount", "null" },
        { "originalAmount", "0" },
        { "originalAmount", "-5" },
        { "originalAmount", "10.005" },
        { "originalAmount", "10000000000000000" },
        { "originalAmount", "1e40" },
        { "initialBalance", "0" },
        { "initialBalance", "-1" },
        { "initialBalance", "10.005" },
        { "initialBalance", "10000000.01" },
        { "name", "null" },
        { "name", "\"   \"" },
        { "name", "\"" + new string('a', 201) + "\"" },
        { "description", "\"" + new string('a', 501) + "\"" },
        { "counterparty", "null" },
        { "counterparty", "\"" + new string('a', 201) + "\"" },
        { "notes", "\"" + new string('a', 1001) + "\"" },
        { "debtType", "null" },
        { "debtType", "99" },
        { "debtType", "\"PersonalLending\"" },
        { "direction", "null" },
        { "direction", "9" },
        { "direction", "\"Sideways\"" },
        { "startDate", "null" },
        { "startDate", "\"2026-02-30\"" },
        { "startDate", "\"01/02/2026\"" },
        { "startDate", "\"0001-01-01\"" },
        { "startDate", "\"9999-12-31\"" },
        { "disbursement", """{"mode":"gift"}""" },
        { "disbursement", "{}" }
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Create_Should_Return_400_With_A_Code_And_Store_Nothing_When_A_Value_Is_Invalid(string field, string json)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var body = NewDebt(amount: 10_000_000m).With(field, JsonSerializer.Deserialize<JsonElement>(json));

        var reply = await user.PostAsync("", body);

        reply.ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);
        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debts")).Should().Be(0);
        world.Faults.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task Create_Should_Return_400_With_A_Code_When_The_Body_Is_Not_A_Debt(string body)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();

        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var reply = await Reply.ReadAsync(user.Debts.PostAsync("/api/debt", content));

        reply.ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);
    }

    [Fact]
    public async Task Filter_Should_Page_In_A_Stable_Order_And_Never_Fail_On_A_Page_Number()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++) ids.Add((await user.CreateAsync(NewDebt(name: $"Loan {i}", counterparty: i == 3 ? "Ngân Hàng" : "X"))).Id());
        await world.Fixture.ExecuteAsync("UPDATE debts SET created_at = '2026-01-01T00:00:00Z'");

        var pages = new List<Guid>();
        for (var page = 1; page <= 3; page++)
            pages.AddRange(await user.IdsAsync(new { pagination = new { pageIndex = page, pageSize = 2 } }));
        var sorted = await user.IdsAsync(new { orders = new[] { new { field = "counterparty", direction = "Desc" } }, pagination = new { pageIndex = 1, pageSize = 10 } });

        pages.Should().BeEquivalentTo(ids).And.OnlyHaveUniqueItems();
        pages.Should().Equal(ids.Order(), "equal keys are ordered by id");
        sorted.Should().Equal(ids.Where(id => id != ids[3]).Order().Append(ids[3]), "X sorts after N, and equal keys by id");
        (await user.IdsAsync(new { pagination = new { pageIndex = 99, pageSize = 2 } })).Should().ContainSingle("the last page is served");
        (await user.IdsAsync(new { pagination = new { pageIndex = -4, pageSize = 0 } })).Should().ContainSingle();
        (await user.IdsAsync(new { searchValue = "ngân" })).Should().Equal(ids[3]);
        (await user.IdsAsync(new { searchValue = "LOAN 1" })).Should().Equal(ids[1]);
        (await user.IdsAsync(Where("status", "Closed"))).Should().BeEmpty();
        (await user.IdsAsync(Where("status", "1"))).Should().HaveCount(5);
    }

    [Theory]
    [InlineData("""{"orders":[{"field":"nothing","direction":"Asc"}]}""")]
    [InlineData("""{"orders":[{"direction":"Asc"}]}""")]
    [InlineData("""{"filter":{"details":[{"attributeName":"status","value":"nothing","filterType":"Equal"}]}}""")]
    [InlineData("""{"filter":{"details":[{"attributeName":"status","value":"Active","filterType":"GreaterThan"}]}}""")]
    public async Task Filter_Should_Return_400_When_The_Order_Or_The_Filter_Is_Unknown(string body)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        await user.CreateAsync(NewDebt());

        (await user.PostAsync("/filter", JsonSerializer.Deserialize<JsonElement>(body)))
            .ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);
    }

    // ------------------------------------------------------------------ owner isolation

    [Fact]
    public async Task Every_Endpoint_Should_Return_404_When_The_Debt_Belongs_To_Someone_Else()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser owner = world.NewUser(), stranger = world.NewUser();
        var id = (await owner.CreateAsync(NewDebt())).Id();
        var before = await world.RowAsync(id);

        Reply[] replies =
        [
            await stranger.GetAsync($"/{id}"),
            await stranger.PutAsync($"/{id}", NewDebt(name: "Taken")),
            await stranger.PostAsync($"/{id}/close"),
            await stranger.GetAsync($"/{id}/delete-preview"),
            await stranger.DeleteAsync($"/{id}"),
            await stranger.PostAsync($"/{id}/resync")
        ];

        replies.Should().AllSatisfy(reply => reply.ShouldBeRefused(HttpStatusCode.NotFound, DebtErrorCodes.NotFound));
        (await world.RowAsync(id)).Should().Be(before);
        world.Faults.Calls.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ edit

    [Fact]
    public async Task Update_Should_Change_Only_The_Allowed_Fields()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser user = world.NewUser(), other = world.NewUser();
        var id = (await user.CreateAsync(NewDebt(amount: 1000m))).Id();

        var reply = await user.PutAsync($"/{id}", NewDebt(name: " New name ", counterparty: "New party", type: "Mortgage", rate: 5.5m, amount: 1000m)
            .With("description", "New description").With("notes", "New notes")
            .With("direction", "Lend").With("currentBalance", 1).With("status", "Closed").With("pendingOperation", "Deleting")
            .With("scheduleVersion", 9).With("disbursementTransactionId", Guid.NewGuid()).With("userId", other.Id)
            .With("startDate", "2020-01-01"));

        reply.Status.Should().Be(HttpStatusCode.OK);
        var debt = reply.Body;
        (debt.Text("name"), debt.Text("counterparty"), debt.Text("debtType"), debt.Text("description"), debt.Text("notes"))
            .Should().Be(("New name", "New party", "Mortgage", "New description", "New notes"));
        debt.Number("interestRate").Should().Be(5.5m);
        (debt.Text("direction"), debt.Text("status"), debt.Text("pendingOperation"), debt.Text("startDate"))
            .Should().Be(("Borrow", "Active", "None", "2026-01-15"));
        (debt.Number("currentBalance"), debt.Number("scheduleVersion")).Should().Be((1000m, 0m));
        debt.IsNull("disbursementTransactionId").Should().BeTrue();
        (await other.IdsAsync(new { })).Should().BeEmpty();
        (await world.Fixture.ScalarAsync<string>($"SELECT update_by FROM debts WHERE id = '{id}'")).Should().Be(user.Id.ToString());
    }

    [Theory]
    [InlineData("interestRate", "8.755")]
    [InlineData("interestRate", "-1")]
    [InlineData("interestRate", "100.01")]
    [InlineData("interestRate", "1000")]
    [InlineData("originalAmount", "0")]
    [InlineData("originalAmount", "10.005")]
    [InlineData("initialBalance", "1000.01")]
    [InlineData("initialBalance", "0")]
    [InlineData("name", "\" \"")]
    [InlineData("debtType", "\"PersonalLending\"")]
    public async Task Update_Should_Return_400_And_Store_Nothing_When_A_Value_Is_Invalid(string field, string json)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var id = (await user.CreateAsync(NewDebt(amount: 1000m))).Id();
        var before = await world.RowAsync(id);

        (await user.PutAsync($"/{id}", NewDebt(name: "New", amount: 1000m).With(field, JsonSerializer.Deserialize<JsonElement>(json))))
            .ShouldBeRefused(HttpStatusCode.BadRequest, DebtErrorCodes.InvalidRequest);

        (await world.RowAsync(id)).Should().Be(before);
    }

    [Fact]
    public async Task Update_Should_Reset_The_Balance_With_The_Amounts_Until_A_Payment_Is_Active()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var id = (await user.CreateAsync(NewDebt(amount: 1000m))).Id();

        var raised = await user.PutAsync($"/{id}", NewDebt(amount: 2000m, initial: 1500m));
        (raised.Body.Number("originalAmount"), raised.Body.Number("initialBalance"), raised.Body.Number("currentBalance"))
            .Should().Be((2000m, 1500m, 1500m));
        raised.Body.Number("progress").Should().Be(25m);

        foreach (var status in new[] { DebtPaymentStatus.Pending, DebtPaymentStatus.Applied, DebtPaymentStatus.CountedInInitialBalance })
        {
            var payment = await world.AddPaymentAsync(user, id, status);
            (await user.GetAsync($"/{id}")).Body.Number("activePaymentCount").Should().Be(1);
            (await user.PutAsync($"/{id}", NewDebt(amount: 3000m)))
                .ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
            (await user.PutAsync($"/{id}", NewDebt(name: "Same amounts", amount: 2000m, initial: 1500m))).Status.Should().Be(HttpStatusCode.OK);
            (await user.PutAsync($"/{id}", NewDebt(name: "No amounts").With("originalAmount", null))).Status.Should().Be(HttpStatusCode.OK);
            await world.SetPaymentStatusAsync(payment, DebtPaymentStatus.Cancelled);
        }

        (await user.GetAsync($"/{id}")).Body.Number("activePaymentCount").Should().Be(0);
        (await user.PutAsync($"/{id}", NewDebt(amount: 3000m, initial: 3000m))).Body.Number("currentBalance").Should().Be(3000m);
    }

    [Fact]
    public async Task Update_Should_Allow_Only_Four_Fields_When_The_Debt_Is_Closed()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var stored = NewDebt(amount: 1000m, initial: 800m, rate: 5m).With("description", "Stored");
        var id = (await user.CreateAsync(stored)).Id();
        (await user.PostAsync($"/{id}/close")).Status.Should().Be(HttpStatusCode.OK);

        foreach (var (field, value) in new (string, object)[]
                 {
                     ("interestRate", 6m), ("description", "Changed"), ("originalAmount", 1001m), ("initialBalance", 700m)
                 })
        {
            var before = await world.RowAsync(id);
            (await user.PutAsync($"/{id}", stored.With("name", "Must not be stored").With(field, value)))
                .ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
            (await world.RowAsync(id)).Should().Be(before);
        }

        var changed = stored.With("name", "New").With("counterparty", "New party").With("debtType", "Other").With("notes", "New notes");
        foreach (var body in new[]
                 {
                     changed,
                     changed.With("interestRate", null).With("description", null).With("originalAmount", null).With("initialBalance", null)
                 })
        {
            var debt = await user.PutAsync($"/{id}", body);
            debt.Status.Should().Be(HttpStatusCode.OK);
            (debt.Body.Text("name"), debt.Body.Text("counterparty"), debt.Body.Text("debtType"), debt.Body.Text("notes"))
                .Should().Be(("New", "New party", "Other", "New notes"));
            (debt.Body.Text("status"), debt.Body.Text("description")).Should().Be(("Closed", "Stored"));
            (debt.Body.Number("interestRate"), debt.Body.Number("originalAmount"), debt.Body.Number("initialBalance"))
                .Should().Be((5m, 1000m, 800m));
        }
    }

    [Fact]
    public async Task Update_Should_Send_The_Labels_To_The_Installments_And_Keep_A_Warning_Until_They_Arrive()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var id = (await user.CreateAsync(NewDebt(name: "Old", counterparty: "Old party"))).Id();
        await user.CreateCoreScheduleAsync(id, "Old", "Old party");
        await world.Fixture.ExecuteAsync($"UPDATE debts SET schedule_version = 1, schedule_method = 0 WHERE id = '{id}'");

        (await user.PutAsync($"/{id}", NewDebt(name: "New", counterparty: "New party"))).Body.Flag("labelsSyncPending").Should().BeFalse();
        (await user.CoreLabelsAsync(id)).Should().Equal("New / New party");

        world.Faults.Break("/labels", afterSend: false);
        var warned = await user.PutAsync($"/{id}", NewDebt(name: "Newer", counterparty: "New party"));
        (warned.Status, warned.Body.Flag("labelsSyncPending"), warned.Body.Text("name")).Should().Be((HttpStatusCode.OK, true, "Newer"));
        (await user.CoreLabelsAsync(id)).Should().Equal("New / New party");
        (await user.PostAsync($"/{id}/resync")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);
        (await user.GetAsync($"/{id}")).Body.Flag("labelsSyncPending").Should().BeTrue();

        world.Faults.Clear();
        (await user.PostAsync($"/{id}/resync")).Body.Flag("labelsSyncPending").Should().BeFalse();
        (await user.CoreLabelsAsync(id)).Should().Equal("Newer / New party");
    }

    // ------------------------------------------------------------------ disbursement

    [Theory]
    [InlineData("Borrow", "PersonalLoan")]
    [InlineData("Lend", "PersonalLending")]
    public async Task Create_Should_Disburse_With_One_New_Transaction_In_The_Right_Direction(string direction, string type)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();

        var debt = await user.CreateAsync(NewDebt(direction: direction, type: type, amount: 10_000_000.55m, initial: 4_000_000m)
            .With("disbursement", new { mode = "create", accountId = account }));

        (debt.Text("status"), debt.Flag("isProvisioning"), debt.Text("disbursementOrigin")).Should().Be(("Active", false, "Created"));
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        row.Id.Should().Be(debt.Guid("disbursementTransactionId"));
        (row.Received, row.Spent).Should().Be(direction == "Borrow" ? (10_000_000.55m, 0m) : (0m, 10_000_000.55m));
        (row.DebtId, row.DebtLinkId, row.CreationRef, row.Deleted, row.Day).Should().Be((debt.Id(), debt.Id(), debt.Id(), false, "2026-01-15"));
        (await user.DeleteCoreTransactionAsync(row.Id)).Should().Be(HttpStatusCode.Conflict, "the transaction is locked");
        (await user.PutAsync($"/{debt.Id()}", NewDebt(amount: 20_000_000m)))
            .ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
    }

    [Fact]
    public async Task Create_Should_Link_An_Existing_Transaction_Without_Creating_One()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var transaction = await user.CreateCoreTransactionAsync(await user.CreateAccountAsync(), received: 500m);

        var debt = await user.CreateAsync(NewDebt(amount: 500m).With("disbursement", new { mode = "link", transactionId = transaction }));

        (debt.Text("status"), debt.Text("disbursementOrigin"), debt.Guid("disbursementTransactionId")).Should().Be(("Active", "Linked", transaction));
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.DebtId, row.DebtLinkId, row.CreationRef).Should().Be((transaction, debt.Id(), debt.Id(), null));
    }

    [Fact]
    public async Task Create_Should_Store_No_Debt_When_CoreFinance_Refuses_The_Disbursement()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser user = world.NewUser(), other = world.NewUser();
        var account = await user.CreateAccountAsync();
        var income = await user.CreateCoreTransactionAsync(account, received: 500m);
        var expense = await user.CreateCoreTransactionAsync(account, spent: 500m);
        var linked = await user.CreateCoreTransactionAsync(account, received: 500m);
        await user.CreateAsync(NewDebt(name: "Holder", amount: 500m).With("disbursement", new { mode = "link", transactionId = linked }));
        var rows = await user.CoreRowsAsync();

        foreach (var (disbursement, status, code) in new (object, HttpStatusCode, string)[]
                 {
                     (new { mode = "create", accountId = Guid.NewGuid() }, HttpStatusCode.NotFound, "account_not_found"),
                     (new { mode = "create", accountId = await other.CreateAccountAsync() }, HttpStatusCode.NotFound, "account_not_found"),
                     (new { mode = "create", accountId = await user.CreateAccountAsync("USD") }, HttpStatusCode.BadRequest, "debt_account_not_vnd"),
                     (new { mode = "create" }, HttpStatusCode.BadRequest, "invalid_request"),
                     (new { mode = "link" }, HttpStatusCode.BadRequest, "invalid_request"),
                     (new { mode = "link", transactionId = Guid.NewGuid() }, HttpStatusCode.NotFound, "actual_transaction_not_found"),
                     (new { mode = "link", transactionId = expense }, HttpStatusCode.BadRequest, "debt_transaction_direction_mismatch"),
                     (new { mode = "link", transactionId = linked }, HttpStatusCode.Conflict, "already_linked")
                 })
            (await user.PostAsync("", NewDebt(amount: 500m).With("disbursement", disbursement))).ShouldBeRefused(status, code);
        (await user.PostAsync("", NewDebt(amount: 500.01m).With("disbursement", new { mode = "link", transactionId = income })))
            .ShouldBeRefused(HttpStatusCode.BadRequest, "debt_transaction_amount_mismatch");

        (await world.Fixture.ScalarAsync<string>("SELECT string_agg(name, ',') FROM debts")).Should().Be("Holder");
        (await user.CoreRowsAsync()).Should().Equal(rows);
    }

    [Theory]
    [InlineData("Borrow", "PersonalLoan")]
    [InlineData("Lend", "PersonalLending")]
    public async Task Create_Should_Store_No_Debt_When_The_Disbursement_Is_Before_The_Start_Of_The_Account(string direction, string type)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync(initDate: "2026-01-16");
        var body = NewDebt(direction: direction, type: type, amount: 500m);

        // Without a date the disbursement takes the start of the debt, 2026-01-15.
        foreach (var disbursement in new object[]
                 {
                     new { mode = "create", accountId = account }, new { mode = "create", accountId = account, date = "2026-01-15" }
                 })
        {
            var refusal = await user.PostAsync("", body.With("disbursement", disbursement));
            refusal.ShouldBeRefused(HttpStatusCode.Conflict, "transaction_before_init_date");
            refusal.Body.Text("message").Should().Contain("2026-01-16");
        }

        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debts")).Should().Be(0, "no debt stays provisioning");
        (await user.CoreRowsAsync()).Should().BeEmpty();

        var debt = await user.CreateAsync(body.With("disbursement", new { mode = "create", accountId = account, date = "2026-01-16" }));
        debt.Text("status").Should().Be("Active");
        (await user.CoreRowsAsync()).Should().ContainSingle().Which.Day.Should().Be("2026-01-16", "the first day of the account is allowed");
    }

    [Fact]
    public async Task Create_Should_Store_No_Debt_When_The_Disbursement_Is_In_The_Locked_Region()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        await user.LockCoreBalanceAsync(account);
        var rows = await user.CoreRowsAsync();
        var body = NewDebt(amount: 500m);

        // Without a date the disbursement takes the start of the debt, 2026-01-15.
        var refusal = await user.PostAsync("", body.With("disbursement", new { mode = "create", accountId = account }));

        refusal.ShouldBeRefused(HttpStatusCode.Conflict, "transaction_balance_locked");
        refusal.Body.Text("message").Should().Contain(DebtApiUser.LockedThrough);
        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debts")).Should().Be(0, "no debt stays provisioning");
        (await user.CoreRowsAsync()).Should().Equal(rows);

        var debt = await user.CreateAsync(body.With("disbursement", new { mode = "create", accountId = account, date = DebtApiUser.LockedThrough }));
        debt.Text("status").Should().Be("Active", "a new transaction comes after the last locked one of its day");
    }

    [Fact]
    public async Task A_Locked_Transaction_Should_Be_Linked_As_Disbursement_And_Survive_The_Close_And_The_Deletion_Of_The_Debt()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var transaction = await user.CreateCoreTransactionAsync(account, received: 500m);
        await user.LockCoreBalanceAsync(account);
        var rows = await user.CoreRowsAsync();
        rows.Should().OnlyContain(row => row.BalanceLocked);

        var debt = await user.CreateAsync(NewDebt(amount: 500m).With("disbursement", new { mode = "link", transactionId = transaction }));

        (debt.Text("status"), debt.Guid("disbursementTransactionId")).Should().Be(("Active", transaction));
        (await user.CoreRowsAsync()).Single(row => row.Id == transaction).DebtLinkId.Should().Be(debt.Id());
        (await user.PostAsync($"/{debt.Id()}/close")).Body.Text("status").Should().Be("Closed");
        (await user.DeleteAsync($"/{debt.Id()}")).Status.Should().Be(HttpStatusCode.NoContent);
        (await user.CoreRowsAsync()).Should().Equal(rows, "the deletion only takes the link off");
    }

    public static TheoryData<string, bool> LostAnswers() => new()
    {
        { "create", false }, { "create", true }, { "link", false }, { "link", true }
    };

    [Theory]
    [MemberData(nameof(LostAnswers))]
    public async Task Create_Should_Leave_The_Debt_Provisioning_Until_A_Retry_When_The_Outcome_Is_Unknown(string mode, bool afterSend)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var existing = mode == "link" ? await user.CreateCoreTransactionAsync(account, received: 500m) : (Guid?)null;
        world.Faults.Break("/disbursement", afterSend);

        var debt = await user.CreateAsync(NewDebt(amount: 500m).With("disbursement",
            new { mode, accountId = mode == "create" ? account : (Guid?)null, transactionId = existing }));

        var id = debt.Id();
        (debt.Text("status"), debt.Flag("isProvisioning"), debt.IsNull("disbursementTransactionId")).Should().Be(("Provisioning", true, true));
        (await user.IdsAsync(Where("status", "Provisioning"))).Should().Equal(id);
        (await user.TotalsAsync()).Should().Be((0m, 0m));
        (await user.PutAsync($"/{id}", NewDebt(amount: 500m))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
        (await user.PostAsync($"/{id}/close")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
        var early = await user.DeleteAsync($"/{id}");
        early.ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.CancelTooEarly);
        early.Body.Text("message").Should().MatchRegex(@"\b([1-5]?\d|60) seconds\b");
        (await user.PostAsync($"/{id}/resync")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);

        world.Faults.Clear();
        var retried = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => user.PostAsync($"/{id}/resync")));

        retried.Should().AllSatisfy(reply => reply.Status.Should().Be(HttpStatusCode.OK));
        var active = (await user.GetAsync($"/{id}")).Body;
        (active.Text("status"), active.Text("disbursementOrigin")).Should().Be(("Active", mode == "create" ? "Created" : "Linked"));
        var row = (await user.CoreRowsAsync()).Should().ContainSingle("a retry never creates or links a second time").Subject;
        (row.Id, row.DebtId, row.DebtLinkId).Should().Be((active.Guid("disbursementTransactionId"), id, id));
        (await user.TotalsAsync()).Should().Be((500m, 0m));
    }

    [Fact]
    public async Task Create_Should_Leave_The_Debt_Provisioning_When_CoreFinance_Does_Not_Accept_The_Token()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        world.Faults.Intercept = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var debt = await user.CreateAsync(NewDebt(amount: 500m).With("disbursement", new { mode = "create", accountId = account }));

        debt.Flag("isProvisioning").Should().BeTrue();
    }

    [Fact]
    public async Task Retry_Should_Keep_The_Debt_Provisioning_When_CoreFinance_Refuses()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        world.Faults.Break("/disbursement", afterSend: false);
        var id = (await user.CreateAsync(NewDebt(amount: 500m).With("disbursement", new { mode = "create", accountId = Guid.NewGuid() }))).Id();
        world.Faults.Clear();

        (await user.PostAsync($"/{id}/resync")).ShouldBeRefused(HttpStatusCode.NotFound, "account_not_found");

        (await user.GetAsync($"/{id}")).Body.Text("status").Should().Be("Provisioning");
        await world.AgeAsync(id, 61);
        (await user.DeleteAsync($"/{id}")).Status.Should().Be(HttpStatusCode.NoContent);
        (await user.GetAsync($"/{id}")).ShouldBeRefused(HttpStatusCode.NotFound, DebtErrorCodes.NotFound);
    }

    [Theory]
    [MemberData(nameof(LostAnswers))]
    public async Task Cancel_Should_Remove_A_Provisioning_Debt_And_Its_Late_Disbursement_From_60_Seconds_On(string mode, bool afterSend)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var existing = mode == "link" ? await user.CreateCoreTransactionAsync(account, received: 500m) : (Guid?)null;
        world.Faults.Break("/disbursement", afterSend);
        var id = (await user.CreateAsync(NewDebt(amount: 500m).With("disbursement",
            new { mode, accountId = mode == "create" ? account : (Guid?)null, transactionId = existing }))).Id();
        world.Faults.Clear();

        await world.AgeAsync(id, 40);
        (await user.DeleteAsync($"/{id}")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.CancelTooEarly);
        await world.AgeAsync(id, 61);
        var preview = (await user.GetAsync($"/{id}/delete-preview")).Body.GetProperty("disbursement");
        (await user.DeleteAsync($"/{id}")).Status.Should().Be(HttpStatusCode.NoContent);

        (await user.IdsAsync(new { })).Should().BeEmpty();
        (preview.ValueKind == JsonValueKind.Null).Should().Be(!afterSend, "only a call that arrived left a transaction");
        if (afterSend) preview.Flag("willBeDeleted").Should().Be(mode == "create");
        var rows = await user.CoreRowsAsync();
        rows.Should().HaveCount(mode == "link" || afterSend ? 1 : 0);
        rows.Where(row => row.DebtId != null || row.DebtLinkId != null || row.Deleted != (mode == "create")).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_Should_Leave_No_Locked_Transaction_When_The_Debt_Is_Cancelled_Meanwhile(bool answerIsLost)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var existing = await user.CreateCoreTransactionAsync(await user.CreateAccountAsync(), received: 500m);
        world.Faults.Break("/disbursement", afterSend: false);
        var id = (await user.CreateAsync(NewDebt(amount: 500m).With("disbursement", new { mode = "link", transactionId = existing }))).Id();
        await world.AgeAsync(id, 61);
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        world.Faults.Intercept = async (request, send) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/disbursement", StringComparison.Ordinal)) return await send();
            started.SetResult();
            await release.Task;
            var response = await send();
            return answerIsLost ? throw new HttpRequestException("lost") : response;
        };

        var retry = user.PostAsync($"/{id}/resync");
        await started.Task;
        (await user.DeleteAsync($"/{id}")).Status.Should().Be(HttpStatusCode.NoContent);
        release.SetResult();

        if (answerIsLost) (await retry).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);
        else (await retry).ShouldBeRefused(HttpStatusCode.NotFound, DebtErrorCodes.NotFound);
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.DebtId, row.DebtLinkId, row.Deleted).Should().Be((existing, null, null, false));
        (await user.DeleteCoreTransactionAsync(existing)).Should().NotBe(HttpStatusCode.Conflict, "the transaction is not locked");
    }

    // ------------------------------------------------------------------ delete

    [Theory]
    [InlineData("create", false)]
    [InlineData("link", false)]
    [InlineData("create", true)]
    [InlineData("link", true)]
    public async Task Delete_Should_Delete_A_Created_Disbursement_And_Keep_A_Linked_One(string mode, bool closedFirst)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var (id, transaction) = await user.CreateDisbursedAsync(mode);
        if (closedFirst) (await user.PostAsync($"/{id}/close")).Body.Text("status").Should().Be("Closed");

        var preview = (await user.GetAsync($"/{id}/delete-preview")).Body.GetProperty("disbursement");
        (preview.Text("date"), preview.Text("accountName"), preview.Number("amount"), preview.Flag("willBeDeleted"))
            .Should().Be((mode == "create" ? "2026-01-15" : "2026-01-20", "Ví VND", 500m, mode == "create"));
        (await user.CoreRowsAsync()).Single().DebtId.Should().Be(id, "a preview changes nothing");
        (await user.DeleteAsync($"/{id}")).Status.Should().Be(HttpStatusCode.NoContent);

        (await user.GetAsync($"/{id}")).ShouldBeRefused(HttpStatusCode.NotFound, DebtErrorCodes.NotFound);
        (await user.IdsAsync(new { })).Should().BeEmpty();
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.DebtId, row.DebtLinkId, row.Deleted).Should().Be((transaction, null, null, mode == "create"));
        (await world.Fixture.ScalarAsync<bool>($"SELECT is_deleted IS NOT NULL FROM debts WHERE id = '{id}'")).Should().BeTrue("the row is kept as deleted");
    }

    [Fact]
    public async Task Delete_Preview_Should_Show_Nothing_When_There_Is_No_Disbursement()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var id = (await user.CreateAsync(NewDebt())).Id();

        var preview = await user.GetAsync($"/{id}/delete-preview");

        preview.Status.Should().Be(HttpStatusCode.OK);
        preview.Body.IsNull("disbursement").Should().BeTrue();
        world.Faults.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("create", false)]
    [InlineData("create", true)]
    [InlineData("link", false)]
    [InlineData("link", true)]
    public async Task Delete_Should_Be_Finished_By_Resync_When_It_Breaks_Half_Way(string mode, bool afterSend)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var (id, transaction) = await user.CreateDisbursedAsync(mode);
        world.Faults.Break($"/internal/debt/{id}", afterSend);

        (await user.DeleteAsync($"/{id}")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);

        var waiting = (await user.GetAsync($"/{id}")).Body;
        (waiting.Text("pendingOperation"), waiting.IsNull("disbursementTransactionId")).Should().Be(("Deleting", true));
        (await user.IdsAsync(new { })).Should().Equal(id);
        (await user.DeleteAsync($"/{id}")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await user.PostAsync($"/{id}/close")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await user.PutAsync($"/{id}", NewDebt(amount: 500m))).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await user.PostAsync($"/{id}/resync")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);

        world.Faults.Clear();
        (await user.PostAsync($"/{id}/resync")).Status.Should().Be(HttpStatusCode.NoContent);
        (await user.PostAsync($"/{id}/resync")).ShouldBeRefused(HttpStatusCode.NotFound, DebtErrorCodes.NotFound);
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.DebtId, row.DebtLinkId, row.Deleted).Should().Be((transaction, null, null, mode == "create"));
    }

    [Theory]
    [InlineData("debt_linked_transaction_locked", "None")]
    [InlineData("concurrency_conflict", "Deleting")]
    public async Task Delete_Should_Be_Taken_Back_Only_When_CoreFinance_Refuses_The_Deletion_Itself(string code, string left)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var id = (await user.CreateAsync(NewDebt())).Id();
        world.Faults.Refuse(HttpStatusCode.Conflict, code);

        (await user.DeleteAsync($"/{id}")).ShouldBeRefused(HttpStatusCode.Conflict, code);

        (await user.GetAsync($"/{id}")).Body.Text("pendingOperation").Should().Be(left);
    }

    [Theory]
    [InlineData("Active")]
    [InlineData("Closed")]
    public async Task Delete_Should_Leave_The_Debt_As_It_Was_When_Its_Created_Disbursement_Is_Locked(string status)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var id = (await user.CreateAsync(NewDebt(amount: 500m).With("disbursement", new { mode = "create", accountId = account }))).Id();
        // A debt can only be deleted when all its payments are cancelled.
        await world.AddPaymentAsync(user, id, DebtPaymentStatus.Cancelled);
        if (status == "Closed") (await user.PostAsync($"/{id}/close")).Status.Should().Be(HttpStatusCode.OK);
        await user.LockCoreBalanceAsync(account);
        const string storedPayments = "SELECT string_agg(to_jsonb(p)::text, ',') FROM debt_payments p";
        var debt = await world.RowAsync(id);
        var payments = await world.Fixture.ScalarAsync<string>(storedPayments);
        var rows = await user.CoreRowsAsync();

        var refusal = await user.DeleteAsync($"/{id}");

        refusal.ShouldBeRefused(HttpStatusCode.Conflict, "transaction_balance_locked");
        refusal.Body.Text("message").Should().Contain(DebtApiUser.LockedThrough);
        var kept = (await user.GetAsync($"/{id}")).Body;
        (kept.Text("status"), kept.Text("pendingOperation")).Should().Be((status, "None"));
        (await world.RowAsync(id)).Should().Be(debt);
        (await world.Fixture.ScalarAsync<string>(storedPayments)).Should().Be(payments);
        (await user.CoreRowsAsync()).Should().Equal(rows);

        await user.UnlockCoreBalanceAsync(account);
        (await user.DeleteAsync($"/{id}")).Status.Should().Be(HttpStatusCode.NoContent, "nothing locks the disbursement any more");
    }

    [Fact]
    public async Task Delete_Should_Be_Refused_When_A_Payment_Is_Active()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        foreach (var status in new[] { DebtPaymentStatus.Pending, DebtPaymentStatus.Applied, DebtPaymentStatus.CountedInInitialBalance })
        {
            var id = (await user.CreateAsync(NewDebt())).Id();
            var payment = await world.AddPaymentAsync(user, id, status);
            (await user.DeleteAsync($"/{id}")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
            await world.Fixture.ExecuteAsync($"UPDATE debts SET status = {(int)DebtStatus.Closed} WHERE id = '{id}'");
            (await user.DeleteAsync($"/{id}")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
            await world.SetPaymentStatusAsync(payment, DebtPaymentStatus.Cancelled);
            (await user.DeleteAsync($"/{id}")).Status.Should().Be(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task Delete_And_A_New_Payment_Should_Never_Both_Succeed_When_They_Run_Together()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        for (var round = 0; round < 20; round++)
        {
            var id = (await user.CreateAsync(NewDebt())).Id();

            var delete = user.DeleteAsync($"/{id}");
            var record = Task.Run(() => world.TryRecordPaymentAsync(user, id));

            var deleted = (await delete).Status == HttpStatusCode.NoContent;
            (await record).Should().Be(!deleted);
            (await world.Fixture.ScalarAsync<long>($"SELECT count(*) FROM debt_payments WHERE debt_id = '{id}'")).Should().Be(deleted ? 0 : 1);
            (await user.GetAsync($"/{id}")).Status.Should().Be(deleted ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        }
    }

    // ------------------------------------------------------------------ close

    [Fact]
    public async Task Close_Should_Be_Refused_With_Guidance_When_A_Payment_Waits_To_Be_Synced()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var id = (await user.CreateAsync(NewDebt())).Id();
        await world.AddPaymentAsync(user, id, DebtPaymentStatus.Pending);

        var refusal = await user.PostAsync($"/{id}/close");

        refusal.ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
        refusal.Body.Text("message").Should().Contain("sync it again or cancel it");
        (await user.GetAsync($"/{id}")).Body.Flag("hasPendingPayments").Should().BeTrue();
        (await user.GetAsync($"/{id}")).Body.Text("pendingOperation").Should().Be("None");
    }

    [Fact]
    public async Task Close_Should_Lock_The_Payment_For_Good_And_Cancel_The_Installments_When_The_Debt_Is_Settled()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var id = (await user.CreateAsync(NewDebt(amount: 500m))).Id();
        await user.CreateCoreScheduleAsync(id, "Loan", "Party");
        var payment = await world.AddPaymentAsync(user, id, DebtPaymentStatus.Applied);
        var transaction = await user.RecordCorePaymentAsync(id, payment, await user.CreateAccountAsync());
        await world.Fixture.ExecuteAsync($"UPDATE debts SET status = {(int)DebtStatus.Settled}, current_balance = 0 WHERE id = '{id}'");

        var closed = await user.PostAsync($"/{id}/close");

        (closed.Status, closed.Body.Text("status"), closed.Body.Text("pendingOperation")).Should().Be((HttpStatusCode.OK, "Closed", "None"));
        closed.Body.Number("activePaymentCount").Should().Be(1);
        (await world.Fixture.ScalarAsync<bool>($"SELECT is_active FROM debts WHERE id = '{id}'")).Should().BeFalse();
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.DebtLinkId, row.Permanent).Should().Be((transaction, payment, true));
        (await user.CorePendingInstallmentsAsync(id)).Should().Be(0);
        (await user.PostAsync($"/{id}/close")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
        (await user.DeleteAsync($"/{id}")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.InvalidState);
    }

    [Fact]
    public async Task Close_Should_Release_The_Late_Transaction_Of_A_Cancelled_Payment()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var id = (await user.CreateAsync(NewDebt(amount: 500m))).Id();
        var account = await user.CreateAccountAsync();
        var kept = await world.AddPaymentAsync(user, id, DebtPaymentStatus.Applied);
        var keptTransaction = await user.RecordCorePaymentAsync(id, kept, account);
        var cancelled = await world.AddPaymentAsync(user, id, DebtPaymentStatus.Cancelled);
        var lateTransaction = await user.RecordCorePaymentAsync(id, cancelled, account);

        (await user.PostAsync($"/{id}/close")).Body.Text("status").Should().Be("Closed");

        var rows = (await user.CoreRowsAsync()).ToDictionary(row => row.Id);
        (rows[keptTransaction].DebtLinkId, rows[keptTransaction].Permanent).Should().Be((kept, true));
        (rows[lateTransaction].DebtId, rows[lateTransaction].DebtLinkId, rows[lateTransaction].Permanent, rows[lateTransaction].Deleted)
            .Should().Be((null, null, false, false));
    }

    [Theory]
    [InlineData("/close", false)]
    [InlineData("/close", true)]
    [InlineData("/release", false)]
    [InlineData("/release", true)]
    public async Task Close_Should_Be_Finished_By_Resync_When_It_Breaks_Half_Way(string call, bool afterSend)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var id = (await user.CreateAsync(NewDebt(amount: 500m))).Id();
        await user.CreateCoreScheduleAsync(id, "Loan", "Party");
        await world.AddPaymentAsync(user, id, DebtPaymentStatus.Cancelled);
        world.Faults.Break(call, afterSend);

        (await user.PostAsync($"/{id}/close")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, DebtErrorCodes.CoreFinanceUnavailable);

        var waiting = (await user.GetAsync($"/{id}")).Body;
        (waiting.Text("status"), waiting.Text("pendingOperation")).Should().Be(("Active", "Closing"));
        (await user.PostAsync($"/{id}/close")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await user.DeleteAsync($"/{id}")).ShouldBeRefused(HttpStatusCode.Conflict, DebtErrorCodes.Busy);
        (await world.TryRecordPaymentAsync(user, id)).Should().BeFalse("no payment slips into a debt that is closing");

        world.Faults.Clear();
        var resynced = await user.PostAsync($"/{id}/resync");
        (resynced.Status, resynced.Body.Text("status"), resynced.Body.Text("pendingOperation")).Should().Be((HttpStatusCode.OK, "Closed", "None"));
        (await user.CorePendingInstallmentsAsync(id)).Should().Be(0);
        (await user.PostAsync($"/{id}/resync")).Body.Text("status").Should().Be("Closed", "resync of a finished debt changes nothing");
    }

    [Theory]
    [InlineData("debt_linked_transaction_locked", "None")]
    [InlineData("concurrency_conflict", "Closing")]
    public async Task Close_Should_Be_Taken_Back_Only_When_CoreFinance_Refuses_The_Close_Itself(string code, string left)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var id = (await user.CreateAsync(NewDebt())).Id();
        world.Faults.Refuse(HttpStatusCode.Conflict, code);

        (await user.PostAsync($"/{id}/close")).ShouldBeRefused(HttpStatusCode.Conflict, code);

        var debt = (await user.GetAsync($"/{id}")).Body;
        (debt.Text("status"), debt.Text("pendingOperation")).Should().Be(("Active", left));
    }

    // ------------------------------------------------------------------ operation × status × pending operation

    [Fact]
    public async Task Edit_Close_And_Delete_Should_Follow_The_Table_In_Every_Status_And_Pending_Operation()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        foreach (var status in Enum.GetValues<DebtStatus>())
        foreach (var slot in Enum.GetValues<DebtPendingOperation>())
        foreach (var (operation, allowed) in new[]
                 {
                     ("edit", status != DebtStatus.Provisioning),
                     ("close", status is DebtStatus.Active or DebtStatus.Settled),
                     ("delete", status != DebtStatus.Settled)
                 })
        {
            var cell = $"{operation} of a {status} debt with pending operation {slot}";
            var id = (await user.CreateAsync(NewDebt())).Id();
            await world.Fixture.ExecuteAsync($"""
                UPDATE debts SET status = {(int)status}, pending_operation = {(int)slot}, created_at = now() - interval '2 minutes'
                WHERE id = '{id}'
                """);
            var before = await world.RowAsync(id);

            var reply = operation switch
            {
                "edit" => await user.PutAsync($"/{id}", NewDebt(name: "Edited")),
                "close" => await user.PostAsync($"/{id}/close"),
                _ => await user.DeleteAsync($"/{id}")
            };

            if (allowed && slot == DebtPendingOperation.None)
            {
                ((int)reply.Status).Should().BeInRange(200, 204, cell);
                continue;
            }

            reply.ShouldBeRefused(HttpStatusCode.Conflict, allowed ? DebtErrorCodes.Busy : DebtErrorCodes.InvalidState, cell);
            (await world.RowAsync(id)).Should().Be(before, cell);
        }
    }

    // ------------------------------------------------------------------ dependency on CoreFinance

    [Fact]
    public async Task Reads_And_Plain_Writes_Should_Work_When_CoreFinance_Is_Down()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        world.Faults.Break("", afterSend: false);

        var id = (await user.CreateAsync(NewDebt())).Id();

        (await user.GetAsync($"/{id}")).Status.Should().Be(HttpStatusCode.OK);
        (await user.IdsAsync(new { })).Should().Equal(id);
        (await user.TotalsAsync()).Should().Be((10_000_000m, 0m));
        (await user.PutAsync($"/{id}", NewDebt(name: "Edited"))).Status.Should().Be(HttpStatusCode.OK);
        (await user.PostAsync($"/{id}/resync")).Status.Should().Be(HttpStatusCode.OK);
        world.Faults.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Calls_Should_Carry_The_Token_Of_The_User_To_The_Configured_Address_And_Follow_No_Redirect()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var seen = new ConcurrentBag<(string Authority, AuthenticationHeaderValue? Authorization)>();
        world.Faults.Intercept = (request, send) =>
        {
            seen.Add((request.RequestUri!.GetLeftPart(UriPartial.Authority), request.Headers.Authorization));
            return send();
        };

        await user.CreateAsync(NewDebt(amount: 500m).With("disbursement", new { mode = "create", accountId = account }));

        var call = seen.Should().ContainSingle().Subject;
        call.Authority.Should().Be(world.CoreUrl.GetLeftPart(UriPartial.Authority));
        (call.Authorization == user.Debts.DefaultRequestHeaders.Authorization).Should().BeFalse("the header is parsed from the request");
        (call.Authorization!.ToString() == user.Debts.DefaultRequestHeaders.Authorization!.ToString()).Should().BeTrue("the token is forwarded as received");
        world.FollowsRedirects().Should().BeFalse();
    }

    private static JsonObjectBody NewDebt(string name = "Loan", string direction = "Borrow", string type = "PersonalLoan",
        decimal amount = 10_000_000m, decimal? initial = null, decimal? rate = null, string counterparty = "Party") =>
        new(new Dictionary<string, object?>
        {
            ["name"] = name, ["direction"] = direction, ["debtType"] = type, ["originalAmount"] = amount,
            ["initialBalance"] = initial, ["interestRate"] = rate, ["counterparty"] = counterparty, ["startDate"] = "2026-01-15"
        });

    private static object Where(string field, string value) => new
    {
        filter = new
        {
            logicalOperator = "And", details = new[] { new { attributeName = field, value, filterType = "Equal" } }
        }
    };
}

/// <summary>
///     A request body that a test changes field by field. (EN)<br />
///     Body yêu cầu mà test đổi từng field. (VI)
/// </summary>
internal sealed class JsonObjectBody(Dictionary<string, object?> fields)
{
    public IReadOnlyDictionary<string, object?> Fields => fields;

    public JsonObjectBody With(string field, object? value) =>
        new(new Dictionary<string, object?>(fields) { [field] = value });
}

/// <summary>
///     Status and JSON body of an answer. (EN)<br />
///     Status và body JSON của câu trả lời. (VI)
/// </summary>
internal sealed record Reply(HttpStatusCode Status, JsonElement Body)
{
    public static async Task<Reply> ReadAsync(Task<HttpResponseMessage> call)
    {
        using var response = await call;
        var text = await response.Content.ReadAsStringAsync();
        return new Reply(response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }

    public void ShouldBeRefused(HttpStatusCode status, string code, string because = "")
    {
        Status.Should().Be(status, because);
        Body.Text("code").Should().Be(code, because);
        Body.Text("message").Should().NotBeNullOrWhiteSpace(because);
        Body.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(["code", "message"], because);
    }
}

/// <summary>
///     Short access to the fields of a JSON body. (EN)<br />
///     Truy cập ngắn tới các field của body JSON. (VI)
/// </summary>
internal static class JsonElementExtensions
{
    public static string? Text(this JsonElement body, string field) => body.GetProperty(field).GetString();
    public static decimal Number(this JsonElement body, string field) => body.GetProperty(field).GetDecimal();
    public static bool Flag(this JsonElement body, string field) => body.GetProperty(field).GetBoolean();
    public static bool IsNull(this JsonElement body, string field) => body.GetProperty(field).ValueKind == JsonValueKind.Null;
    public static Guid Guid(this JsonElement body, string field) => body.GetProperty(field).GetGuid();
    public static Guid Id(this JsonElement body) => body.Guid("id");
}

/// <summary>
///     Faults between PlanningInvestment and the real CoreFinance. Neither side is replaced: a call is cut before it is
///     sent or after it was processed, or answered in place of CoreFinance. (EN)<br />
///     Lỗi giữa PlanningInvestment và CoreFinance thật. Không bên nào bị thay thế: lời gọi bị cắt trước khi gửi hoặc sau khi
///     đã xử lý, hoặc được trả lời thay CoreFinance. (VI)
/// </summary>
internal sealed class CoreFinanceFaults
{
    public ConcurrentQueue<string> Calls { get; } = new();

    public Func<HttpRequestMessage, Func<Task<HttpResponseMessage>>, Task<HttpResponseMessage>> Intercept { get; set; } =
        (_, send) => send();

    public void Clear() => Intercept = (_, send) => send();

    public void Break(string pathEnd, bool afterSend) => Intercept = async (request, send) =>
    {
        if (!request.RequestUri!.AbsolutePath.EndsWith(pathEnd, StringComparison.Ordinal)) return await send();
        if (afterSend) (await send()).Dispose();
        throw new HttpRequestException("cut by the test");
    };

    public void Refuse(HttpStatusCode status, string code) => Intercept = (_, _) =>
        Task.FromResult(new HttpResponseMessage(status) { Content = JsonContent.Create(new { code, message = "refused by the test" }) });
}

/// <summary>
///     The PlanningInvestment host of one test, connected to the CoreFinance of the stack. (EN)<br />
///     Host PlanningInvestment của một test, nối tới CoreFinance của stack. (VI)
/// </summary>
internal sealed class DebtApiWorld : IAsyncDisposable
{
    private readonly WebApplicationFactory<Program> _factory;

    private DebtApiWorld(PlanningInvestmentApiFixture fixture)
    {
        Fixture = fixture;
        using var core = ExternalBackend.Client("corefinance");
        CoreUrl = core.BaseAddress!;
        _factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["CoreFinanceApi:BaseUrl"] = CoreUrl.ToString() }));
            builder.ConfigureServices(services => services.AddHttpClient(nameof(ICoreFinanceDebtClient))
                .AddHttpMessageHandler(() => new FaultHandler(Faults)));
        });
    }

    public PlanningInvestmentApiFixture Fixture { get; }

    public CoreFinanceFaults Faults { get; } = new();

    public Uri CoreUrl { get; }

    public static async Task<DebtApiWorld> CreateAsync() => new(await PlanningInvestmentApiFixture.CreateAsync());

    public DebtApiUser NewUser()
    {
        var id = Guid.NewGuid();
        var http = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        var core = ExternalBackend.Client("corefinance");
        http.DefaultRequestHeaders.Authorization = core.DefaultRequestHeaders.Authorization =
            ExternalBackend.Bearer(Fixture.Token(id.ToString()));
        return new DebtApiUser(id, http, core);
    }

    /// <summary>The stored row as text, without the columns that only record when it was written.</summary>
    public Task<string> RowAsync(Guid debtId) =>
        Fixture.ScalarAsync<string>($"SELECT (to_jsonb(d) - 'updated_at')::text FROM debts d WHERE id = '{debtId}'");

    public Task AgeAsync(Guid debtId, int seconds) =>
        Fixture.ExecuteAsync($"UPDATE debts SET created_at = now() - interval '{seconds} seconds' WHERE id = '{debtId}'");

    public async Task<Guid> AddPaymentAsync(DebtApiUser user, Guid debtId, DebtPaymentStatus status)
    {
        var id = Guid.CreateVersion7();
        await Fixture.ExecuteAsync($"""
            INSERT INTO debt_payments (id, debt_id, user_id, principal, interest, payment_date, status,
                                       counted_in_initial_balance, client_idempotency_key, created_at)
            VALUES ('{id}', '{debtId}', '{user.Id}', 100, 0, '2026-01-20', {(int)status}, false, gen_random_uuid(), now())
            """);
        return id;
    }

    public Task SetPaymentStatusAsync(Guid paymentId, DebtPaymentStatus status) =>
        Fixture.ExecuteAsync($"UPDATE debt_payments SET status = {(int)status} WHERE id = '{paymentId}'");

    /// <summary>Inserts a payment the way every payment does: rule check and insert under the lock of the debt row.</summary>
    public Task<bool> TryRecordPaymentAsync(DebtApiUser user, Guid debtId) => Fixture.AsOwnerAsync(user.Id, async services =>
    {
        try
        {
            await services.GetRequiredService<IDebtRepository>().ExecuteLockedAsync(debtId, async debt =>
            {
                DebtOperationRules.EnsureAllowed(debt ?? throw DebtRuleException.NotFound(), DebtOperation.RecordPayment);
                await services.GetRequiredService<IBaseRepository<DebtPayment, Guid>>().CreateAsync(new DebtPayment
                {
                    Id = Guid.CreateVersion7(), DebtId = debtId, Principal = 100, ClientIdempotencyKey = Guid.NewGuid()
                });
            });
            return true;
        }
        catch (DebtRuleException)
        {
            return false;
        }
    });

    public bool FollowsRedirects()
    {
        var handler = _factory.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(nameof(ICoreFinanceDebtClient));
        while (handler is DelegatingHandler delegating) handler = delegating.InnerHandler!;
        return ((SocketsHttpHandler)handler).AllowAutoRedirect;
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await Fixture.DisposeAsync();
    }

    private sealed class FaultHandler(CoreFinanceFaults faults) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            faults.Calls.Enqueue($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return faults.Intercept(request, () => base.SendAsync(request, cancellationToken));
        }
    }
}

/// <summary>
///     One user with a token for both services. (EN)<br />
///     Một người dùng có token cho cả hai service. (VI)
/// </summary>
internal sealed record DebtApiUser(Guid Id, HttpClient Debts, HttpClient Core)
{
    /// <summary>
    ///     The day of the last locked transaction, after the default days of the test data. (EN)<br />
    ///     Ngày của giao dịch khóa cuối, sau các ngày mặc định của dữ liệu test. (VI)
    /// </summary>
    public const string LockedThrough = "2026-03-10";

    public Task<Reply> GetAsync(string path) => Reply.ReadAsync(Debts.GetAsync("/api/debt" + path));

    public Task<Reply> DeleteAsync(string path) => Reply.ReadAsync(Debts.DeleteAsync("/api/debt" + path));

    public Task<Reply> PostAsync(string path, object? body = null) =>
        Reply.ReadAsync(Debts.PostAsync("/api/debt" + path, body == null ? null : Json(body)));

    public Task<Reply> PutAsync(string path, object body) => Reply.ReadAsync(Debts.PutAsync("/api/debt" + path, Json(body)));

    public async Task<JsonElement> CreateAsync(JsonObjectBody body)
    {
        var reply = await PostAsync("", body);
        reply.Status.Should().Be(HttpStatusCode.Created, reply.Body.ToString());
        return reply.Body;
    }

    public async Task<(Guid DebtId, Guid TransactionId)> CreateDisbursedAsync(string mode)
    {
        var account = await CreateAccountAsync();
        var existing = mode == "link" ? await CreateCoreTransactionAsync(account, received: 500m) : (Guid?)null;
        var debt = await CreateAsync(new JsonObjectBody(new Dictionary<string, object?>
        {
            ["name"] = "Loan", ["direction"] = "Borrow", ["debtType"] = "PersonalLoan", ["originalAmount"] = 500m,
            ["counterparty"] = "Party", ["startDate"] = "2026-01-15",
            ["disbursement"] = new { mode, accountId = mode == "create" ? account : (Guid?)null, transactionId = existing }
        }));
        return (debt.Id(), debt.Guid("disbursementTransactionId"));
    }

    public async Task<List<Guid>> IdsAsync(object filter)
    {
        var reply = await PostAsync("/filter", filter);
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body.ToString());
        return reply.Body.GetProperty("data").EnumerateArray().Select(debt => debt.Id()).ToList();
    }

    public async Task<(decimal Borrowed, decimal Lent)> TotalsAsync()
    {
        var totals = (await GetAsync("/totals")).Body;
        return (totals.Number("borrowed"), totals.Number("lent"));
    }

    // ------------------------------------------------------------------ CoreFinance side

    // The tests write transactions on fixed past days, which an account starting today would reject.
    public async Task<Guid> CreateAccountAsync(string currency = "VND", string initDate = "2000-01-01") =>
        await CoreIdAsync("/api/Account", new Dictionary<string, string>
        {
            ["Name"] = $"Ví {currency}", ["Type"] = "Bank", ["Currency"] = currency, ["InitialBalance"] = "1000000", ["InitDate"] = initDate
        });

    public async Task<Guid> CreateCoreTransactionAsync(Guid accountId, decimal received = 0, decimal spent = 0,
        string category = "Expense", string date = "2026-01-20") =>
        await CoreIdAsync("/api/Transaction", new Dictionary<string, string>
        {
            ["AccountId"] = accountId.ToString(), ["TransactionDate"] = $"{date}T00:00:00",
            ["RevenueAmount"] = received.ToString(CultureInfo.InvariantCulture),
            ["SpentAmount"] = spent.ToString(CultureInfo.InvariantCulture), ["Balance"] = "0", ["UserId"] = Id.ToString(),
            ["CategoryType"] = category
        });

    /// <summary>
    ///     Adds a transaction on <see cref="LockedThrough" /> and locks the account through it. The API locks only
    ///     recalculated balances, which these tests do not depend on, so the rows are locked by SQL. (EN)<br />
    ///     Thêm một giao dịch vào ngày <see cref="LockedThrough" /> và khóa account tới giao dịch đó. API chỉ khóa số dư đã
    ///     tính lại, việc mà các test này không dựa vào, nên các dòng được khóa bằng SQL. (VI)
    /// </summary>
    public async Task LockCoreBalanceAsync(Guid accountId)
    {
        var marker = await CreateCoreTransactionAsync(accountId, spent: 1m, date: LockedThrough);
        await using var connection = new NpgsqlConnection(ExternalBackend.Database("TIHOMO_TEST_DB_COREFINANCE"));
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        // The triggers of CoreFinance accept these updates only in a transaction with this mark.
        await using var command = new NpgsqlCommand("""
            SELECT set_config('corefinance.balance_lock', 'on', true);
            SELECT id FROM accounts WHERE id = @account FOR UPDATE;
            UPDATE transactions t SET is_balance_locked = true FROM transactions m
            WHERE m.id = @marker AND t.account_id = @account AND t.is_deleted IS NULL
              AND (t.transaction_date, t.no IS NULL, coalesce(t.no, 0), t.id)
                  <= (m.transaction_date, m.no IS NULL, coalesce(m.no, 0), m.id);
            UPDATE accounts SET last_locked_transaction_id = @marker WHERE id = @account
            """, connection, transaction);
        command.Parameters.AddWithValue("account", accountId);
        command.Parameters.AddWithValue("marker", marker);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }

    public async Task UnlockCoreBalanceAsync(Guid accountId)
    {
        var reply = await Reply.ReadAsync(Core.PostAsync($"/api/Account/{accountId}/unlock-balance", new FormUrlEncodedContent([])));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body.ToString());
    }

    public async Task<HttpStatusCode> DeleteCoreTransactionAsync(Guid transactionId)
    {
        using var response = await Core.DeleteAsync($"/api/Transaction/{transactionId}");
        return response.StatusCode;
    }

    public async Task<Guid> RecordCorePaymentAsync(Guid debtId, Guid paymentId, Guid accountId)
    {
        var reply = await Reply.ReadAsync(Core.PostAsync($"/internal/debt/{debtId}/payments/{paymentId}/record", Json(new
        {
            mode = "create", direction = "borrow", principal = 100m, interest = 0m, accountId, paymentDate = "2026-01-20", debtName = "Loan"
        })));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body.ToString());
        return reply.Body.Guid("transactionId");
    }

    public async Task CreateCoreScheduleAsync(Guid debtId, string name, string counterparty)
    {
        var reply = await Reply.ReadAsync(Core.PostAsync($"/internal/debt/{debtId}/schedules/1", Json(new
        {
            direction = "borrow", firstDueDate = "2026-02-15", debtName = name, debtCounterparty = counterparty,
            installments = new[] { new { principal = 250m, interest = 5m }, new { principal = 250m, interest = 2.5m } }
        })));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body.ToString());
    }

    public Task<List<CoreRow>> CoreRowsAsync() => QueryCoreAsync("""
        SELECT id, revenue_amount, spent_amount, debt_id, debt_link_id, debt_creation_ref, debt_link_permanent,
               is_deleted IS NOT NULL, to_char(transaction_date, 'YYYY-MM-DD'), is_balance_locked
        FROM transactions WHERE user_id = @user ORDER BY id
        """, reader => new CoreRow(reader.GetGuid(0), reader.GetDecimal(1), reader.GetDecimal(2),
        reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.IsDBNull(4) ? null : reader.GetGuid(4),
        reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.GetBoolean(6), reader.GetBoolean(7), reader.GetString(8), reader.GetBoolean(9)));

    public Task<List<string>> CoreLabelsAsync(Guid debtId) => QueryCoreAsync($"""
        SELECT DISTINCT debt_name || ' / ' || debt_counterparty FROM expected_transactions
        WHERE user_id = @user AND debt_id = '{debtId}'
        """, reader => reader.GetString(0));

    public async Task<long> CorePendingInstallmentsAsync(Guid debtId) => (await QueryCoreAsync($"""
        SELECT count(*) FILTER (WHERE status = 0), count(*) FROM expected_transactions
        WHERE user_id = @user AND debt_id = '{debtId}' AND is_deleted IS NULL
        """, reader =>
    {
        reader.GetInt64(1).Should().BeGreaterThan(0, "the debt has installments");
        return reader.GetInt64(0);
    })).Single();

    public async Task<List<T>> QueryCoreAsync<T>(string sql, Func<NpgsqlDataReader, T> read)
    {
        await using var connection = new NpgsqlConnection(ExternalBackend.Database("TIHOMO_TEST_DB_COREFINANCE"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("user", Id);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync()) rows.Add(read(reader));
        return rows;
    }

    private async Task<Guid> CoreIdAsync(string path, Dictionary<string, string> form)
    {
        var reply = await Reply.ReadAsync(Core.PostAsync(path, new FormUrlEncodedContent(form)));
        ((int)reply.Status).Should().BeInRange(200, 299, reply.Body.ToString());
        return reply.Body.Id();
    }

    private static StringContent Json(object body) => new(
        JsonSerializer.Serialize(body is JsonObjectBody typed ? typed.Fields : body, JsonSerializerOptions.Web), Encoding.UTF8, "application/json");
}

/// <summary>
///     One transaction of CoreFinance. (EN)<br />
///     Một giao dịch của CoreFinance. (VI)
/// </summary>
internal sealed record CoreRow(Guid Id, decimal Received, decimal Spent, Guid? DebtId, Guid? DebtLinkId, Guid? CreationRef,
    bool Permanent, bool Deleted, string Day, bool BalanceLocked);
