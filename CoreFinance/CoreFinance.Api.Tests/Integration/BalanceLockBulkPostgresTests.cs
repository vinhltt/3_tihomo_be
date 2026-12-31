using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoreFinance.Api.BackgroundServices;
using CoreFinance.Domain.Constants;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof that the bulk create refuses the locked region with 409 and the index of every
///     offending row without writing anything, also with the balance lock triggers switched off, that resends and keys keep
///     working around the lock, and that the recalculation of the previous release still runs on locked data.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật rằng tạo lô từ chối đoạn khóa bằng 409 kèm chỉ số mọi dòng vi phạm mà không
///     ghi gì, cả khi tắt trigger khóa số dư, rằng gửi lại và key vẫn đúng quanh thao tác khóa, và câu tính lại của bản
///     phát hành trước vẫn chạy trên dữ liệu có dòng khóa.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceLockBulkPostgresTests
{
    private const string TransactionRoute = "/api/Transaction";
    private const string BulkRoute = "/api/Transaction/bulk";
    private const string AccountRoute = "/api/Account";
    private const string TransactionLocked = "transaction_balance_locked";

    // AccountBalanceRepository.RecalculateSql as of commit afd24e9, the release before the balance lock: it does not
    // know is_balance_locked. It is what runs on locked data after a rollback of the API, so keep it as it was.
    private const string PreviousReleaseRecalculateSql = """
        WITH running AS (
          SELECT t.id, a.initial_balance + SUM(t.revenue_amount - t.spent_amount)
                 OVER (ORDER BY t.transaction_date, t.no, t.id ROWS UNBOUNDED PRECEDING) AS balance
          FROM transactions t JOIN accounts a ON a.id = t.account_id
          WHERE a.id = @account AND a.user_id = @owner AND t.user_id = @owner AND t.is_deleted IS NULL
        ), updated AS (
          UPDATE transactions t SET balance = r.balance FROM running r
          WHERE t.id = r.id AND (@from::timestamp IS NULL OR t.transaction_date >= @from)
            AND t.balance IS DISTINCT FROM r.balance
        )
        UPDATE accounts a SET current_balance = a.initial_balance + COALESCE((
          SELECT SUM(t.revenue_amount - t.spent_amount) FROM transactions t
          WHERE t.account_id = a.id AND t.user_id = @owner AND t.is_deleted IS NULL), 0)
        WHERE a.id = @account AND a.user_id = @owner;
        """;

    // Stored as UTC, so the marker is on the business day BalanceLockWritePathPostgresTests.LockedThrough.
    private static readonly DateTime MarkerDate = new(2026, 3, 9, 20, 0, 0);

    // ------------------------------------------------------------------ refused batches

    /// <summary>
    ///     (EN) A batch answers 409 {code,message,rowIndexes} with every row before the marker in ascending order, the dates
    ///     compared as stored UTC, and writes no transaction, key record or mark change; with and without the triggers.<br />
    ///     (VI) Lô trả 409 {code,message,rowIndexes} với mọi dòng đứng trước mốc theo thứ tự tăng dần, ngày so theo giá trị
    ///     UTC đã lưu, và không ghi giao dịch, bản ghi key hay thay đổi dấu nào; dù bật hay tắt trigger.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Bulk_Should_Answer_409_With_Every_Row_In_The_Locked_Region(bool triggers)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "lock-bulk");
        var (accountId, _) = await SeedLockedAsync(fixture, caller.Api);
        if (!triggers) await BalanceLockWritePathPostgresTests.DisableLockTriggersAsync(fixture);
        var before = await BalanceLockWritePathPostgresTests.SnapshotAsync(fixture);

        // Act
        var reply = await PostBulkAsync(caller, accountId, NewKey(),
            Row("2026-03-09T19:59:59"), Row("2026-03-09T20:00:00"), Row("2026-03-20T09:00:00"),
            Row("2026-03-05T09:00:00"), Row("2026-03-10T01:00:00"), Row("2026-03-10T02:00:00+07:00"));

        // Assert
        AssertBulkRefused(reply, 0, 3, 5);
        (await BalanceLockWritePathPostgresTests.SnapshotAsync(fixture)).Should().Be(before);
        (await RecordCountAsync(fixture)).Should().Be(0);
    }

    /// <summary>
    ///     (EN) A batch of one row in the locked region answers index 0.<br />
    ///     (VI) Lô một dòng nằm trong đoạn khóa trả chỉ số 0.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_409_With_The_Index_Of_A_Single_Row()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "lock-bulk-one");
        var (accountId, _) = await SeedLockedAsync(fixture, caller.Api);
        var before = await BalanceLockWritePathPostgresTests.SnapshotAsync(fixture);

        // Act
        var reply = await PostBulkAsync(caller, accountId, null, Row("2026-03-05T09:00:00"));

        // Assert
        AssertBulkRefused(reply, 0);
        (await BalanceLockWritePathPostgresTests.SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) Rows at the instant of the marker or later on its business day are created, because their No is higher; with
    ///     and without the triggers.<br />
    ///     (VI) Dòng đúng thời điểm của mốc hoặc muộn hơn trong cùng ngày nghiệp vụ được tạo vì có No lớn hơn; dù bật hay
    ///     tắt trigger.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Bulk_Should_Create_Rows_After_The_Marker_On_Its_Business_Day(bool triggers)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "lock-bulk-after");
        var (accountId, _) = await SeedLockedAsync(fixture, caller.Api);
        if (!triggers) await BalanceLockWritePathPostgresTests.DisableLockTriggersAsync(fixture);

        // Act
        var reply = await PostBulkAsync(caller, accountId, null,
            Row("2026-03-09T20:00:00"), Row("2026-03-10T01:00:00"));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        var ids = Ids(reply);
        (await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters()
                .CountAsync(row => ids.Contains(row.Id) && !row.IsBalanceLocked)))
            .Should().Be(2);
    }

    // ------------------------------------------------------------------ order of the checks

    /// <summary>
    ///     (EN) A batch into the locked region that also has a row error answers 400 on that row, and one that also has a row
    ///     before InitDate answers transaction_before_init_date with that index only; nothing is written.<br />
    ///     (VI) Lô chạm đoạn khóa mà còn dòng sai dữ liệu thì trả 400 ở dòng đó, còn dòng trước InitDate thì trả
    ///     transaction_before_init_date chỉ với chỉ số đó; không ghi gì.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Report_Row_And_InitDate_Errors_Before_The_Lock()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "lock-bulk-order");
        // InitDate of the seeded account is BalanceLockWritePathPostgresTests.AccountInitDate.
        var (accountId, _) = await SeedLockedAsync(fixture, caller.Api);
        var before = await BalanceLockWritePathPostgresTests.SnapshotAsync(fixture);

        // Act
        var rowError = await PostBulkAsync(caller, accountId, null,
            Row("2026-03-05T09:00:00"), Row("2026-03-20T09:00:00", spent: -1));
        var initDate = await PostBulkAsync(caller, accountId, null,
            Row("2026-03-05T09:00:00"), Row("2026-01-15T09:00:00"), Row("2026-03-20T09:00:00"),
            Row("2026-03-04T09:00:00"));

        // Assert
        rowError.Status.Should().Be(HttpStatusCode.BadRequest, rowError.Raw);
        rowError.Json.GetProperty("errors").EnumerateObject().Select(property => property.Name).Should()
            .Equal("items[1].spentAmount");
        initDate.Status.Should().Be(HttpStatusCode.Conflict, initDate.Raw);
        initDate.Json.GetProperty("code").GetString().Should().Be("transaction_before_init_date");
        RowIndexes(initDate).Should().Equal(1);
        (await BalanceLockWritePathPostgresTests.SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A batch for a locked account of another owner answers the account error only, without the date locked through
    ///     or row indexes.<br />
    ///     (VI) Lô cho account đang khóa của người khác chỉ trả lỗi account, không kèm ngày đã khóa tới hay chỉ số dòng.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Not_Reveal_The_Lock_Of_Another_Owner()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "lock-bulk-owner");
        using var other = await LoginAsync(fixture, "lock-bulk-foreign");
        var (foreignId, _) = await SeedLockedAsync(fixture, other.Api);
        var before = await BalanceLockWritePathPostgresTests.SnapshotAsync(fixture);

        // Act
        var reply = await PostBulkAsync(caller, foreignId, NewKey(), Row("2026-03-05T09:00:00"));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.BadRequest, reply.Raw);
        reply.Json.GetProperty("errors").EnumerateObject().Select(property => property.Name).Should()
            .Equal("accountId");
        reply.Raw.Should().NotContain(BalanceLockWritePathPostgresTests.LockedThrough).And.NotContain("rowIndexes");
        (await BalanceLockWritePathPostgresTests.SnapshotAsync(fixture)).Should().Be(before);
        (await RecordCountAsync(fixture)).Should().Be(0);
    }

    // ------------------------------------------------------------------ idempotency key

    /// <summary>
    ///     (EN) A resend of a successful batch after its rows were locked answers 200 with the same ids and writes nothing,
    ///     while the same content under a new key is refused.<br />
    ///     (VI) Gửi lại lô đã thành công sau khi các dòng của nó bị khóa trả 200 với đúng id cũ và không ghi gì, còn cùng nội
    ///     dung với key mới thì bị từ chối.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_The_Stored_Ids_When_The_Rows_Were_Locked_After_The_Send()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "lock-bulk-resend");
        var accountId = await caller.Api.CreateAccountAsync("Resent account");
        var key = NewKey();
        object[] rows = [Row("2026-03-02T09:00:00"), Row("2026-03-03T09:00:00")];
        var first = await PostBulkAsync(caller, accountId, key, rows);
        first.Status.Should().Be(HttpStatusCode.OK, first.Raw);
        var marker = await CreateRowAsync(caller.Api, accountId, MarkerDate, 20m);
        await BalanceLockWritePathPostgresTests.LockThroughAsync(fixture, marker);
        var before = await BalanceLockWritePathPostgresTests.SnapshotAsync(fixture);

        // Act
        var again = await PostBulkAsync(caller, accountId, key, rows);
        var newKey = await PostBulkAsync(caller, accountId, NewKey(), rows);

        // Assert
        again.Status.Should().Be(HttpStatusCode.OK, again.Raw);
        Ids(again).Should().Equal(Ids(first));
        newKey.Status.Should().Be(HttpStatusCode.Conflict, newKey.Raw);
        newKey.Json.GetProperty("code").GetString().Should().Be(TransactionLocked);
        (await BalanceLockWritePathPostgresTests.SnapshotAsync(fixture)).Should().Be(before);
        (await RecordCountAsync(fixture)).Should().Be(1);
    }

    /// <summary>
    ///     (EN) A refused batch keeps no key: after unlocking, the same key and content create the rows.<br />
    ///     (VI) Lô bị từ chối không giữ key: sau khi mở khóa, cùng key và nội dung tạo được các dòng.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Accept_The_Key_Of_A_Refused_Batch_After_Unlock()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "lock-bulk-unlock");
        var (accountId, _) = await SeedLockedAsync(fixture, caller.Api);
        var key = NewKey();
        var row = Row("2026-03-05T09:00:00");
        var refused = await PostBulkAsync(caller, accountId, key, row);
        refused.Status.Should().Be(HttpStatusCode.Conflict, refused.Raw);
        refused.Json.GetProperty("code").GetString().Should().Be(TransactionLocked);
        (await RecordCountAsync(fixture)).Should().Be(0);
        using (var unlocked = await caller.Api.PostFormAsync($"{AccountRoute}/{accountId}/unlock-balance",
                   new Dictionary<string, string>()))
            unlocked.StatusCode.Should().Be(HttpStatusCode.OK, await unlocked.Content.ReadAsStringAsync());

        // Act
        var reply = await PostBulkAsync(caller, accountId, key, row);

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        Ids(reply).Should().ContainSingle();
        (await RecordCountAsync(fixture)).Should().Be(1);
    }

    // ------------------------------------------------------------------ rollback of the API

    /// <summary>
    ///     (EN) The recalculation statement of the previous release runs on an account with locked rows whose balances are
    ///     right: it leaves those rows untouched and recalculates the rows after the marker and the current balance.<br />
    ///     (VI) Câu tính lại của bản phát hành trước chạy trên account có dòng khóa với số dư đúng: không chạm các dòng đó và
    ///     tính lại các dòng sau mốc cùng số dư hiện tại.
    /// </summary>
    [Fact]
    public async Task Previous_Release_Recalculation_Should_Run_And_Leave_Locked_Rows_Unchanged()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var caller = await LoginAsync(fixture, "lock-bulk-rollback");
        // The account starts at 1,000,000.
        var accountId = await caller.Api.CreateAccountAsync("Rolled back account");
        await CreateRowAsync(caller.Api, accountId, new DateTime(2026, 3, 1, 9, 0, 0), 10m);
        var marker = await CreateRowAsync(caller.Api, accountId, MarkerDate, 20m);
        await CreateRowAsync(caller.Api, accountId, new DateTime(2026, 3, 20, 9, 0, 0), 30m);
        clock.Advance(TimeSpan.FromSeconds(11));
        await ActivatorUtilities.CreateInstance<BalanceRecalculationWorker>(fixture.Factory.Services)
            .RunOnceAsync(CancellationToken.None);
        await BalanceLockWritePathPostgresTests.LockThroughAsync(fixture, marker);
        // Not recalculated yet: this row has no balance and the one after it is stale.
        await CreateRowAsync(caller.Api, accountId, new DateTime(2026, 3, 15, 9, 0, 0), 50m);
        var locked = await LockedRowsAsync(fixture);
        locked.Select(row => row.Balance).Should().Equal(999_990m, 999_970m);

        // Act
        await fixture.ExecuteSqlAsync(PreviousReleaseRecalculateSql,
            new NpgsqlParameter("account", accountId), new NpgsqlParameter("owner", caller.Api.UserId),
            // From the first row, so the locked rows are in the range of the statement.
            new NpgsqlParameter("from", NpgsqlDbType.Timestamp) { Value = DBNull.Value });

        // Assert
        (await LockedRowsAsync(fixture)).Should().Equal(locked);
        (await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters()
                .Where(row => !row.IsBalanceLocked).OrderBy(row => row.TransactionDate)
                .Select(row => row.Balance).ToListAsync()))
            .Should().Equal(999_920m, 999_890m);
        (await fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters()
                .Where(account => account.Id == accountId).Select(account => account.CurrentBalance).SingleAsync()))
            .Should().Be(999_890m);
    }

    // ------------------------------------------------------------------ data

    // A row before the marker and the marker, locked through the marker.
    private static async Task<(Guid Account, Guid Marker)> SeedLockedAsync(Thm3PostgresFixture fixture,
        BackendFinanceClient api)
    {
        var accountId = await api.CreateAccountAsync("Locked bulk account");
        await CreateRowAsync(api, accountId, new DateTime(2026, 3, 1, 9, 0, 0), 10m);
        var marker = await CreateRowAsync(api, accountId, MarkerDate, 20m);
        await BalanceLockWritePathPostgresTests.LockThroughAsync(fixture, marker);
        return (accountId, marker);
    }

    private static async Task<Guid> CreateRowAsync(BackendFinanceClient api, Guid accountId, DateTime date,
        decimal spent)
    {
        using var response = await api.PostFormAsync(TransactionRoute, new Dictionary<string, string>
        {
            ["AccountId"] = accountId.ToString(),
            ["TransactionDate"] = date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["SpentAmount"] = spent.ToString(CultureInfo.InvariantCulture),
            ["RevenueAmount"] = "0",
            ["CategoryType"] = "Expense"
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BackendFinanceClient.IdOf(response);
    }

    private static Task<int> RecordCountAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.IdempotencyRecords.IgnoreQueryFilters().CountAsync());

    private sealed record LockedRow(Guid Id, decimal? Balance, uint Version);

    // Version is xmin, so an update that writes the same balance shows too.
    private static Task<List<LockedRow>> LockedRowsAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.IsBalanceLocked).OrderBy(row => row.TransactionDate)
            .Select(row => new LockedRow(row.Id, row.Balance, row.Version))
            .ToListAsync());

    // ------------------------------------------------------------------ requests and replies

    private sealed record Caller(HttpClient Http, BackendFinanceClient Api) : IDisposable
    {
        public void Dispose() => Api.Dispose();
    }

    // Keeps the HttpClient, which the Idempotency-Key header needs.
    private static async Task<Caller> LoginAsync(Thm3PostgresFixture fixture, string prefix)
    {
        var token = await fixture.LoginTokenAsync(prefix);
        var http = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        return new Caller(http, BackendFinanceClient.Authenticate(http, token));
    }

    private static string NewKey() => Guid.CreateVersion7().ToString();

    private static Dictionary<string, object?> Row(string date, decimal spent = 10m) => new()
    {
        ["transactionDate"] = date,
        ["spentAmount"] = spent,
        ["revenueAmount"] = 0m,
        ["categoryType"] = "Expense",
        ["description"] = "bulk row"
    };

    private sealed record Reply(HttpStatusCode Status, string Raw, JsonElement Json);

    private static async Task<Reply> PostBulkAsync(Caller caller, Guid accountId, string? key, params object[] items)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BulkRoute)
            { Content = JsonContent.Create(new { accountId, items }) };
        if (key != null) request.Headers.Add("Idempotency-Key", key);
        using var response = await caller.Http.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(raw);
        return new Reply(response.StatusCode, raw, document.RootElement.Clone());
    }

    private static Guid[] Ids(Reply reply) =>
        reply.Json.GetProperty("ids").EnumerateArray().Select(id => id.GetGuid()).ToArray();

    private static int[] RowIndexes(Reply reply) =>
        reply.Json.GetProperty("rowIndexes").EnumerateArray().Select(index => index.GetInt32()).ToArray();

    private static void AssertBulkRefused(Reply reply, params int[] rowIndexes)
    {
        reply.Status.Should().Be(HttpStatusCode.Conflict, reply.Raw);
        reply.Json.EnumerateObject().Select(property => property.Name).Should()
            .BeEquivalentTo(["code", "message", "rowIndexes"], reply.Raw);
        reply.Json.GetProperty("code").GetString().Should().Be(TransactionLocked);
        reply.Json.GetProperty("message").GetString().Should().Be(string.Format(CultureInfo.InvariantCulture,
            CoreFinanceMessages.TransactionBalanceLockedFormat, BalanceLockWritePathPostgresTests.LockedThrough));
        RowIndexes(reply).Should().Equal(rowIndexes);
    }

    // Only the current time is controlled: timers stay real.
    private sealed class TestClock : TimeProvider
    {
        private long _utcTicks = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
    }
}
