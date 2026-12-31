using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Tests.Shared.Helpers;

namespace PlanningInvestment.Application.Tests.Integration;

/// <summary>
///     What is left when the connection between the two services breaks, with the real CoreFinance and real databases. (EN)<br />
///     Điều còn lại khi kết nối giữa hai service đứt, với CoreFinance thật và cơ sở dữ liệu thật. (VI)
/// </summary>
[Trait("Category", "Characterization")]
public class DebtAcceptanceFaultInjectionTests
{
    private const int Times = 100;
    private const int AtOnce = 25;

    [Theory]
    [InlineData("Borrow")]
    [InlineData("Lend")]
    public async Task A_Payment_Cut_After_CoreFinance_Stored_It_Should_Warn_And_Be_Applied_Once_By_One_Resync(string direction)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, direction);
        world.Faults.Break("/record", afterSend: true);

        var payment = await PayAsync(user, debt, account, 300m, 20m, Guid.NewGuid());

        payment.Text("status").Should().Be("Pending");
        var stored = (await user.CoreRowsAsync()).Should().ContainSingle("CoreFinance stored the transaction before the cut").Subject;
        (stored.Received + stored.Spent, stored.DebtLinkId).Should().Be((320m, payment.Id()));
        await ShouldBeAsync(user, debt, 1000m, warns: true);
        (await user.PostAsync($"/{debt}/payments/{payment.Id()}/resync")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, "CORE_FINANCE_UNAVAILABLE");
        await ShouldBeAsync(user, debt, 1000m, warns: true);

        world.Faults.Clear();
        var applied = await user.PostAsync($"/{debt}/payments/{payment.Id()}/resync");
        (applied.Status, applied.Body.Text("status"), applied.Body.Guid("transactionId")).Should().Be((HttpStatusCode.OK, "Applied", stored.Id));
        await ShouldBeAsync(user, debt, 700m, warns: false);

        for (var i = 0; i < Times; i++)
            (await user.PostAsync($"/{debt}/payments/{payment.Id()}/resync")).Status.Should().Be(HttpStatusCode.OK);
        foreach (var reply in await TogetherAsync(() => user.PostAsync($"/{debt}/payments/{payment.Id()}/resync")))
            reply.Status.Should().Be(HttpStatusCode.OK, reply.Body.ToString());

        await ShouldBeAsync(user, debt, 700m, warns: false);
        (await user.CoreRowsAsync()).Should().Equal(stored);
        (await HistoryAsync(user, debt)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_Payment_CoreFinance_Stored_Should_Be_Sent_Again_Without_The_Start_Of_The_Account_Blocking_It()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, "Borrow");
        var key = Guid.NewGuid();
        world.Faults.Break("/record", afterSend: true);
        var payment = await PayAsync(user, debt, account, 300m, 0m, key);
        payment.Text("status").Should().Be("Pending");
        world.Faults.Clear();
        // The API only moves the start of an account earlier, so the test writes the later day itself.
        (await user.QueryCoreAsync($"UPDATE accounts SET init_date = '2026-02-04' WHERE id = '{account}' AND user_id = @user RETURNING id",
            reader => reader.GetGuid(0))).Should().Equal(account);
        (await TryPayAsync(user, debt, account, 1m, 0m, Guid.NewGuid())).ShouldBeRefused(HttpStatusCode.Conflict, "transaction_before_init_date");

        var resynced = await user.PostAsync($"/{debt}/payments/{payment.Id()}/resync");
        var repeated = await PayAsync(user, debt, account, 300m, 0m, key);

        (resynced.Status, resynced.Body.Text("status")).Should().Be((HttpStatusCode.OK, "Applied"));
        (repeated.Id(), repeated.Text("status")).Should().Be((payment.Id(), "Applied"));
        (await user.CoreRowsAsync()).Should().ContainSingle().Which.Id.Should().Be(resynced.Body.Guid("transactionId"));
        await ShouldBeAsync(user, debt, 700m, warns: false);
    }

    // An accepted limit: only the first call takes a refused payment back, so one that already waits stays until its owner cancels it.
    [Fact]
    public async Task A_Waiting_Payment_Before_The_Start_Of_The_Account_Should_Wait_Until_It_Is_Cancelled()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync(initDate: "2026-02-04");
        var debt = await NewDebtAsync(user, "Borrow");
        world.Faults.Break("/record", afterSend: false);
        var payment = (await PayAsync(user, debt, account, 300m, 0m, Guid.NewGuid())).Id();
        world.Faults.Clear();

        (await user.PostAsync($"/{debt}/payments/{payment}/resync")).ShouldBeRefused(HttpStatusCode.Conflict, "transaction_before_init_date");

        await ShouldBeAsync(user, debt, 1000m, warns: true);
        await world.Fixture.ExecuteAsync($"UPDATE debt_payments SET created_at = now() - interval '61 seconds' WHERE id = '{payment}'");
        (await user.PostAsync($"/{debt}/payments/{payment}/cancel")).Status.Should().Be(HttpStatusCode.OK);
        await ShouldBeAsync(user, debt, 1000m, warns: false);
        (await user.CoreRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_Payment_CoreFinance_Stored_Should_Be_Sent_Again_When_Its_Transaction_Was_Locked_Meanwhile()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, "Borrow");
        var key = Guid.NewGuid();
        world.Faults.Break("/record", afterSend: true);
        var payment = await PayAsync(user, debt, account, 300m, 0m, key);
        payment.Text("status").Should().Be("Pending");
        world.Faults.Clear();
        await user.LockCoreBalanceAsync(account);
        var rows = await user.CoreRowsAsync();
        (await TryPayAsync(user, debt, account, 1m, 0m, Guid.NewGuid())).ShouldBeRefused(HttpStatusCode.Conflict, "transaction_balance_locked");

        var resynced = await user.PostAsync($"/{debt}/payments/{payment.Id()}/resync");
        var repeated = await PayAsync(user, debt, account, 300m, 0m, key);

        (resynced.Status, resynced.Body.Text("status")).Should().Be((HttpStatusCode.OK, "Applied"));
        (repeated.Id(), repeated.Text("status")).Should().Be((payment.Id(), "Applied"));
        (await user.CoreRowsAsync()).Should().Equal(rows, "the stored transaction is found and no second one is written");
        await ShouldBeAsync(user, debt, 700m, warns: false);
    }

    // The same accepted limit as for the start of the account; here the owner can also unlock the balance.
    [Fact]
    public async Task A_Waiting_Payment_In_The_Locked_Region_Should_Wait_Until_It_Is_Cancelled_Or_The_Region_Is_Unlocked()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, "Borrow");
        world.Faults.Break("/record", afterSend: false);
        var cancelled = (await PayAsync(user, debt, account, 300m, 0m, Guid.NewGuid())).Id();
        var unlocked = (await PayAsync(user, debt, account, 200m, 0m, Guid.NewGuid())).Id();
        world.Faults.Clear();
        await user.LockCoreBalanceAsync(account);
        var rows = await user.CoreRowsAsync();

        foreach (var payment in new[] { cancelled, unlocked })
            (await user.PostAsync($"/{debt}/payments/{payment}/resync")).ShouldBeRefused(HttpStatusCode.Conflict, "transaction_balance_locked");

        (await HistoryAsync(user, debt)).Select(payment => payment.Text("status")).Should().Equal("Pending", "Pending");
        await ShouldBeAsync(user, debt, 1000m, warns: true);
        await world.Fixture.ExecuteAsync($"UPDATE debt_payments SET created_at = now() - interval '61 seconds' WHERE id = '{cancelled}'");
        (await user.PostAsync($"/{debt}/payments/{cancelled}/cancel")).Status.Should().Be(HttpStatusCode.OK);
        await ShouldBeAsync(user, debt, 1000m, warns: true);
        (await user.CoreRowsAsync()).Should().Equal(rows);

        await user.UnlockCoreBalanceAsync(account);
        (await user.PostAsync($"/{debt}/payments/{unlocked}/resync")).Body.Text("status").Should().Be("Applied");
        await ShouldBeAsync(user, debt, 800m, warns: false);
        (await user.CoreRowsAsync()).Where(row => row.DebtId == debt).Should().ContainSingle().Which.DebtLinkId.Should().Be(unlocked);
    }

    [Fact]
    public async Task One_Payment_Sent_Many_Times_Should_Create_One_Transaction_And_Lower_The_Balance_Once()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, "Borrow");
        var key = Guid.NewGuid();

        var replies = await TogetherAsync(() => TryPayAsync(user, debt, account, 300m, 0m, key));
        for (var i = 0; i < Times; i++) replies.Add(await TryPayAsync(user, debt, account, 300m, 0m, key));

        replies.Should().OnlyContain(reply => reply.Status == HttpStatusCode.Created);
        replies.Select(reply => reply.Body.Id()).Distinct().Should().ContainSingle();
        (await user.CoreRowsAsync()).Should().ContainSingle();
        await ShouldBeAsync(user, debt, 700m, warns: false);
    }

    [Fact]
    public async Task One_Payment_Sent_Many_Times_To_CoreFinance_Itself_Should_Create_One_Transaction()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        Guid debt = Guid.NewGuid(), payment = Guid.NewGuid();
        var body = new
        {
            mode = "create", direction = "borrow", principal = 300m, interest = 0m, accountId = account, paymentDate = "2026-02-03", debtName = "Loan"
        };
        Task<Reply> Record() => Reply.ReadAsync(user.Core.PostAsync($"/internal/debt/{debt}/payments/{payment}/record", JsonContent.Create(body)));

        var replies = await TogetherAsync(Record);
        for (var i = 0; i < Times; i++) replies.Add(await Record());

        replies.Should().OnlyContain(reply => reply.Status == HttpStatusCode.OK);
        replies.Select(reply => reply.Body.Guid("transactionId")).Distinct().Should().ContainSingle();
        (await user.CoreRowsAsync()).Should().ContainSingle();
    }

    // The other tests host PlanningInvestment themselves; this one calls the two running services with a token of Identity.
    [Fact]
    public async Task One_Payment_Sent_Many_Times_To_The_Running_Services_Should_Lower_The_Balance_Once()
    {
        using HttpClient debts = ExternalBackend.Client("planning"), core = ExternalBackend.Client("corefinance");
        debts.DefaultRequestHeaders.Authorization = core.DefaultRequestHeaders.Authorization =
            ExternalBackend.Bearer(await ExternalBackend.LoginThroughGatewayAsync(ExternalBackend.NewUser("debt-repeat")));
        var user = new DebtApiUser(Guid.Empty, debts, core);
        var account = await user.CreateAccountAsync();
        user = user with
        {
            Id = (await user.QueryCoreAsync($"SELECT user_id FROM accounts WHERE id = '{account}' AND @user IS NOT NULL", reader => reader.GetGuid(0))).Single()
        };
        var debt = await NewDebtAsync(user, "Borrow");
        var key = Guid.NewGuid();

        var replies = await TogetherAsync(() => TryPayAsync(user, debt, account, 300m, 0m, key));
        for (var i = 0; i < Times; i++) replies.Add(await TryPayAsync(user, debt, account, 300m, 0m, key));
        replies.Should().OnlyContain(reply => reply.Status == HttpStatusCode.Created);
        var payment = replies.Select(reply => reply.Body.Id()).Distinct().Should().ContainSingle().Subject;
        var resyncs = await TogetherAsync(() => user.PostAsync($"/{debt}/payments/{payment}/resync"));
        for (var i = 0; i < Times; i++) resyncs.Add(await user.PostAsync($"/{debt}/payments/{payment}/resync"));

        resyncs.Should().OnlyContain(reply => reply.Status == HttpStatusCode.OK);
        (await user.CoreRowsAsync()).Should().ContainSingle().Which.DebtLinkId.Should().Be(payment);
        await ShouldBeAsync(user, debt, 700m, warns: false);
        (await HistoryAsync(user, debt)).Should().ContainSingle();
    }

    [Fact]
    public async Task Different_Payments_Sent_Together_Should_Never_Take_More_Than_The_Balance()
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var account = await user.CreateAccountAsync();
        var debt = await NewDebtAsync(user, "Borrow");

        var replies = await TogetherAsync(() => TryPayAsync(user, debt, account, 300m, 0m, Guid.NewGuid()));

        replies.Count(reply => reply.Status == HttpStatusCode.Created).Should().Be(3);
        replies.Where(reply => reply.Status != HttpStatusCode.Created).Should().OnlyContain(reply => reply.Status == HttpStatusCode.Conflict);
        await ShouldBeAsync(user, debt, 100m, warns: false);
        (await user.CoreRowsAsync()).Should().HaveCount(3);
    }

    [Theory]
    [InlineData("create", false)]
    [InlineData("create", true)]
    [InlineData("link", false)]
    [InlineData("link", true)]
    public async Task A_Deletion_Cut_Half_Way_Should_Leave_No_Dangling_Link_And_Finish_On_Resync(string mode, bool afterSend)
    {
        await using var world = await DebtApiWorld.CreateAsync();
        var user = world.NewUser();
        var (debt, transaction) = await user.CreateDisbursedAsync(mode);
        world.Faults.Break($"/internal/debt/{debt}", afterSend);

        (await user.DeleteAsync($"/{debt}")).ShouldBeRefused(HttpStatusCode.ServiceUnavailable, "CORE_FINANCE_UNAVAILABLE");

        (await user.GetAsync($"/{debt}")).Body.Text("pendingOperation").Should().Be("Deleting", "the debt stays until its transaction is dealt with");
        var row = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (row.Deleted, row.DebtLinkId == null).Should().Be((afterSend && mode == "create", afterSend));

        world.Faults.Clear();
        (await user.PostAsync($"/{debt}/resync")).Status.Should().Be(HttpStatusCode.NoContent);
        (await user.GetAsync($"/{debt}")).Status.Should().Be(HttpStatusCode.NotFound);
        var left = (await user.CoreRowsAsync()).Should().ContainSingle().Subject;
        (left.Id, left.Deleted, left.DebtLinkId).Should().Be((transaction, mode == "create", null));
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<Guid> NewDebtAsync(DebtApiUser user, string direction) => (await user.CreateAsync(new JsonObjectBody(
        new Dictionary<string, object?>
        {
            ["name"] = "Loan", ["direction"] = direction, ["debtType"] = "Other", ["originalAmount"] = 1000m, ["counterparty"] = "Party",
            ["startDate"] = "2026-01-15"
        }))).Id();

    private static Task<Reply> TryPayAsync(DebtApiUser user, Guid debt, Guid account, decimal principal, decimal interest, Guid key) =>
        user.PostAsync($"/{debt}/payments", new JsonObjectBody(new Dictionary<string, object?>
        {
            ["accountId"] = account, ["principal"] = principal, ["interest"] = interest, ["paymentDate"] = "2026-02-03", ["clientIdempotencyKey"] = key
        }));

    private static async Task<JsonElement> PayAsync(DebtApiUser user, Guid debt, Guid account, decimal principal, decimal interest, Guid key)
    {
        var reply = await TryPayAsync(user, debt, account, principal, interest, key);
        reply.Status.Should().Be(HttpStatusCode.Created, reply.Body.ToString());
        return reply.Body;
    }

    private static async Task<List<Reply>> TogetherAsync(Func<Task<Reply>> send)
    {
        var replies = new List<Reply>();
        for (var sent = 0; sent < Times; sent += AtOnce)
            replies.AddRange(await Task.WhenAll(Enumerable.Range(0, AtOnce).Select(_ => send())));
        return replies;
    }

    private static async Task<List<JsonElement>> HistoryAsync(DebtApiUser user, Guid debt) =>
        (await user.GetAsync($"/{debt}/payments")).Body.EnumerateArray().ToList();

    private static async Task ShouldBeAsync(DebtApiUser user, Guid debt, decimal balance, bool warns)
    {
        var detail = (await user.GetAsync($"/{debt}")).Body;
        (detail.Number("currentBalance"), detail.Flag("hasPendingPayments")).Should().Be((balance, warns));
        var listed = (await user.PostAsync("/filter", new { })).Body.GetProperty("data").EnumerateArray().Single(row => row.Id() == debt);
        listed.Flag("hasPendingPayments").Should().Be(warns, "the list warns as well");
    }
}
