using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace PlanningInvestment.Application.Tests.Integration;

/// <summary>
///     Who may touch a debt and the transactions linked to it, through both services. (EN)<br />
///     Ai được chạm vào khoản nợ và các giao dịch gắn với nó, qua cả hai service. (VI)
/// </summary>
[Trait("Category", "Characterization")]
public class DebtAcceptanceIsolationTests
{
    private const string Locked = "debt_linked_transaction_locked";

    [Fact]
    public async Task Another_User_Should_Never_Read_Or_Change_A_Debt_Its_Payments_Or_Its_Installments()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser owner = world.NewUser(), stranger = world.NewUser();
        var account = await owner.CreateAccountAsync();
        var debt = await NewDebtAsync(owner);
        // The second installment falls within the next days, so that every list of CoreFinance has something to show.
        var today = DateTime.UtcNow.Date;
        (await owner.PostAsync($"/{debt}/schedule", new
            {
                method = "EqualPrincipal", firstDueDate = today.AddMonths(-1).AddDays(3).ToString("yyyy-MM-dd"), installmentCount = 4
            }))
            .Status.Should().Be(HttpStatusCode.Created);
        var installments = (await owner.GetAsync($"/{debt}/installments")).Body.EnumerateArray().Select(row => row.Id()).ToList();
        var payment = (await PayAsync(owner, debt, account, 250m, installments[0])).Id();
        var transaction = (await owner.CoreRowsAsync()).Single().Id;
        var strangersAccount = await stranger.CreateAccountAsync();
        var before = await StateAsync(world, owner, debt);

        // PlanningInvestment
        (await stranger.PostAsync("/filter", new { })).Body.GetProperty("data").GetArrayLength().Should().Be(0);
        (await stranger.TotalsAsync()).Should().Be((0m, 0m));
        Reply[] planning =
        [
            await stranger.GetAsync($"/{debt}"), await stranger.PutAsync($"/{debt}", Body()), await stranger.PostAsync($"/{debt}/close"),
            await stranger.GetAsync($"/{debt}/delete-preview"), await stranger.DeleteAsync($"/{debt}"), await stranger.PostAsync($"/{debt}/resync"),
            await stranger.GetAsync($"/{debt}/payments"), await TryPayAsync(stranger, debt, strangersAccount, 1m),
            await stranger.PostAsync($"/{debt}/payments/link", new
            {
                transactionId = transaction, principal = 250m, interest = 0m, countedInInitialBalance = false, clientIdempotencyKey = Guid.NewGuid()
            }),
            await stranger.PostAsync($"/{debt}/payments/{payment}/resync"), await stranger.PostAsync($"/{debt}/payments/{payment}/cancel"),
            await stranger.PostAsync($"/{debt}/schedule", new { method = "EqualPrincipal", firstDueDate = "2026-02-15", installmentCount = 4 }),
            await stranger.PostAsync($"/{debt}/schedule/recalculate/preview"),
            await stranger.PostAsync($"/{debt}/schedule/recalculate", new { installmentCount = 4, nextDueDate = "2026-03-15", expectedVersion = 1 }),
            await stranger.GetAsync($"/{debt}/installments"),
            await stranger.PutAsync($"/{debt}/installments/{installments[1]}", new { principal = 1m, interest = 1m, reason = "x" })
        ];
        planning.Should().AllSatisfy(reply => reply.Status.Should().Be(HttpStatusCode.NotFound, reply.Body.ToString()));

        // CoreFinance, called directly with the ids of the owner
        (await CoreAsync(stranger, HttpMethod.Get, $"/internal/debt/{debt}/installments")).Body.ToString().Should().Be("[]");
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Post, $"payments/{payment}/release", null),
                     (HttpMethod.Post, $"payments/{payment}/record", new
                     {
                         mode = "link", direction = "borrow", principal = 250m, interest = 0m, transactionId = transaction, installmentId = installments[1], debtName = "x"
                     }),
                     (HttpMethod.Post, $"payments/{Guid.NewGuid()}/record", new
                     {
                         mode = "create", direction = "borrow", principal = 1m, interest = 0m, accountId = account, paymentDate = "2026-02-03", debtName = "x"
                     }),
                     (HttpMethod.Post, "disbursement", new { mode = "link", direction = "lend", amount = 250m, transactionId = transaction, debtName = "x" }),
                     (HttpMethod.Get, "disbursement", null), (HttpMethod.Post, "settle", null), (HttpMethod.Post, "restore", null),
                     (HttpMethod.Post, "close", null), (HttpMethod.Put, "labels", new { debtName = "x", debtCounterparty = "x" }),
                     (HttpMethod.Put, $"installments/{installments[1]}", new { principal = 1m, interest = 1m, reason = "x" }),
                     (HttpMethod.Post, "schedules/2", new { direction = "borrow", firstDueDate = "2026-02-15", debtName = "x", installments = new[] { new { principal = 1m, interest = 0m } } }),
                     (HttpMethod.Delete, "", null)
                 })
            await CoreAsync(stranger, method, $"/internal/debt/{debt}/{path}".TrimEnd('/'), body);
        foreach (var id in installments)
        {
            foreach (var action in new[] { "confirm", "cancel", "adjust", "record-payment" })
                await CoreAsync(stranger, HttpMethod.Post, $"/api/ExpectedTransaction/{id}/{action}", new { reason = "x", newAmount = 1m, transactionId = transaction });
            await CoreAsync(stranger, HttpMethod.Delete, $"/api/ExpectedTransaction/{id}");
        }

        await PutAsync(stranger, await ReadAsync(owner, transaction), "description", "x");
        await CoreAsync(stranger, HttpMethod.Delete, $"/api/Transaction/{transaction}");

        // Each read shows the row to its owner first, so that an empty answer to the stranger means something.
        var range = $"startDate={today.AddYears(-1):yyyy-MM-dd}&endDate={today.AddYears(1):yyyy-MM-dd}";
        foreach (var (method, path, id) in new (HttpMethod, string, Guid)[]
                 {
                     (HttpMethod.Get, $"/api/Transaction/{transaction}", transaction), (HttpMethod.Post, "/api/Transaction/filter", transaction),
                     (HttpMethod.Get, $"/api/ExpectedTransaction/{installments[1]}", installments[1]),
                     (HttpMethod.Post, "/api/ExpectedTransaction/filter", installments[1]),
                     (HttpMethod.Get, "/api/ExpectedTransaction/reminders", installments[1]),
                     (HttpMethod.Get, $"/api/ExpectedTransaction/pending/{owner.Id}", installments[1]),
                     (HttpMethod.Get, $"/api/ExpectedTransaction/upcoming/{owner.Id}", installments[1]),
                     (HttpMethod.Get, $"/api/ExpectedTransaction/date-range/{owner.Id}?{range}", installments[1]),
                     (HttpMethod.Get, $"/internal/debt/{debt}/installments", installments[1])
                 })
        {
            var body = method == HttpMethod.Post ? new { } : null;
            (await CoreAsync(owner, method, path, body)).Body.ToString().Should().Contain(id.ToString(), path);
            (await CoreAsync(stranger, method, path, body)).Body.ToString().Should().NotContain(id.ToString(), path);
        }

        var forecast = $"/api/ExpectedTransaction/cash-flow-forecast/{owner.Id}?{range}";
        (await CoreAsync(owner, HttpMethod.Get, forecast)).Body.Number("cashFlowForecast").Should().NotBe(0);
        (await CoreAsync(stranger, HttpMethod.Get, forecast)).Body.Number("cashFlowForecast").Should().Be(0);

        (await StateAsync(world, owner, debt)).Should().Be(before);
        (await stranger.CoreRowsAsync()).Should().NotContain(row => row.Id == transaction);
    }

    [Fact]
    public async Task Another_User_Should_Get_404_And_Never_The_Start_Of_An_Account_When_The_Date_Is_Before_It()
    {
        const string initDate = "2026-05-01", early = "2026-02-03";
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser owner = world.NewUser(), stranger = world.NewUser();
        Guid account = await owner.CreateAccountAsync(initDate: initDate), strangersAccount = await stranger.CreateAccountAsync(initDate: initDate);
        Guid debt = await NewDebtAsync(owner), strangersDebt = await NewDebtAsync(stranger);
        object payment = new { mode = "create", direction = "borrow", principal = 1m, interest = 0m, accountId = account, paymentDate = early, debtName = "x" },
            disbursement = new { mode = "create", direction = "borrow", amount = 1m, accountId = account, date = early, debtName = "x" };
        Task<Reply> RecordAsync(DebtApiUser user) => CoreAsync(user, HttpMethod.Post, $"/internal/debt/{Guid.NewGuid()}/payments/{Guid.NewGuid()}/record", payment);
        Task<Reply> DisburseAsync(DebtApiUser user) => CoreAsync(user, HttpMethod.Post, $"/internal/debt/{Guid.NewGuid()}/disbursement", disbursement);

        // The owner is refused for the date, so only ownership makes the difference below.
        foreach (var reply in new[] { await TryPayAsync(owner, debt, account, 1m), await RecordAsync(owner), await DisburseAsync(owner) })
            reply.ShouldBeRefused(HttpStatusCode.Conflict, "transaction_before_init_date");

        foreach (var (reply, code) in new[]
                 {
                     (await TryPayAsync(stranger, debt, strangersAccount, 1m), "DEBT_NOT_FOUND"),
                     (await TryPayAsync(stranger, strangersDebt, account, 1m), "account_not_found"),
                     (await stranger.PostAsync("", Body().With("disbursement", new { mode = "create", accountId = account, date = early })), "account_not_found"),
                     (await RecordAsync(stranger), "account_not_found"), (await DisburseAsync(stranger), "account_not_found")
                 })
        {
            reply.ShouldBeRefused(HttpStatusCode.NotFound, code);
            reply.Body.ToString().Should().NotContain(initDate);
        }

        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debt_payments")).Should().Be(0);
        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debts")).Should().Be(2, "the refused disbursement left no debt");
        (await owner.CoreRowsAsync()).Concat(await stranger.CoreRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Another_User_Should_Get_404_And_Never_The_Locked_Date_When_The_Balance_Is_Locked()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        DebtApiUser owner = world.NewUser(), stranger = world.NewUser();
        Guid account = await owner.CreateAccountAsync(), strangersAccount = await stranger.CreateAccountAsync();
        var disbursement = new { mode = "create", accountId = account };
        var debt = (await owner.CreateAsync(Body().With("disbursement", disbursement))).Id();
        var strangersDebt = await NewDebtAsync(stranger);
        var transaction = await owner.CreateCoreTransactionAsync(account, spent: 250m);
        await owner.LockCoreBalanceAsync(account);
        var before = await StateAsync(world, owner, debt);
        object link = new
            {
                transactionId = transaction, principal = 250m, interest = 0m, countedInInitialBalance = false, clientIdempotencyKey = Guid.NewGuid()
            },
            payment = new { mode = "create", direction = "borrow", principal = 1m, interest = 0m, accountId = account, paymentDate = "2026-02-03", debtName = "x" };
        Task<Reply> RecordAsync(DebtApiUser user) => CoreAsync(user, HttpMethod.Post, $"/internal/debt/{Guid.NewGuid()}/payments/{Guid.NewGuid()}/record", payment);

        // The owner is refused for the lock and told its date, so only ownership makes the difference below.
        foreach (var reply in new[] { await TryPayAsync(owner, debt, account, 1m), await owner.DeleteAsync($"/{debt}"), await RecordAsync(owner) })
        {
            reply.ShouldBeRefused(HttpStatusCode.Conflict, "transaction_balance_locked");
            reply.Body.Text("message").Should().Contain(DebtApiUser.LockedThrough);
        }

        foreach (var (reply, code) in new[]
                 {
                     (await TryPayAsync(stranger, debt, strangersAccount, 1m), "DEBT_NOT_FOUND"),
                     (await stranger.DeleteAsync($"/{debt}"), "DEBT_NOT_FOUND"),
                     (await TryPayAsync(stranger, strangersDebt, account, 1m), "account_not_found"),
                     (await stranger.PostAsync("", Body().With("disbursement", disbursement)), "account_not_found"),
                     (await stranger.PostAsync($"/{strangersDebt}/payments/link", link), "actual_transaction_not_found"),
                     (await RecordAsync(stranger), "account_not_found")
                 })
        {
            reply.ShouldBeRefused(HttpStatusCode.NotFound, code);
            reply.Body.ToString().Should().NotContain(DebtApiUser.LockedThrough);
        }

        (await StateAsync(world, owner, debt)).Should().Be(before);
        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debt_payments")).Should().Be(0);
        (await world.Fixture.ScalarAsync<long>("SELECT count(*) FROM debts")).Should().Be(2, "the refused disbursement left no debt");
        (await stranger.CoreRowsAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("payment")]
    [InlineData("linked payment")]
    [InlineData("disbursement")]
    [InlineData("linked disbursement")]
    public async Task A_Linked_Transaction_Should_Refuse_Every_Locked_Change_Until_The_Link_Is_Gone(string kind)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        Guid debt;
        Guid? payment = null;
        switch (kind)
        {
            case "payment":
                debt = await NewDebtAsync(user);
                payment = (await PayAsync(user, debt, account, 250m)).Id();
                break;
            case "linked payment":
                debt = await NewDebtAsync(user);
                var existing = await user.CreateCoreTransactionAsync(account, spent: 250m);
                var linked = await user.PostAsync($"/{debt}/payments/link", new
                {
                    transactionId = existing, principal = 250m, interest = 0m, countedInInitialBalance = false, clientIdempotencyKey = Guid.NewGuid()
                });
                linked.Status.Should().Be(HttpStatusCode.Created, linked.Body.ToString());
                payment = linked.Body.Id();
                break;
            default:
                debt = (await user.CreateDisbursedAsync(kind == "disbursement" ? "create" : "link")).DebtId;
                break;
        }

        var transaction = (await user.CoreRowsAsync()).Single().Id;
        var stored = await ReadAsync(user, transaction);
        var row = await CoreStateAsync(user);

        foreach (var (field, value) in new (string, string)[]
                 {
                     ("spentAmount", "1"), ("revenueAmount", "1"), ("accountId", (await user.CreateAccountAsync()).ToString()),
                     ("transactionDate", stored.GetProperty("transactionDate").GetDateTime().AddSeconds(1).ToString("O", CultureInfo.InvariantCulture)),
                     ("deleted", "x")
                 })
        {
            var refused = await PutAsync(user, stored, field, value);
            refused.ShouldBeRefused(HttpStatusCode.Conflict, Locked, $"{field} is locked");
        }

        (await CoreAsync(user, HttpMethod.Delete, $"/api/Transaction/{transaction}")).ShouldBeRefused(HttpStatusCode.Conflict, Locked);
        (await CoreStateAsync(user)).Should().Be(row);

        // The owner comes from the sign-in, so another user's id in the form changes nothing.
        (await PutAsync(user, stored, "userId", Guid.NewGuid().ToString())).Status.Should().Be(HttpStatusCode.OK, "the owner in the form is ignored");
        (await user.QueryCoreAsync($"SELECT user_id FROM transactions WHERE id = '{transaction}'", reader => reader.GetGuid(0)))
            .Should().Equal(user.Id);
        (await PutAsync(user, stored, "description", "Edited")).Status.Should().Be(HttpStatusCode.OK, "the description is not locked");
        var balance = (await user.GetAsync($"/{debt}")).Body.Number("currentBalance");

        if (payment is { } id) (await user.PostAsync($"/{debt}/payments/{id}/cancel")).Status.Should().Be(HttpStatusCode.OK);
        else (await user.DeleteAsync($"/{debt}")).Status.Should().Be(HttpStatusCode.NoContent);
        if (kind == "disbursement")
        {
            (await user.CoreRowsAsync()).Single().Deleted.Should().BeTrue("the debt created it");
            return;
        }

        balance.Should().Be(payment == null ? 500m : 750m);
        (await PutAsync(user, await ReadAsync(user, transaction), kind == "linked disbursement" ? "revenueAmount" : "spentAmount", "1"))
            .Status.Should().Be(HttpStatusCode.OK, "nothing locks it any more");
    }

    // A known limit: the internal endpoints of CoreFinance accept the token of the owner from anyone who reaches its port.
    [Fact]
    public async Task The_Owner_Can_Unlock_A_Transaction_By_Calling_CoreFinance_Directly()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user);
        var payment = (await PayAsync(user, debt, await user.CreateAccountAsync(), 250m)).Id();
        var transaction = (await user.CoreRowsAsync()).Single().Id;
        (await PutAsync(user, await ReadAsync(user, transaction), "spentAmount", "1")).ShouldBeRefused(HttpStatusCode.Conflict, Locked);

        (await CoreAsync(user, HttpMethod.Post, $"/internal/debt/{debt}/payments/{payment}/release")).Status.Should().Be(HttpStatusCode.OK);

        (await PutAsync(user, await ReadAsync(user, transaction), "spentAmount", "1")).Status.Should().Be(HttpStatusCode.OK);
        var detail = (await user.GetAsync($"/{debt}")).Body;
        (detail.Number("currentBalance"), detail.Number("activePaymentCount")).Should().Be((750m, 1m), "PlanningInvestment does not know about it");
    }

    [Fact]
    public async Task A_Closed_Debt_Should_Keep_The_Transactions_Of_Its_Payments_Locked_For_Good()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var debt = await NewDebtAsync(user);
        var payment = (await PayAsync(user, debt, await user.CreateAccountAsync(), 250m)).Id();
        (await user.PostAsync($"/{debt}/close")).Status.Should().Be(HttpStatusCode.OK);
        var row = (await user.CoreRowsAsync()).Single();
        (row.Permanent, row.DebtLinkId).Should().Be((true, payment));
        var before = await StateAsync(world, user, debt);

        (await CoreAsync(user, HttpMethod.Post, $"/internal/debt/{debt}/payments/{payment}/release")).Status.Should().Be(HttpStatusCode.Conflict);
        (await CoreAsync(user, HttpMethod.Delete, $"/internal/debt/{debt}")).Status.Should().Be(HttpStatusCode.Conflict);
        (await user.PostAsync($"/{debt}/payments/{payment}/cancel")).Status.Should().Be(HttpStatusCode.Conflict);
        (await user.DeleteAsync($"/{debt}")).Status.Should().Be(HttpStatusCode.Conflict);
        var stored = await ReadAsync(user, row.Id);
        (await PutAsync(user, stored, "spentAmount", "1")).ShouldBeRefused(HttpStatusCode.Conflict, Locked);
        (await CoreAsync(user, HttpMethod.Delete, $"/api/Account/{stored.Guid("accountId")}")).Status
            .Should().Be(HttpStatusCode.OK, "an account can be deleted, its transactions stay");

        (await StateAsync(world, user, debt)).Should().Be(before);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("link")]
    public async Task A_Closed_Debt_Without_Payments_Should_Be_Deleted_With_Its_Disbursement(string mode)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var (debt, transaction) = await user.CreateDisbursedAsync(mode);
        (await user.PostAsync($"/{debt}/close")).Status.Should().Be(HttpStatusCode.OK);

        (await user.DeleteAsync($"/{debt}")).Status.Should().Be(HttpStatusCode.NoContent);

        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Id, row.Deleted, row.DebtLinkId, row.Permanent).Should().Be((transaction, mode == "create", null, false));
        if (mode == "link")
            (await PutAsync(user, await ReadAsync(user, transaction), "revenueAmount", "1")).Status.Should().Be(HttpStatusCode.OK);
    }

    // ------------------------------------------------------------------ helpers

    private static JsonObjectBody Body() => new(new Dictionary<string, object?>
    {
        ["name"] = "Loan", ["direction"] = "Borrow", ["debtType"] = "PersonalLoan", ["originalAmount"] = 1000m, ["counterparty"] = "Party",
        ["startDate"] = "2026-01-15"
    });

    private static async Task<Guid> NewDebtAsync(DebtApiUser user) => (await user.CreateAsync(Body())).Id();

    private static Task<Reply> TryPayAsync(DebtApiUser user, Guid debt, Guid account, decimal principal, Guid? installment = null) =>
        user.PostAsync($"/{debt}/payments", new JsonObjectBody(new Dictionary<string, object?>
        {
            ["accountId"] = account, ["principal"] = principal, ["interest"] = 0m, ["paymentDate"] = "2026-02-03", ["installmentId"] = installment,
            ["clientIdempotencyKey"] = Guid.NewGuid()
        }));

    private static async Task<JsonElement> PayAsync(DebtApiUser user, Guid debt, Guid account, decimal principal, Guid? installment = null)
    {
        var reply = await TryPayAsync(user, debt, account, principal, installment);
        reply.Status.Should().Be(HttpStatusCode.Created, reply.Body.ToString());
        return reply.Body;
    }

    private static Task<Reply> CoreAsync(DebtApiUser user, HttpMethod method, string path, object? body = null) =>
        Reply.ReadAsync(user.Core.SendAsync(new HttpRequestMessage(method, path) { Content = body == null ? null : JsonContent.Create(body) }));

    private static async Task<JsonElement> ReadAsync(DebtApiUser user, Guid transaction)
    {
        var reply = await CoreAsync(user, HttpMethod.Get, $"/api/Transaction/{transaction}");
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body.ToString());
        return reply.Body;
    }

    // Sends back everything that was read, with one field changed.
    private static Task<Reply> PutAsync(DebtApiUser user, JsonElement stored, string field, string value)
    {
        var form = new Dictionary<string, string> { ["id"] = stored.Id().ToString() };
        foreach (var name in new[] { "accountId", "userId", "transactionDate", "revenueAmount", "spentAmount", "balance", "description", "categoryType" })
            if (stored.TryGetProperty(name, out var current) && current.ValueKind != JsonValueKind.Null) form[name] = current.ToString();
        form[field] = value;
        return Reply.ReadAsync(user.Core.PutAsync($"/api/Transaction/{stored.Id()}", new FormUrlEncodedContent(form)));
    }

    private static async Task<string> CoreStateAsync(DebtApiUser user) => string.Join('\n', await user.QueryCoreAsync("""
        SELECT row_to_json(t)::text FROM (SELECT * FROM transactions WHERE user_id = @user ORDER BY id) t
        UNION ALL SELECT row_to_json(e)::text FROM (SELECT * FROM expected_transactions WHERE user_id = @user ORDER BY id) e
        """, reader => reader.GetString(0)));

    private static async Task<string> StateAsync(DebtApiWorld world, DebtApiUser owner, Guid debt) =>
        await world.RowAsync(debt) + '\n' + await world.Fixture.ScalarAsync<string>(
            $"SELECT COALESCE(string_agg(to_jsonb(p)::text, ',' ORDER BY id), '') FROM debt_payments p WHERE debt_id = '{debt}'")
        + '\n' + await CoreStateAsync(owner);
}
