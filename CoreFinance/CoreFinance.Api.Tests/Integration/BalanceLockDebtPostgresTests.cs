using System.Globalization;
using System.Net;
using System.Text.Json;
using static CoreFinance.Api.Tests.Integration.BalanceLockWritePathPostgresTests;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the internal debt API against a locked account: a write that would add or
///     remove a row of the region answers 409 transaction_balance_locked and changes nothing, with and without the balance
///     lock triggers, while linking, releasing, closing and unlinking locked rows still works.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho API nợ nội bộ với account đang khóa: thao tác thêm hoặc bỏ dòng của đoạn
///     khóa trả 409 transaction_balance_locked và không đổi gì, dù bật hay tắt trigger khóa số dư, còn gắn, hủy, đóng và gỡ
///     liên kết dòng khóa vẫn được.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceLockDebtPostgresTests
{
    private const string TransactionLocked = "transaction_balance_locked";

    // Date-only values are stored as midnight: Inside is before the marker, SameDay after it on its business day.
    private const string Inside = "2026-03-05";
    private const string SameDay = "2026-03-10";
    private const string TooEarly = "2026-01-15";

    /// <summary>
    ///     (EN) A payment or a disbursement that would create a transaction inside the region, and deleting a debt whose
    ///     system-created disbursement is locked, answer 409 {code,message}; transactions, installments, accounts and
    ///     marks stay as they were, with and without the triggers.<br />
    ///     (VI) Thanh toán hoặc giải ngân tạo giao dịch trong đoạn khóa, và xóa khoản nợ có giải ngân do hệ thống tạo đã
    ///     khóa, trả 409 {code,message}; giao dịch, kỳ, account và dấu giữ nguyên, dù bật hay tắt trigger.
    /// </summary>
    [Theory]
    [InlineData("payment", true)]
    [InlineData("payment", false)]
    [InlineData("disbursement", true)]
    [InlineData("disbursement", false)]
    [InlineData("delete-debt", true)]
    [InlineData("delete-debt", false)]
    public async Task DebtWrite_Should_Be_Refused_And_Change_Nothing(string write, bool triggers)
    {
        // Arrange
        await using var world = await World.CreateAsync("lock-debt-refused");
        var debtId = Guid.NewGuid();
        var installmentId = write == "disbursement" ? (Guid?)null : await world.ScheduleAsync(debtId);
        if (write == "delete-debt") await world.OkAsync(world.DisburseAsync(debtId, Inside));
        await world.LockAsync();
        if (!triggers) await DisableLockTriggersAsync(world.Fixture);
        var before = await SnapshotAsync(world.Fixture);

        // Act
        var reply = await SendAsync(write switch
        {
            "payment" => world.PayAsync(debtId, Inside, installmentId),
            "disbursement" => world.DisburseAsync(debtId, Inside),
            _ => world.Api.DeleteAsync(Debt(debtId))
        });

        // Assert
        AssertRefused(reply, TransactionLocked, write);
        (await SnapshotAsync(world.Fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) On locked rows a payment and a disbursement can be linked, a payment released, a debt closed and a debt
    ///     deleted that only unlinks; a disbursement created after the marker on its business day can be deleted with its
    ///     debt. The locked rows stay locked and are not deleted.<br />
    ///     (VI) Trên dòng khóa gắn được thanh toán và giải ngân, hủy được thanh toán, đóng được khoản nợ và xóa được khoản
    ///     nợ chỉ gỡ liên kết; giải ngân tạo sau mốc trong cùng ngày nghiệp vụ xóa được cùng khoản nợ. Dòng khóa vẫn khóa và
    ///     không bị xóa.
    /// </summary>
    [Fact]
    public async Task DebtWrite_Should_Succeed_When_The_Region_Is_Not_Changed()
    {
        // Arrange
        await using var world = await World.CreateAsync("lock-debt-allowed");
        var debtId = Guid.NewGuid();
        var installmentId = await world.ScheduleAsync(debtId);
        await world.LockAsync();
        var paymentId = Guid.NewGuid();
        var unlinked = Guid.NewGuid();
        var created = Guid.NewGuid();

        object PaymentLink() => new
        {
            mode = "link", direction = "borrow", principal = 800m, interest = 50m, transactionId = world.Marker,
            installmentId
        };

        // Act and assert: every call answers 200.
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(debtId)}/payments/{paymentId}/record", PaymentLink()));
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(debtId)}/payments/{paymentId}/release", new { }));
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(debtId)}/payments/{Guid.NewGuid()}/record",
            PaymentLink()));
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(debtId)}/close", new { }));
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(unlinked)}/disbursement",
            new { mode = "link", direction = "borrow", amount = 5000m, transactionId = world.First }));
        await world.OkAsync(world.Api.DeleteAsync(Debt(unlinked)));
        await world.OkAsync(world.DisburseAsync(created, SameDay));
        await world.OkAsync(world.Api.DeleteAsync(Debt(created)));

        // Assert
        var rows = await world.Fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters()
            .ToListAsync());
        rows.Single(row => row.Id == world.Marker).Should().Match<Transaction>(row =>
            row.IsBalanceLocked && row.IsDeleted == null && row.DebtId == debtId && row.DebtLinkPermanent);
        rows.Single(row => row.Id == world.First).Should().Match<Transaction>(row =>
            row.IsBalanceLocked && row.IsDeleted == null && row.DebtId == null);
        rows.Should().ContainSingle(row => row.DebtCreationRef == created).Which.IsDeleted.Should().NotBeNull();
    }

    /// <summary>
    ///     (EN) A debt write that also breaks a rule or starts before InitDate is answered for that before the lock, and
    ///     another owner's locked account or row is not found, without the locked date; nothing changes.<br />
    ///     (VI) Thao tác nợ còn sai dữ liệu hoặc trước InitDate được trả lời theo lỗi đó trước đoạn khóa, còn account hoặc
    ///     dòng đang khóa của người khác thì không tìm thấy và không lộ ngày khóa; không gì đổi.
    /// </summary>
    [Fact]
    public async Task DebtWrite_Should_Check_Data_InitDate_And_Owner_Before_The_Lock()
    {
        // Arrange
        await using var world = await World.CreateAsync("lock-debt-order");
        await world.LockAsync();
        using var caller = await world.Fixture.LoginAsync("lock-debt-caller");
        var debtId = Guid.NewGuid();
        var before = await SnapshotAsync(world.Fixture);

        // Act
        var earlyPayment = await SendAsync(world.PayAsync(debtId, TooEarly, null));
        var earlyDisbursement = await SendAsync(world.DisburseAsync(debtId, TooEarly));
        var invalidPayment = await SendAsync(world.PayAsync(debtId, Inside, null, principal: -1m));
        var invalidDisbursement = await SendAsync(world.DisburseAsync(debtId, Inside, amount: 0m));
        Reply[] foreign =
        [
            await SendAsync(caller.PostJsonAsync($"{Debt(debtId)}/payments/{Guid.NewGuid()}/record",
                PaymentBody(world.AccountId, Inside, null, 800m))),
            await SendAsync(caller.PostJsonAsync($"{Debt(debtId)}/disbursement",
                DisbursementBody(world.AccountId, Inside, 5000m))),
            await SendAsync(caller.PostJsonAsync($"{Debt(debtId)}/disbursement",
                new { mode = "link", direction = "borrow", amount = 5000m, transactionId = world.First }))
        ];

        // Assert
        AssertError(earlyPayment, HttpStatusCode.Conflict, "transaction_before_init_date", "payment");
        AssertError(earlyDisbursement, HttpStatusCode.Conflict, "transaction_before_init_date", "disbursement");
        invalidPayment.Status.Should().Be(HttpStatusCode.BadRequest, invalidPayment.Body);
        invalidDisbursement.Status.Should().Be(HttpStatusCode.BadRequest, invalidDisbursement.Body);
        foreach (var reply in foreign)
        {
            reply.Status.Should().Be(HttpStatusCode.NotFound, reply.Body);
            reply.Body.Should().NotContain(LockedThrough).And.NotContain(TransactionLocked);
        }

        (await SnapshotAsync(world.Fixture)).Should().Be(before);
    }

    private static string Debt(Guid debtId) => $"/internal/debt/{debtId}";

    private static object PaymentBody(Guid accountId, string paymentDate, Guid? installmentId, decimal principal) =>
        new
        {
            mode = "create", direction = "borrow", principal, interest = 50m, accountId, paymentDate, installmentId,
            debtName = "Car loan"
        };

    private static object DisbursementBody(Guid accountId, string date, decimal amount) =>
        new { mode = "create", direction = "borrow", amount, accountId, date, debtName = "Car loan" };

    // A VND account with a received and a spent row up to the marker, not locked until LockAsync.
    private sealed class World : IAsyncDisposable
    {
        private World(Thm3PostgresFixture fixture, BackendFinanceClient api)
        {
            Fixture = fixture;
            Api = api;
        }

        public Thm3PostgresFixture Fixture { get; }
        public BackendFinanceClient Api { get; }
        public Guid AccountId { get; private set; }
        public Guid First { get; private set; }
        public Guid Marker { get; private set; }

        public static async Task<World> CreateAsync(string prefix)
        {
            var fixture = await Thm3PostgresFixture.CreateAsync();
            try
            {
                var world = new World(fixture, await fixture.LoginAsync(prefix));
                world.AccountId = await world.Api.CreateAccountAsync("Debt account");
                // The amounts a linked disbursement and a linked payment of the tests need.
                world.First = await world.CreateRowAsync("2026-03-01T09:00:00", spent: "0", revenue: "5000");
                world.Marker = await world.CreateRowAsync("2026-03-09T20:00:00", spent: "850", revenue: "0");
                return world;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public Task LockAsync() => LockThroughAsync(Fixture, Marker);

        public async Task<Guid> ScheduleAsync(Guid debtId)
        {
            var reply = await OkAsync(Api.PostJsonAsync($"{Debt(debtId)}/schedules/1", new
            {
                direction = "borrow", firstDueDate = "2026-04-30", debtName = "Car loan",
                installments = new[] { new { principal = 800m, interest = 50m } }
            }));
            using var document = JsonDocument.Parse(reply.Body);
            return document.RootElement.GetProperty("installments")[0].GetProperty("id").GetGuid();
        }

        public Task<HttpResponseMessage> PayAsync(Guid debtId, string date, Guid? installmentId,
            decimal principal = 800m) =>
            Api.PostJsonAsync($"{Debt(debtId)}/payments/{Guid.NewGuid()}/record",
                PaymentBody(AccountId, date, installmentId, principal));

        public Task<HttpResponseMessage> DisburseAsync(Guid debtId, string date, decimal amount = 5000m) =>
            Api.PostJsonAsync($"{Debt(debtId)}/disbursement", DisbursementBody(AccountId, date, amount));

        public async Task<Reply> OkAsync(Task<HttpResponseMessage> request)
        {
            var reply = await SendAsync(request);
            reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
            return reply;
        }

        public async ValueTask DisposeAsync()
        {
            Api.Dispose();
            await Fixture.DisposeAsync();
        }

        private async Task<Guid> CreateRowAsync(string date, string spent, string revenue)
        {
            using var response = await Api.PostFormAsync("/api/Transaction", new Dictionary<string, string>
            {
                ["AccountId"] = AccountId.ToString(), ["TransactionDate"] = date, ["SpentAmount"] = spent,
                ["RevenueAmount"] = revenue,
                ["CategoryType"] = string.Equals(spent, "0", StringComparison.Ordinal) ? "Income" : "Expense"
            });
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return await BackendFinanceClient.IdOf(response);
        }
    }
}
