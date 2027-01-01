using System.Diagnostics;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CoreFinance.Api.BackgroundServices;
using CoreFinance.Domain.Constants;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using NpgsqlTypes;
using Tests.Shared.Helpers;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of lock to and unlock of an account and of the lock information the APIs return:
///     routes, forms, status codes, the order of the checks, refusals that change nothing, concurrency and the time of a
///     large lock. Balances are calculated by an explicit worker pass after a controllable clock moved. What the triggers
///     refuse is proven by <see cref="BalanceLockSchemaPostgresTests" />.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho lock to và unlock của account cùng thông tin khóa mà API trả: route,
///     form, mã trạng thái, thứ tự kiểm, từ chối mà không đổi gì, ghi đồng thời và thời gian khóa đoạn lớn. Số dư do một
///     lượt worker gọi tường minh tính sau khi dịch đồng hồ điều khiển được. Những gì trigger từ chối do
///     <see cref="BalanceLockSchemaPostgresTests" /> chứng minh.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceLockApiPostgresTests(ITestOutputHelper output)
{
    private const string TransactionRoute = "/api/Transaction";
    private const string AccountRoute = "/api/Account";
    private const string InvalidTarget = "balance_lock_invalid_target";
    private const string TargetChanged = "balance_lock_target_changed";
    private const string Pending = "balance_lock_pending";
    private const string Mismatch = "balance_lock_mismatch";
    private const string LimitMismatch = "available_limit_lock_mismatch";

    // The CreditLimit of the card of SeedCardAsync.
    private const string CreditLimit = "40000000";

    private const string SnapshotSql = """
        SELECT concat(
          (SELECT jsonb_agg(to_jsonb(t) || jsonb_build_object('xmin', t.xmin::text) ORDER BY t.id) FROM transactions t),
          (SELECT jsonb_agg(to_jsonb(a) || jsonb_build_object('xmin', a.xmin::text) ORDER BY a.id) FROM accounts a),
          (SELECT jsonb_agg(to_jsonb(s) || jsonb_build_object('xmin', s.xmin::text) ORDER BY s.account_id)
           FROM account_balance_states s))
        """;

    // One second more than the quiet time of a mark.
    private static readonly TimeSpan PastQuietTime = TimeSpan.FromSeconds(11);

    // The stored dates of rows 2 and 3 are one day before their UTC+7 business dates, 2026-03-10 and 2026-03-15.
    private static readonly (DateTime Date, decimal Amount)[] Rows =
    [
        (new DateTime(2026, 3, 1, 9, 0, 0), 100.25m),
        (new DateTime(2026, 3, 5, 9, 0, 0), -30.40m),
        (new DateTime(2026, 3, 9, 20, 0, 0), -10.10m),
        (new DateTime(2026, 3, 14, 20, 0, 0), -5.05m),
        (new DateTime(2026, 3, 20, 9, 0, 0), 7.00m)
    ];

    // The balances of those rows on top of the opening balance of 1000000.
    private static readonly decimal[] Balances =
        [1_000_100.25m, 1_000_069.85m, 1_000_059.75m, 1_000_054.70m, 1_000_061.70m];

    // ------------------------------------------------------------------ transaction view

    /// <summary>
    ///     (EN) Create, update, get and list return isBalanceLocked and the version as a string; every write of the row,
    ///     the lock included, gives a new version, and the flag is true only on the locked row.<br />
    ///     (VI) Tạo, sửa, đọc và danh sách trả isBalanceLocked và version dạng chuỗi; mọi lần ghi dòng, kể cả khóa, cho
    ///     version mới, và cờ chỉ true trên dòng khóa.
    /// </summary>
    [Fact]
    public async Task Transaction_Should_Return_The_Lock_Flag_And_A_Version_That_Changes_With_Every_Write()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-view");
        var accountId = await api.CreateAccountAsync("Viewed account");

        // Act
        var (createStatus, created) =
            await SendAsync(api.PostFormAsync(TransactionRoute, TransactionForm(accountId, Rows[0].Date, -10m)));
        createStatus.Should().Be(HttpStatusCode.OK, created);
        var id = Json(created).GetProperty("id").GetGuid();
        var read = await GetTransactionAsync(api, id);
        var form = TransactionForm(accountId, Rows[0].Date, -20m);
        form["Id"] = id.ToString();
        var (updateStatus, updated) = await SendAsync(api.PutFormAsync($"{TransactionRoute}/{id}", form));
        updateStatus.Should().Be(HttpStatusCode.OK, updated);
        var reread = await GetTransactionAsync(api, id);
        var later = await CreateTransactionAsync(api, accountId, Rows[1].Date);
        var listed = await ListAsync(api);

        // Assert
        var createdState = StateOf(Json(created));
        var updatedState = StateOf(Json(updated));
        createdState.Locked.Should().BeFalse();
        updatedState.Locked.Should().BeFalse();
        StateOf(read).Should().Be(createdState);
        StateOf(reread).Should().Be(updatedState);
        updatedState.Version.Should().NotBe(createdState.Version);
        StateOf(listed.Single(row => row.GetProperty("id").GetGuid() == id)).Should().Be(updatedState);

        // Act
        await SettleAsync(fixture, clock);
        var beforeLock = await VersionAsync(api, id);
        await LockThroughAsync(api, accountId, id);
        var locked = await GetTransactionAsync(api, id);
        listed = await ListAsync(api);

        // Assert
        StateOf(locked).Locked.Should().BeTrue();
        StateOf(locked).Version.Should().NotBe(beforeLock);
        StateOf(listed.Single(row => row.GetProperty("id").GetGuid() == id)).Should().Be(StateOf(locked));
        StateOf(listed.Single(row => row.GetProperty("id").GetGuid() == later)).Locked.Should().BeFalse();
    }

    /// <summary>
    ///     (EN) The transaction list can be sorted by version in both directions.<br />
    ///     (VI) Danh sách giao dịch sắp xếp được theo version theo cả hai chiều.
    /// </summary>
    [Fact]
    public async Task Transaction_List_Should_Sort_By_Version()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-api-sort");
        var accountId = await api.CreateAccountAsync("Sorted account");
        var first = await CreateTransactionAsync(api, accountId, Rows[0].Date);
        await CreateTransactionAsync(api, accountId, Rows[1].Date);
        await CreateTransactionAsync(api, accountId, Rows[2].Date);
        // The oldest row gets the newest version, so no other order of the rows passes for the version order.
        var form = TransactionForm(accountId, Rows[0].Date, -20m);
        form["Id"] = first.ToString();
        var (updateStatus, updated) = await SendAsync(api.PutFormAsync($"{TransactionRoute}/{first}", form));
        updateStatus.Should().Be(HttpStatusCode.OK, updated);

        foreach (var direction in new[] { 0, 1 })
        {
            // Act
            var rows = await ListAsync(api, new { orders = new[] { new { field = "Version", direction } } });

            // Assert
            var versions = rows.Select(row => StateOf(row).Version).ToList();
            if (direction == 1) versions.Reverse();
            versions.Should().HaveCount(3).And.OnlyHaveUniqueItems();
            // Text order and number order differ only when the values differ in length; either is a version order.
            (versions.SequenceEqual(versions.Order(StringComparer.Ordinal)) ||
             versions.SequenceEqual(versions.OrderBy(uint.Parse)))
                .Should().BeTrue($"direction {direction} returned {string.Join(", ", versions)}");
        }
    }

    // ------------------------------------------------------------------ lock to

    /// <summary>
    ///     (EN) Lock to flags every row up to the target, moves the marker and returns the account with the id, date and
    ///     balance of that row, which a later read repeats. A second lock moves forward from the marker. A soft-deleted
    ///     row with a wrong balance inside the region neither blocks the lock nor gets the flag, and no other account is
    ///     touched.<br />
    ///     (VI) Lock to đặt cờ mọi dòng tới đích, dời mốc và trả account kèm id, ngày và số dư của dòng đó, lần đọc sau
    ///     vẫn vậy. Lần khóa thứ hai tiến tiếp từ mốc. Dòng đã xóa mềm có số dư sai trong đoạn không chặn việc khóa và
    ///     không bị đặt cờ, và không account nào khác bị đụng.
    /// </summary>
    [Fact]
    public async Task LockTo_Should_Lock_Through_The_Target_And_Move_Forward()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-forward");
        var ledger = await SeedAsync(fixture, clock, api);
        var otherAccount = await api.CreateAccountAsync("Untouched account");
        await CreateTransactionAsync(api, otherAccount, Rows[0].Date);
        var deleted = await CreateTransactionAsync(api, ledger.Account, Rows[0].Date.AddHours(1));
        await DeleteAsync(api, $"{TransactionRoute}/{deleted}");
        await SettleAsync(fixture, clock);
        await SetRowAsync(fixture, deleted, "balance = NULL, balance_bank = 555555.55");

        // Act
        var first = await LockThroughAsync(api, ledger.Account, ledger.Rows[1]);

        // Assert
        AssertDetail(first, ledger, 1);
        await AssertLockedAsync(fixture, ledger, 2);

        // Act
        var second = await LockThroughAsync(api, ledger.Account, ledger.Rows[4]);
        var (status, read) = await SendAsync(api.GetAsync($"{AccountRoute}/{ledger.Account}"));

        // Assert
        AssertDetail(second, ledger, 4);
        status.Should().Be(HttpStatusCode.OK, read);
        AssertDetail(read, ledger, 4);
        await AssertLockedAsync(fixture, ledger, 5);
        (await ScalarAsync(fixture, "SELECT count(*)::text FROM transactions WHERE is_balance_locked"))
            .Should().Be("5");
    }

    /// <summary>
    ///     (EN) The region follows the date, then No with a missing one last, then the id: rows of one instant are locked
    ///     and unlocked in that order, whatever order they were created in.<br />
    ///     (VI) Đoạn khóa theo ngày, rồi No với No trống xếp cuối, rồi id: các dòng cùng thời điểm được khóa và mở theo
    ///     thứ tự đó, bất kể thứ tự tạo.
    /// </summary>
    [Fact]
    public async Task LockTo_And_Unlock_Should_Follow_Date_Then_No_Then_Id()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-order");
        var accountId = await api.CreateAccountAsync("Ordered account");

        async Task<Guid> CreateAsync(DateTime date, int no)
        {
            var form = TransactionForm(accountId, date, -10m);
            form["No"] = no.ToString(CultureInfo.InvariantCulture);
            using var response = await api.PostFormAsync(TransactionRoute, form);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return await BackendFinanceClient.IdOf(response);
        }

        var third = await CreateAsync(Rows[1].Date, 3);
        var withoutNo = await CreateAsync(Rows[1].Date, 4);
        var twins = new[] { await CreateAsync(Rows[1].Date, 2), await CreateAsync(Rows[1].Date, 2) }.Order().ToArray();
        var second = await CreateAsync(Rows[1].Date, 1);
        var earlier = await CreateAsync(Rows[0].Date, 9);
        await SetRowAsync(fixture, withoutNo, "no = NULL");
        await SettleAsync(fixture, clock);
        var ledger = new Ledger(accountId, [earlier, second, twins[0], twins[1], third, withoutNo]);

        // Act
        await LockThroughAsync(api, accountId, twins[0]);

        // Assert
        await AssertLockedAsync(fixture, ledger, 3);

        // Act
        await LockThroughAsync(api, accountId, withoutNo);

        // Assert
        await AssertLockedAsync(fixture, ledger, 6);

        // Act
        var (status, body) = await UnlockAsync(api, accountId, twins[1]);

        // Assert
        status.Should().Be(HttpStatusCode.OK, body);
        await AssertLockedAsync(fixture, ledger, 4);
    }

    /// <summary>
    ///     (EN) Lock to the current marker succeeds with a version that is no longer current and writes nothing.<br />
    ///     (VI) Lock to đúng mốc hiện tại thành công với version đã cũ và không ghi gì.
    /// </summary>
    [Fact]
    public async Task LockTo_The_Current_Marker_Should_Change_Nothing_With_A_Stale_Version()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-again");
        var ledger = await SeedAsync(fixture, clock, api);
        var seen = await VersionAsync(api, ledger.Rows[1]);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[1]);
        (await VersionAsync(api, ledger.Rows[1])).Should().NotBe(seen, "the lock changed the row");
        var before = await ScalarAsync(fixture, SnapshotSql);

        // Act
        var (status, body) = await LockAsync(api, ledger.Account, ledger.Rows[1], seen);

        // Assert
        status.Should().Be(HttpStatusCode.OK, body);
        AssertDetail(body, ledger, 1);
        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) With the marker on the second row, a lock is refused with one 409 code per cause and changes nothing. With
    ///     several causes the order is: target before the marker, version, failed recalculation, missing balance, pending
    ///     recalculation, statement balance. A missing or wrong balance is reported with the business date of the first such
    ///     row and without amounts; a failed recalculation that starts after the target changes no message.<br />
    ///     (VI) Với mốc ở dòng thứ hai, khóa bị từ chối bằng một mã 409 cho mỗi nguyên nhân và không đổi gì. Khi có nhiều
    ///     nguyên nhân, thứ tự là: đích trước mốc, version, tính lại lỗi, số dư trống, chờ tính lại, số sao kê. Số dư trống
    ///     hoặc lệch được báo kèm ngày nghiệp vụ của dòng vi phạm đầu tiên và không nêu số tiền; lần tính lại lỗi bắt đầu
    ///     sau đích không đổi thông báo nào.
    /// </summary>
    /// <param name="faults">(EN) What is wrong, space separated.<br />(VI) Những gì sai, cách nhau bởi dấu cách.</param>
    /// <param name="code">(EN) The expected code.<br />(VI) Mã mong đợi.</param>
    /// <param name="expected">
    ///     (EN) The expected message, or its format when it names a date.<br />
    ///     (VI) Thông báo mong đợi, hoặc định dạng của nó khi có nêu ngày.
    /// </param>
    /// <param name="date">(EN) The date the message names, if any.<br />(VI) Ngày thông báo nêu, nếu có.</param>
    [Theory]
    [InlineData("mark-on-target", Pending, CoreFinanceMessages.BalanceLockPending, null)]
    [InlineData("mark-before-target", Pending, CoreFinanceMessages.BalanceLockPending, null)]
    [InlineData("mark-before-marker", Pending, CoreFinanceMessages.BalanceLockPending, null)]
    [InlineData("mark-without-date", Pending, CoreFinanceMessages.BalanceLockPending, null)]
    [InlineData("null-balance-middle", Pending, CoreFinanceMessages.BalanceLockMissingBalanceFormat, "2026-03-10")]
    [InlineData("null-balance-target", Pending, CoreFinanceMessages.BalanceLockMissingBalanceFormat, "2026-03-15")]
    [InlineData("null-balance-target null-balance-middle", Pending,
        CoreFinanceMessages.BalanceLockMissingBalanceFormat, "2026-03-10")]
    [InlineData("mark-on-target null-balance-middle", Pending, CoreFinanceMessages.BalanceLockMissingBalanceFormat,
        "2026-03-10")]
    [InlineData("failed-mark-after-target null-balance-middle", Pending,
        CoreFinanceMessages.BalanceLockMissingBalanceFormat, "2026-03-10")]
    [InlineData("statement-differs-middle", Mismatch, CoreFinanceMessages.BalanceLockMismatchFormat, "2026-03-10")]
    [InlineData("statement-differs-target", Mismatch, CoreFinanceMessages.BalanceLockMismatchFormat, "2026-03-15")]
    [InlineData("statement-differs-target statement-differs-middle", Mismatch,
        CoreFinanceMessages.BalanceLockMismatchFormat, "2026-03-10")]
    [InlineData("target-before-marker", InvalidTarget, CoreFinanceMessages.BalanceLockInvalidTarget, null)]
    [InlineData("target-before-marker stale-version", InvalidTarget, CoreFinanceMessages.BalanceLockInvalidTarget,
        null)]
    [InlineData("stale-version", TargetChanged, CoreFinanceMessages.BalanceLockTargetChanged, null)]
    [InlineData("stale-version mark-on-target", TargetChanged, CoreFinanceMessages.BalanceLockTargetChanged, null)]
    [InlineData("stale-version failed-mark", TargetChanged, CoreFinanceMessages.BalanceLockTargetChanged, null)]
    [InlineData("stale-version statement-differs-middle", TargetChanged,
        CoreFinanceMessages.BalanceLockTargetChanged, null)]
    [InlineData("mark-on-target statement-differs-middle", Pending, CoreFinanceMessages.BalanceLockPending, null)]
    [InlineData("null-balance-target statement-differs-middle", Pending,
        CoreFinanceMessages.BalanceLockMissingBalanceFormat, "2026-03-15")]
    public async Task LockTo_Should_Refuse_And_Change_Nothing(string faults, string code, string expected, string? date)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-refused");
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[1]);
        var list = faults.Split(' ');
        var target = ledger.Rows[list.Contains("target-before-marker") ? 0 : 3];
        foreach (var fault in list.Except(["stale-version", "target-before-marker"]))
            await ApplyAsync(fixture, ledger, fault);
        var version = await VersionAsync(api, target);
        if (list.Contains("stale-version")) await SetRowAsync(fixture, target, "description = 'Changed since read'");
        var before = await ScalarAsync(fixture, SnapshotSql);

        // Act
        var reply = await LockAsync(api, ledger.Account, target, version);

        // Assert
        var message = AssertError(reply, HttpStatusCode.Conflict, code, faults);
        message.Should().Be(string.Format(CultureInfo.InvariantCulture, expected, date), faults);
        if (date != null)
        {
            message.Should().Contain(date);
            message.Should().NotContainAny("1000", "1,000", "1.000", "555555", "555,555", "555.555");
        }

        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
        await AssertLockedAsync(fixture, ledger, 2);
    }

    /// <summary>
    ///     (EN) When the recalculation of the region to lock has failed, the 409 stays balance_lock_pending and its message,
    ///     in English and Vietnamese, asks the user to request a recalculation, also when a balance of the region is missing
    ///     or differs from the statement; nothing changes.<br />
    ///     (VI) Khi việc tính lại đoạn cần khóa đã lỗi, mã 409 vẫn là balance_lock_pending và thông báo, bằng tiếng Anh và
    ///     tiếng Việt, bảo người dùng yêu cầu tính lại, kể cả khi trong đoạn còn số dư trống hoặc lệch số sao kê; không gì
    ///     đổi.
    /// </summary>
    /// <param name="faults">(EN) What is wrong, space separated.<br />(VI) Những gì sai, cách nhau bởi dấu cách.</param>
    [Theory]
    [InlineData("failed-mark")]
    [InlineData("failed-mark-on-target")]
    [InlineData("failed-mark-before-marker")]
    [InlineData("failed-mark-without-date")]
    [InlineData("failed-mark null-balance-middle")]
    [InlineData("failed-mark null-balance-target")]
    [InlineData("failed-mark statement-differs-middle")]
    public async Task LockTo_Should_Ask_For_A_Recalculation_When_It_Has_Failed(string faults)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-failed");
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[1]);
        foreach (var fault in faults.Split(' '))
            await ApplyAsync(fixture, ledger, fault);
        var version = await VersionAsync(api, ledger.Rows[3]);
        var before = await ScalarAsync(fixture, SnapshotSql);

        // Act
        var reply = await LockAsync(api, ledger.Account, ledger.Rows[3], version);

        // Assert
        var message = AssertError(reply, HttpStatusCode.Conflict, Pending, faults);
        message.Should().Be(CoreFinanceMessages.BalanceLockRecalculationFailed, faults);
        var languages = message.Split(" / ");
        languages.Should().HaveCount(2);
        languages[0].Should().ContainEquivalentOf("request").And.ContainEquivalentOf("recalculat");
        languages[1].Should().ContainEquivalentOf("yêu cầu tính lại");
        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
        await AssertLockedAsync(fixture, ledger, 2);
    }

    /// <summary>
    ///     (EN) A version that is no longer current is refused before any flag is written: no statement that sets
    ///     is_balance_locked runs, whereas the lock with the current version runs one.<br />
    ///     (VI) Version đã cũ bị từ chối trước khi ghi cờ: không câu lệnh nào đặt is_balance_locked được chạy, còn lệnh khóa
    ///     với version hiện tại thì có.
    /// </summary>
    [Fact]
    public async Task LockTo_With_A_Stale_Version_Should_Not_Write_Any_Flag()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-stale");
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[1]);
        var stale = await VersionAsync(api, ledger.Rows[3]);
        await SetRowAsync(fixture, ledger.Rows[3], "description = 'Changed since read'");
        var current = await VersionAsync(api, ledger.Rows[3]);
        // A sequence is not rolled back, so it also counts the statements of a refused lock.
        await fixture.ExecuteSqlAsync(
            "CREATE SEQUENCE flag_statements; " +
            "CREATE FUNCTION count_flag_statement() RETURNS trigger LANGUAGE plpgsql AS " +
            "$$ BEGIN PERFORM nextval('flag_statements'); RETURN NULL; END $$; " +
            "CREATE TRIGGER count_flag_statement BEFORE UPDATE OF is_balance_locked ON transactions " +
            "FOR EACH STATEMENT EXECUTE FUNCTION count_flag_statement()");
        const string statementsSql =
            "SELECT (CASE WHEN is_called THEN last_value ELSE 0 END)::text FROM flag_statements";

        // Act
        var refused = await LockAsync(api, ledger.Account, ledger.Rows[3], stale);

        // Assert
        AssertError(refused, HttpStatusCode.Conflict, TargetChanged, "a stale version");
        (await ScalarAsync(fixture, statementsSql)).Should().Be("0");

        // Act
        var (status, body) = await LockAsync(api, ledger.Account, ledger.Rows[3], current);

        // Assert
        status.Should().Be(HttpStatusCode.OK, body);
        (await ScalarAsync(fixture, statementsSql)).Should().NotBe("0", "the counter sees the statement of a lock");
    }

    /// <summary>
    ///     (EN) What lies after the target, an up to date mark and a statement balance equal to the balance do not block a
    ///     lock.<br />
    ///     (VI) Những gì nằm sau đích, dấu đã cập nhật và số sao kê bằng số dư không chặn việc khóa.
    /// </summary>
    [Theory]
    [InlineData("mark-after-target")]
    [InlineData("failed-mark-after-target")]
    [InlineData("up-to-date-mark")]
    [InlineData("statement-matches")]
    [InlineData("statement-differs-after-target")]
    [InlineData("null-balance-after-target")]
    public async Task LockTo_Should_Succeed_When_The_Region_Is_Reconciled(string condition)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-allowed");
        var ledger = await SeedAsync(fixture, clock, api);
        await ApplyAsync(fixture, ledger, condition);
        var version = await VersionAsync(api, ledger.Rows[3]);

        // Act
        var (status, body) = await LockAsync(api, ledger.Account, ledger.Rows[3], version);

        // Assert
        status.Should().Be(HttpStatusCode.OK, body);
        await AssertLockedAsync(fixture, ledger, 4);
    }

    /// <summary>
    ///     (EN) A missing, empty, negative, fractional, too large or non-numeric version is 400 on version, on the current
    ///     marker too, and changes nothing.<br />
    ///     (VI) Version thiếu, rỗng, âm, lẻ, quá lớn hoặc không phải số trả 400 trên version, kể cả với mốc hiện tại, và
    ///     không đổi gì.
    /// </summary>
    [Theory]
    [InlineData(null, 3)]
    [InlineData("", 3)]
    [InlineData("abc", 3)]
    [InlineData("-1", 3)]
    [InlineData("1.5", 3)]
    [InlineData("4294967296", 3)]
    [InlineData(null, 1)]
    [InlineData("abc", 1)]
    public async Task LockTo_Should_Answer_400_For_A_Missing_Or_Malformed_Version(string? version, int target)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-input");
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[1]);
        var before = await ScalarAsync(fixture, SnapshotSql);

        // Act
        var (status, body) = await LockAsync(api, ledger.Account, ledger.Rows[target], version);

        // Assert
        status.Should().Be(HttpStatusCode.BadRequest, body);
        Json(body).GetProperty("errors").EnumerateObject().Select(error => error.Name.ToLowerInvariant())
            .Should().Contain("version");
        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) Ten thousand rows are locked in under five seconds (SC-006).<br />
    ///     (VI) Khóa mười nghìn dòng trong dưới năm giây (SC-006).
    /// </summary>
    [Fact]
    public async Task LockTo_Should_Lock_Ten_Thousand_Rows_Within_Five_Seconds()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-large");
        // A small lock first, so that the start of the host and of the queries is not measured.
        var small = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, small.Account, small.Rows[0]);
        var accountId = await api.CreateAccountAsync("Large account");
        await fixture.ExecuteSqlAsync("""
            INSERT INTO transactions (id, user_id, account_id, transaction_date, no, revenue_amount, spent_amount,
                balance, balance_bank, category_type, sync_misa, sync_sms, vn, created_at, updated_at)
            SELECT gen_random_uuid(), @owner, @account, timestamp '2020-01-01' + g * interval '1 hour', 1, 1, 0,
                1000000 + g, 1000000 + g, 0, false, false, false, now(), now()
            FROM generate_series(1, 10000) g
            """, new NpgsqlParameter("owner", api.UserId), new NpgsqlParameter("account", accountId));
        var last = Guid.Parse(await ScalarAsync(fixture,
            "SELECT id::text FROM transactions WHERE account_id = @id ORDER BY transaction_date DESC LIMIT 1",
            IdParameter(accountId)));
        var version = await VersionAsync(api, last);

        // Act
        var watch = Stopwatch.StartNew();
        var (status, body) = await LockAsync(api, accountId, last, version);
        watch.Stop();

        // Assert
        output.WriteLine($"Lock to over 10000 rows: {watch.ElapsedMilliseconds} ms");
        status.Should().Be(HttpStatusCode.OK, body);
        Json(body).GetProperty("lastLockedBalance").GetDecimal().Should().Be(1_010_000m);
        (await ScalarAsync(fixture,
                "SELECT count(*)::text FROM transactions WHERE account_id = @id AND is_balance_locked",
                IdParameter(accountId)))
            .Should().Be("10000");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    // ------------------------------------------------------------------ lock to and the available limit of a card

    /// <summary>
    ///     (EN) With the marker on the second row of a card, a row of the region whose statement limit differs from its
    ///     available limit refuses the lock with 409 available_limit_lock_mismatch: a bilingual message with the business
    ///     date of the first such row and no amount. A statement balance that differs anywhere in the region, a missing
    ///     balance, a pending recalculation and a stale version are reported first. Nothing changes.<br />
    ///     (VI) Với mốc ở dòng thứ hai của thẻ, dòng trong đoạn có số khả dụng ngân hàng báo lệch số khả dụng làm lock bị
    ///     từ chối 409 available_limit_lock_mismatch: thông báo song ngữ có ngày nghiệp vụ của dòng lệch đầu tiên và không
    ///     có số tiền. Số dư sao kê lệch ở bất kỳ đâu trong đoạn, số dư trống, chờ tính lại và version cũ được báo trước.
    ///     Không gì đổi.
    /// </summary>
    /// <param name="faults">(EN) What is wrong, space separated.<br />(VI) Những gì sai, cách nhau bởi dấu cách.</param>
    /// <param name="code">(EN) The expected code.<br />(VI) Mã mong đợi.</param>
    /// <param name="date">(EN) The date the message names, if any.<br />(VI) Ngày thông báo nêu, nếu có.</param>
    [Theory]
    [InlineData("limit-differs-middle", LimitMismatch, "2026-03-10")]
    [InlineData("limit-differs-target", LimitMismatch, "2026-03-15")]
    [InlineData("limit-differs-target limit-differs-middle", LimitMismatch, "2026-03-10")]
    [InlineData("limit-differs-middle statement-differs-middle", Mismatch, "2026-03-10")]
    [InlineData("limit-differs-middle statement-differs-target", Mismatch, "2026-03-15")]
    [InlineData("limit-differs-target statement-differs-middle", Mismatch, "2026-03-10")]
    [InlineData("limit-differs-middle null-balance-target", Pending, "2026-03-15")]
    [InlineData("limit-differs-middle mark-on-target", Pending, null)]
    [InlineData("limit-differs-middle stale-version", TargetChanged, null)]
    public async Task LockTo_Should_Check_The_Available_Limit_Of_A_Card_After_The_Balances(string faults, string code,
        string? date)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-card-refused");
        var ledger = await SeedCardAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[1]);
        var list = faults.Split(' ');
        foreach (var fault in list.Except(["stale-version"]))
            await ApplyAsync(fixture, ledger, fault);
        var version = await VersionAsync(api, ledger.Rows[3]);
        if (list.Contains("stale-version"))
            await SetRowAsync(fixture, ledger.Rows[3], "description = 'Changed since read'");
        var before = await ScalarAsync(fixture, SnapshotSql);

        // Act
        var reply = await LockAsync(api, ledger.Account, ledger.Rows[3], version);

        // Assert
        var message = AssertError(reply, HttpStatusCode.Conflict, code, faults);
        if (code == LimitMismatch)
            AssertDatedWithoutAmounts(message, date!);
        else
            message.Should().Be(code switch
            {
                Mismatch => string.Format(CultureInfo.InvariantCulture,
                    CoreFinanceMessages.BalanceLockMismatchFormat, date),
                TargetChanged => CoreFinanceMessages.BalanceLockTargetChanged,
                _ when date != null => string.Format(CultureInfo.InvariantCulture,
                    CoreFinanceMessages.BalanceLockMissingBalanceFormat, date),
                _ => CoreFinanceMessages.BalanceLockPending
            }, faults);
        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
        await AssertLockedAsync(fixture, ledger, 2);
    }

    /// <summary>
    ///     (EN) A card locks when no row of the region has two different limits: the statement limits equal the computed
    ///     ones, differ only after the target or on a soft deleted row, or one of the two numbers is missing, the
    ///     computed one on a card without CreditLimit.<br />
    ///     (VI) Thẻ khóa được khi không dòng nào trong đoạn có hai số hạn mức khác nhau: số ngân hàng báo bằng số tính
    ///     được, chỉ lệch sau dòng đích hoặc ở dòng đã xóa mềm, hoặc thiếu một trong hai số, số tính được trên thẻ chưa có
    ///     CreditLimit.
    /// </summary>
    /// <param name="condition">(EN) The state of the two limits.<br />(VI) Trạng thái của hai số hạn mức.</param>
    [Theory]
    [InlineData("limit-matches")]
    [InlineData("limit-differs-after-target")]
    [InlineData("limit-differs-on-a-deleted-row")]
    [InlineData("statement-limit-missing")]
    [InlineData("computed-limit-missing")]
    public async Task LockTo_Should_Lock_A_Card_When_No_Row_Has_Two_Different_Limits(string condition)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-card-allowed");
        var withoutLimit = condition == "computed-limit-missing";
        var ledger = await SeedCardAsync(fixture, clock, api, withoutLimit ? null : CreditLimit);
        switch (condition)
        {
            case "limit-matches":
                for (var row = 0; row < 4; row++)
                    await SetStatementLimitAsync(fixture, ledger.Rows[row], Available(row));
                break;
            case "limit-differs-after-target":
                await ApplyAsync(fixture, ledger, condition);
                break;
            case "limit-differs-on-a-deleted-row":
                var deleted = await CreateTransactionAsync(api, ledger.Account, Rows[1].Date.AddHours(1));
                await SettleAsync(fixture, clock);
                await DeleteAsync(api, $"{TransactionRoute}/{deleted}");
                await SettleAsync(fixture, clock);
                await SetStatementLimitAsync(fixture, deleted, 1m);
                break;
            case "computed-limit-missing":
                await SetStatementLimitAsync(fixture, ledger.Rows[2], Available(2));
                await SetStatementLimitAsync(fixture, ledger.Rows[3], 1m);
                break;
        }

        var version = await VersionAsync(api, ledger.Rows[3]);

        // Act
        var (status, body) = await LockAsync(api, ledger.Account, ledger.Rows[3], version);

        // Assert
        status.Should().Be(HttpStatusCode.OK, body);
        await AssertLockedAsync(fixture, ledger, 4);
        var limits = await fixture.ReadAsync(database => database.Transactions.AsNoTracking()
            .Where(row => row.AccountId == ledger.Account).OrderBy(row => row.TransactionDate)
            .Select(row => row.AvailableLimit).ToListAsync());
        limits.Should().Equal(Enumerable.Range(0, Rows.Length)
            .Select(row => withoutLimit ? (decimal?)null : Available(row)));
    }

    /// <summary>
    ///     (EN) With CreditLimit 50,000,000 and InitialBalance -2,000,000, an expense of 500,000 whose statement limit is
    ///     47,450,000 is refused although the request also sent that number as AvailableLimit; corrected to 47,500,000,
    ///     the card locks.<br />
    ///     (VI) Với CreditLimit 50.000.000 và InitialBalance -2.000.000, khoản chi 500.000 có số ngân hàng báo 47.450.000 bị
    ///     từ chối dù request cũng gửi số đó làm AvailableLimit; sửa thành 47.500.000 thì thẻ khóa được.
    /// </summary>
    [Fact]
    public async Task LockTo_Should_Lock_A_Card_After_The_Sent_Statement_Limit_Is_Corrected()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-card-fixed");
        var card = await CreateLimitAccountAsync(api, "CreditCard", "50000000", "-2000000");
        var form = TransactionForm(card, Rows[0].Date, -500_000m);
        form["AvailableLimit"] = "47450000";
        form["AvailableLimitBank"] = "47450000";
        var (createStatus, created) = await SendAsync(api.PostFormAsync(TransactionRoute, form));
        createStatus.Should().Be(HttpStatusCode.OK, created);
        var id = Json(created).GetProperty("id").GetGuid();
        await SettleAsync(fixture, clock);
        var ledger = new Ledger(card, [id]);

        // Act
        var refused = await LockAsync(api, card, id, await VersionAsync(api, id));

        // Assert
        AssertDatedWithoutAmounts(
            AssertError(refused, HttpStatusCode.Conflict, LimitMismatch, "a different statement limit"), "2026-03-01");
        await AssertLockedAsync(fixture, ledger, 0);

        // Act
        form["Id"] = id.ToString();
        form["AvailableLimitBank"] = "47500000";
        var (updateStatus, updated) = await SendAsync(api.PutFormAsync($"{TransactionRoute}/{id}", form));
        updateStatus.Should().Be(HttpStatusCode.OK, updated);
        await SettleAsync(fixture, clock);
        await LockThroughAsync(api, card, id);

        // Assert
        await AssertLockedAsync(fixture, ledger, 1);
    }

    /// <summary>
    ///     (EN) A bank, wallet, debit card or cash account locks although a row holds an AvailableLimit and a statement
    ///     limit that differ.<br />
    ///     (VI) Tài khoản ngân hàng, ví, thẻ ghi nợ hoặc tiền mặt khóa được dù dòng có AvailableLimit và số ngân hàng báo
    ///     khác nhau.
    /// </summary>
    [Theory]
    [InlineData("Bank")]
    [InlineData("Wallet")]
    [InlineData("DebitCard")]
    [InlineData("Cash")]
    public async Task LockTo_Should_Not_Check_The_Limits_Of_Another_Account_Type(string type)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-card-other");
        var accountId = await CreateLimitAccountAsync(api, type, CreditLimit, "1000000");
        var form = TransactionForm(accountId, Rows[0].Date, -10m);
        form["AvailableLimit"] = "500000";
        form["AvailableLimitBank"] = "400000";
        var (createStatus, created) = await SendAsync(api.PostFormAsync(TransactionRoute, form));
        createStatus.Should().Be(HttpStatusCode.OK, created);
        var id = Json(created).GetProperty("id").GetGuid();
        await SettleAsync(fixture, clock);

        // Act
        await LockThroughAsync(api, accountId, id);

        // Assert
        await AssertLockedAsync(fixture, new Ledger(accountId, [id]), 1);
        (await ScalarAsync(fixture, "SELECT concat(available_limit, ' ', available_limit_bank) FROM transactions"))
            .Should().Be("500000.00 400000.00");
    }

    // ------------------------------------------------------------------ unlock

    /// <summary>
    ///     (EN) Unlock moves the marker back to a locked row and frees the rows after it, a failed recalculation
    ///     notwithstanding; the current marker changes nothing; a row that is not locked is 409
    ///     balance_lock_invalid_target and a malformed id is 400, both without a change.<br />
    ///     (VI) Unlock dời mốc lùi về một dòng đang khóa và mở các dòng sau nó, dù tính lại đang lỗi; đúng mốc hiện tại thì
    ///     không đổi gì; dòng không khóa trả 409 balance_lock_invalid_target và id sai dạng trả 400, cả hai không đổi gì.
    /// </summary>
    [Fact]
    public async Task Unlock_Should_Move_The_Marker_Back_To_A_Locked_Row_Only()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-back");
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[4]);
        await SetMarkAsync(fixture, ledger.Account, BalanceRecalculationStatus.Error, null);

        // Act
        var moved = await UnlockAsync(api, ledger.Account, ledger.Rows[1]);

        // Assert
        moved.Status.Should().Be(HttpStatusCode.OK, moved.Body);
        AssertDetail(moved.Body, ledger, 1);
        await AssertLockedAsync(fixture, ledger, 2);
        var before = await ScalarAsync(fixture, SnapshotSql);

        // Act
        var same = await UnlockAsync(api, ledger.Account, ledger.Rows[1]);
        var unlocked = await UnlockAsync(api, ledger.Account, ledger.Rows[3]);
        var (malformedStatus, malformed) = await SendAsync(api.PostFormAsync(UnlockRoute(ledger.Account),
            new Dictionary<string, string> { ["transactionId"] = "not-an-id" }));

        // Assert
        same.Status.Should().Be(HttpStatusCode.OK, same.Body);
        AssertDetail(same.Body, ledger, 1);
        AssertError(unlocked, HttpStatusCode.Conflict, InvalidTarget, "a row after the marker");
        malformedStatus.Should().Be(HttpStatusCode.BadRequest, malformed);
        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A valid transactionId in the form moves the marker although the request also has another field, a query
    ///     string, or another transactionId on the query string.<br />
    ///     (VI) transactionId hợp lệ trong form dời mốc dù yêu cầu còn có trường khác, query string, hoặc một
    ///     transactionId khác trên query string.
    /// </summary>
    [Fact]
    public async Task Unlock_Should_Move_The_Marker_With_A_Transaction_Next_To_Other_Data()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-extra");
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[4]);
        (string Query, int Marker, bool ExtraField)[] requests =
        [
            ("", 3, true),
            ("?_=1", 2, false),
            ($"?transactionId={ledger.Rows[0]}", 1, false)
        ];

        foreach (var (query, marker, extraField) in requests)
        {
            var form = Field("transactionId", ledger.Rows[marker].ToString());
            if (extraField) form["note"] = "unlock";

            // Act
            var reply = await SendAsync(api.PostFormAsync(UnlockRoute(ledger.Account) + query, form));

            // Assert
            reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
            AssertDetail(reply.Body, ledger, marker);
            await AssertLockedAsync(fixture, ledger, marker + 1);
        }
    }

    /// <summary>
    ///     (EN) Unlock of everything takes a request without a query string that has no body, an empty body named as JSON,
    ///     or a URL encoded or multipart form without fields and files. It frees every row and clears the marker whatever
    ///     the state of the recalculation; on an account with nothing locked it succeeds and writes nothing.<br />
    ///     (VI) Mở toàn bộ nhận yêu cầu không có query string và không có body, body rỗng khai là JSON, hoặc form URL
    ///     encoded hay multipart không có trường và file nào. Mọi dòng được mở và mốc bị xóa dù việc tính lại ở trạng thái
    ///     nào; với account chưa khóa gì thì thành công và không ghi gì.
    /// </summary>
    /// <param name="body">(EN) What is sent.<br />(VI) Nội dung gửi lên.</param>
    /// <param name="mark">(EN) The state of the recalculation.<br />(VI) Trạng thái tính lại.</param>
    [Theory]
    [InlineData("none", BalanceRecalculationStatus.Pending)]
    [InlineData("empty-form", BalanceRecalculationStatus.Error)]
    [InlineData("empty-multipart", BalanceRecalculationStatus.Error)]
    [InlineData("empty-json", BalanceRecalculationStatus.Pending)]
    public async Task Unlock_Should_Free_Every_Row_Without_A_Transaction(string body,
        BalanceRecalculationStatus mark)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        var http = NewClient(fixture);
        using var api = BackendFinanceClient.Authenticate(http, await fixture.LoginTokenAsync("lock-api-all"));
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[4]);
        await SetMarkAsync(fixture, ledger.Account, mark, null);

        Task<(HttpStatusCode Status, string Body)> UnlockEverythingAsync() =>
            SendAsync(http.PostAsync(UnlockRoute(ledger.Account), body switch
            {
                "none" => null,
                "empty-form" => new FormUrlEncodedContent(new Dictionary<string, string>()),
                // What a browser sends for an empty FormData: only the closing boundary.
                "empty-multipart" => Typed("--empty--\r\n", "multipart/form-data; boundary=empty"),
                "empty-json" => new StringContent("", Encoding.UTF8, "application/json"),
                _ => throw new ArgumentOutOfRangeException(nameof(body), body, null)
            }));

        // Act
        var reply = await UnlockEverythingAsync();

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        AssertNoLockFields(reply.Body);
        await AssertLockedAsync(fixture, ledger, 0);
        var before = await ScalarAsync(fixture, SnapshotSql);

        // Act
        var again = await UnlockEverythingAsync();
        var toRow = await UnlockAsync(api, ledger.Account, ledger.Rows[1]);

        // Assert
        again.Status.Should().Be(HttpStatusCode.OK, again.Body);
        AssertNoLockFields(again.Body);
        AssertError(toRow, HttpStatusCode.Conflict, InvalidTarget, "nothing is locked");
        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A request that sends data but no valid transactionId in a form is 400 with a validation problem on
    ///     transactionId only and unlocks nothing; a missing account gets the same answer. Covered: a blank value, a
    ///     misspelled or unrelated field, a file alone, JSON sent with the form content type, a query string with or
    ///     without an empty form, and a body that is not a form.<br />
    ///     (VI) Yêu cầu có gửi dữ liệu nhưng không có transactionId hợp lệ trong form trả 400 với validation problem chỉ
    ///     trên transactionId và không mở gì; account không tồn tại cũng trả như vậy. Gồm: giá trị trống, trường sai tên
    ///     hoặc không liên quan, chỉ có file, JSON gửi kèm content type của form, query string có hoặc không kèm form rỗng,
    ///     và body không phải form.
    /// </summary>
    /// <param name="sent">(EN) What is sent.<br />(VI) Nội dung gửi lên.</param>
    [Theory]
    [InlineData("blank")]
    [InlineData("blank-spaces")]
    [InlineData("blank-control-characters")]
    [InlineData("blank-other-casing")]
    [InlineData("blank-multipart")]
    [InlineData("blank-spaces-multipart")]
    [InlineData("misspelled-field")]
    [InlineData("misspelled-field-multipart")]
    [InlineData("unrelated-field")]
    [InlineData("file-only")]
    [InlineData("json-as-form")]
    [InlineData("query-transaction")]
    [InlineData("query-transaction-empty-form")]
    [InlineData("query-other")]
    [InlineData("json")]
    [InlineData("json-empty-object")]
    [InlineData("json-without-length")]
    [InlineData("text")]
    [InlineData("no-content-type")]
    public async Task Unlock_Should_Answer_400_And_Free_Nothing_For_Data_Without_A_Transaction(string sent)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        var http = NewClient(fixture);
        using var api = BackendFinanceClient.Authenticate(http, await fixture.LoginTokenAsync("lock-api-refused"));
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[4]);
        var before = await ScalarAsync(fixture, SnapshotSql);
        // A client that sends this wants the marker back on row 1, not everything unlocked.
        var id = ledger.Rows[1].ToString();
        var json = JsonSerializer.Serialize(new { transactionId = id });
        var query = sent switch
        {
            "query-transaction" or "query-transaction-empty-form" => $"?transactionId={id}",
            "query-other" => "?_=1",
            _ => ""
        };

        HttpContent? Content() => sent switch
        {
            "blank" => new FormUrlEncodedContent(Field("transactionId", "")),
            "blank-spaces" => new FormUrlEncodedContent(Field("transactionId", "   ")),
            "blank-control-characters" => new FormUrlEncodedContent(Field("transactionId", "\t\r\n")),
            "blank-other-casing" => new FormUrlEncodedContent(Field("TransactionId", "")),
            "blank-multipart" => new MultipartFormDataContent { { new StringContent(""), "transactionId" } },
            "blank-spaces-multipart" => new MultipartFormDataContent { { new StringContent("   "), "transactionId" } },
            "misspelled-field" => new FormUrlEncodedContent(Field("transaction_id", id)),
            "misspelled-field-multipart" => new MultipartFormDataContent { { new StringContent(id), "transactionIds" } },
            "unrelated-field" => new FormUrlEncodedContent(Field("note", "unlock all")),
            "file-only" => new MultipartFormDataContent { { new StringContent(id), "file", "unlock.txt" } },
            "json-as-form" => Typed(json, "application/x-www-form-urlencoded"),
            "query-transaction" or "query-other" => null,
            "query-transaction-empty-form" => new FormUrlEncodedContent(new Dictionary<string, string>()),
            "json" => Typed(json, "application/json"),
            "json-empty-object" => Typed("{}", "application/json"),
            // JsonContent does not announce its length, like PostAsJsonAsync.
            "json-without-length" => JsonContent.Create(new { transactionId = id }),
            "text" => Typed($"transactionId={id}", "text/plain"),
            "no-content-type" => new ByteArrayContent(Encoding.UTF8.GetBytes(json)),
            _ => throw new ArgumentOutOfRangeException(nameof(sent), sent, null)
        };

        // Act
        var reply = await SendAsync(http.PostAsync(UnlockRoute(ledger.Account) + query, Content()));
        var missing = await SendAsync(http.PostAsync(UnlockRoute(Guid.NewGuid()) + query, Content()));

        // Assert
        foreach (var refused in new[] { reply, missing })
            AssertValidationProblem(refused).Should().ContainSingle()
                .Which.Should().BeEquivalentTo("transactionId");
        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
        await AssertLockedAsync(fixture, ledger, 5);
    }

    // ------------------------------------------------------------------ owner and sign-in

    /// <summary>
    ///     (EN) Lock to and unlock of a missing, foreign or deleted account, or of a transaction that is missing, deleted,
    ///     foreign or of another account, answer one and the same 404 body, also without a version, and change
    ///     nothing.<br />
    ///     (VI) Lock to và unlock với account không tồn tại, của người khác hoặc đã xóa, hay giao dịch không tồn tại, đã
    ///     xóa, của người khác hoặc thuộc account khác, trả cùng một nội dung 404, kể cả khi thiếu version, và không đổi
    ///     gì.
    /// </summary>
    [Fact]
    public async Task Lock_Operations_Should_Answer_The_Same_404_For_Everything_Unreachable()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-owner");
        using var other = await fixture.LoginAsync("lock-api-other");
        var own = await SeedAsync(fixture, clock, api);
        var foreign = await SeedAsync(fixture, clock, other);
        var secondId = await api.CreateAccountAsync("Second own account");
        var second = await CreateTransactionAsync(api, secondId, Rows[0].Date);
        var deletedAccountId = await api.CreateAccountAsync("Deleted own account");
        var inDeletedAccount = await CreateTransactionAsync(api, deletedAccountId, Rows[0].Date);
        var deleted = await CreateTransactionAsync(api, own.Account, Rows[4].Date.AddDays(1));
        await SettleAsync(fixture, clock);
        await LockThroughAsync(api, own.Account, own.Rows[2]);
        await LockThroughAsync(other, foreign.Account, foreign.Rows[1]);
        // Real versions: knowing one must not help.
        var versions = new Dictionary<Guid, string>
        {
            [own.Rows[3]] = await VersionAsync(api, own.Rows[3]),
            [second] = await VersionAsync(api, second),
            [deleted] = await VersionAsync(api, deleted),
            [inDeletedAccount] = await VersionAsync(api, inDeletedAccount),
            [foreign.Rows[1]] = await VersionAsync(other, foreign.Rows[1]),
            [foreign.Rows[3]] = await VersionAsync(other, foreign.Rows[3])
        };
        await DeleteAsync(api, $"{TransactionRoute}/{deleted}");
        await DeleteAsync(api, $"{AccountRoute}/{deletedAccountId}");
        var before = await ScalarAsync(fixture, SnapshotSql);
        List<string> bodies = [];

        foreach (var (name, account, transaction, unreachableAccount) in new[]
                 {
                     ("missing account", Guid.NewGuid(), own.Rows[3], true),
                     ("foreign account, row to lock", foreign.Account, foreign.Rows[3], true),
                     ("foreign account, its marker", foreign.Account, foreign.Rows[1], true),
                     ("deleted account", deletedAccountId, inDeletedAccount, true),
                     ("missing transaction", own.Account, Guid.NewGuid(), false),
                     ("deleted transaction", own.Account, deleted, false),
                     ("transaction of another account", own.Account, second, false),
                     ("foreign transaction", own.Account, foreign.Rows[3], false)
                 })
        {
            // Act
            List<(HttpStatusCode Status, string Body)> replies =
            [
                await LockAsync(api, account, transaction, versions.GetValueOrDefault(transaction, "1")),
                await LockAsync(api, account, transaction, null),
                await UnlockAsync(api, account, transaction)
            ];
            if (unreachableAccount) replies.Add(await UnlockAsync(api, account, null));

            // Assert
            foreach (var reply in replies)
            {
                AssertError(reply, HttpStatusCode.NotFound, "resource_not_found", name);
                bodies.Add(reply.Body);
            }
        }

        bodies.Distinct().Should().ContainSingle("the answer must not tell why the target cannot be reached");
        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) Without a token both operations answer 401 and change nothing; a token with the claims an exchanged API key
    ///     gets locks and unlocks the account of its user.<br />
    ///     (VI) Không có token thì cả hai thao tác trả 401 và không đổi gì; token mang claim như token đổi từ API key khóa
    ///     và mở được account của user đó.
    /// </summary>
    [Fact]
    public async Task Lock_Operations_Should_Require_Sign_In_And_Accept_An_Api_Key_Token()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-sign-in");
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[1]);
        var version = await VersionAsync(api, ledger.Rows[3]);
        var before = await ScalarAsync(fixture, SnapshotSql);
        using var anonymous = NewClient(fixture);

        // Act
        var locking = await SendAsync(anonymous.PostAsync(LockRoute(ledger.Account, ledger.Rows[3]),
            new FormUrlEncodedContent(new Dictionary<string, string> { ["version"] = version })));
        var unlocking = await SendAsync(anonymous.PostAsync(UnlockRoute(ledger.Account), null));

        // Assert
        AssertError(locking, HttpStatusCode.Unauthorized, "unauthorized", "lock");
        AssertError(unlocking, HttpStatusCode.Unauthorized, "unauthorized", "unlock");
        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);

        // Act
        using var withKey = BackendFinanceClient.Authenticate(NewClient(fixture), ApiKeyExchangeToken(api.UserId));
        var locked = await LockAsync(withKey, ledger.Account, ledger.Rows[3], version);

        // Assert
        locked.Status.Should().Be(HttpStatusCode.OK, locked.Body);
        await AssertLockedAsync(fixture, ledger, 4);

        // Act
        var unlocked = await UnlockAsync(withKey, ledger.Account, null);

        // Assert
        unlocked.Status.Should().Be(HttpStatusCode.OK, unlocked.Body);
        await AssertLockedAsync(fixture, ledger, 0);
    }

    // ------------------------------------------------------------------ account views

    /// <summary>
    ///     (EN) The three lock fields are on the account read by id, only while something is locked; create, update, list,
    ///     selections and read by code never carry them.<br />
    ///     (VI) Ba field khóa nằm ở account đọc theo id, chỉ khi đang khóa; tạo, sửa, danh sách, selections và đọc theo code
    ///     không bao giờ có.
    /// </summary>
    [Fact]
    public async Task Lock_Fields_Should_Appear_Only_On_The_Account_Detail()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-detail");
        var account = new Dictionary<string, string>
        {
            ["Name"] = "Detailed account", ["Type"] = "Bank", ["Currency"] = "VND", ["InitialBalance"] = "1000000",
            ["InitDate"] = BackendFinanceClient.PastInitDate, ["Code"] = "lock_detail"
        };
        var (createStatus, created) = await SendAsync(api.PostFormAsync(AccountRoute, account));
        createStatus.Should().Be(HttpStatusCode.OK, created);
        var accountId = Json(created).GetProperty("id").GetGuid();
        // Read by code returns active accounts only, and no account request can set the flag.
        await fixture.ExecuteSqlAsync("UPDATE accounts SET is_active = true WHERE id = @id", IdParameter(accountId));
        var transactionId = await CreateTransactionAsync(api, accountId, Rows[0].Date);
        await SettleAsync(fixture, clock);

        // Act
        var (openStatus, open) = await SendAsync(api.GetAsync($"{AccountRoute}/{accountId}"));
        await LockThroughAsync(api, accountId, transactionId);
        var (detailStatus, detail) = await SendAsync(api.GetAsync($"{AccountRoute}/{accountId}"));
        account["Id"] = accountId.ToString();
        account["Name"] = "Renamed account";
        List<(HttpStatusCode Status, string Body)> others =
        [
            await SendAsync(api.PutFormAsync($"{AccountRoute}/{accountId}", account)),
            await SendAsync(api.PostJsonAsync($"{AccountRoute}/filter", new { })),
            await SendAsync(api.GetAsync($"{AccountRoute}/selections")),
            await SendAsync(api.GetAsync($"{AccountRoute}/code/lock_detail"))
        ];

        // Assert
        openStatus.Should().Be(HttpStatusCode.OK, open);
        detailStatus.Should().Be(HttpStatusCode.OK, detail);
        AssertNoLockFields(created);
        AssertNoLockFields(open);
        Json(detail).GetProperty("name").GetString().Should().Be("Detailed account");
        Json(detail).GetProperty("lastLockedTransactionId").GetGuid().Should().Be(transactionId);
        Json(detail).GetProperty("lastLockedDate").GetString().Should().StartWith("2026-03-01");
        Json(detail).GetProperty("lastLockedBalance").GetDecimal().Should().Be(999_990m);
        foreach (var (status, body) in others)
        {
            status.Should().Be(HttpStatusCode.OK, body);
            body.Should().Contain(accountId.ToString()).And.NotContainEquivalentOf("lastLocked");
        }
    }

    // ------------------------------------------------------------------ concurrency and atomicity

    /// <summary>
    ///     (EN) A write that changes the target after the client read it, committed while the lock waits for it, gives 409
    ///     balance_lock_target_changed and locks nothing.<br />
    ///     (VI) Lần ghi đổi dòng đích sau khi client đọc, commit trong lúc thao tác khóa đang chờ, cho 409
    ///     balance_lock_target_changed và không khóa gì.
    /// </summary>
    [Fact]
    public async Task LockTo_Should_Be_Refused_When_The_Target_Changes_While_It_Waits()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-race");
        var ledger = await SeedAsync(fixture, clock, api);
        var version = await VersionAsync(api, ledger.Rows[2]);
        await using var connection = await fixture.OpenConnectionAsync();
        await using var writer = await connection.BeginTransactionAsync();
        await using (var write = new NpgsqlCommand(
                         "UPDATE transactions SET description = 'Changed while locking' WHERE id = @id",
                         connection, writer))
        {
            write.Parameters.Add(IdParameter(ledger.Rows[2]));
            await write.ExecuteNonQueryAsync();
        }

        // Act
        var locking = LockAsync(api, ledger.Account, ledger.Rows[2], version);
        await BalanceLockWritePathPostgresTests.WaitForLockWaitersAsync(fixture, 1, locking);
        await writer.CommitAsync();
        var reply = await locking;

        // Assert
        AssertError(reply, HttpStatusCode.Conflict, TargetChanged, "a concurrent write");
        await AssertLockedAsync(fixture, ledger, 0);
    }

    /// <summary>
    ///     (EN) Two lock to calls released at the same moment run one after the other: the farther target wins, the nearer
    ///     one either ran first or is refused as before the marker, and flags and marker agree. With one target both
    ///     succeed.<br />
    ///     (VI) Hai lệnh lock to được thả cùng lúc chạy lần lượt: đích xa hơn thắng, đích gần hơn hoặc chạy trước hoặc bị
    ///     từ chối vì đứng trước mốc, và cờ khớp mốc. Cùng một đích thì cả hai thành công.
    /// </summary>
    [Theory]
    [InlineData(3, 3)]
    [InlineData(1, 3)]
    public async Task Parallel_LockTo_Calls_Should_Run_One_After_The_Other(int near, int far)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-parallel");
        var ledger = await SeedAsync(fixture, clock, api);
        var nearVersion = await VersionAsync(api, ledger.Rows[near]);
        var farVersion = await VersionAsync(api, ledger.Rows[far]);
        Task<(HttpStatusCode Status, string Body)> first;
        Task<(HttpStatusCode Status, string Body)> second;

        // Act
        await using (var connection = await fixture.OpenConnectionAsync())
        await using (var holder = await connection.BeginTransactionAsync())
        {
            await HoldAccountLockAsync(connection, holder, api.UserId, ledger.Account);
            first = LockAsync(api, ledger.Account, ledger.Rows[near], nearVersion);
            second = LockAsync(api, ledger.Account, ledger.Rows[far], farVersion);
            await BalanceLockWritePathPostgresTests.WaitForLockWaitersAsync(fixture, 2, first, second);
        }

        var nearReply = await first;
        var farReply = await second;

        // Assert
        farReply.Status.Should().Be(HttpStatusCode.OK, farReply.Body);
        if (near == far || nearReply.Status == HttpStatusCode.OK)
            nearReply.Status.Should().Be(HttpStatusCode.OK, nearReply.Body);
        else
            AssertError(nearReply, HttpStatusCode.Conflict, InvalidTarget, "the farther lock ran first");
        await AssertLockedAsync(fixture, ledger, far + 1);
    }

    /// <summary>
    ///     (EN) While another writer holds the account lock, lock to and unlock answer 409 account_busy and change
    ///     nothing.<br />
    ///     (VI) Khi bên ghi khác đang giữ khóa account, lock to và unlock trả 409 account_busy và không đổi gì.
    /// </summary>
    [Fact]
    public async Task Lock_Operations_Should_Answer_409_When_The_Account_Lock_Is_Held()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-busy");
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[1]);
        var version = await VersionAsync(api, ledger.Rows[3]);
        var before = await ScalarAsync(fixture, SnapshotSql);
        await using var connection = await fixture.OpenConnectionAsync();
        await using var holder = await connection.BeginTransactionAsync();
        await HoldAccountLockAsync(connection, holder, api.UserId, ledger.Account);

        // Act
        var replies = await Task.WhenAll(LockAsync(api, ledger.Account, ledger.Rows[3], version),
            UnlockAsync(api, ledger.Account, null));

        // Assert
        foreach (var reply in replies)
            AssertError(reply, HttpStatusCode.Conflict, "account_busy", "held lock");
        (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) When writing the marker or a flag fails in the database, lock to and unlock leave flags and marker as they
    ///     were: both change in one transaction.<br />
    ///     (VI) Khi ghi mốc hoặc cờ lỗi ở cơ sở dữ liệu, lock to và unlock giữ nguyên cờ và mốc: cả hai đổi trong một
    ///     transaction.
    /// </summary>
    [Theory]
    [InlineData("accounts", "last_locked_transaction_id")]
    [InlineData("transactions", "is_balance_locked")]
    public async Task Lock_Operations_Should_Change_Flags_And_Marker_Together_Or_Not_At_All(string table,
        string column)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-api-atomic");
        var ledger = await SeedAsync(fixture, clock, api);
        await LockThroughAsync(api, ledger.Account, ledger.Rows[1]);
        var version = await VersionAsync(api, ledger.Rows[3]);
        await fixture.ExecuteSqlAsync(
            "CREATE FUNCTION fail_lock_write() RETURNS trigger LANGUAGE plpgsql AS " +
            "$$ BEGIN RAISE EXCEPTION 'injected lock failure'; END $$; " +
            // After the guard of the lock, which runs BEFORE the row is written.
            $"CREATE TRIGGER fail_lock_write AFTER UPDATE ON {table} FOR EACH ROW " +
            $"WHEN (OLD.{column} IS DISTINCT FROM NEW.{column}) EXECUTE FUNCTION fail_lock_write()");
        var before = await ScalarAsync(fixture, SnapshotSql);

        foreach (var operation in new Func<Task<(HttpStatusCode Status, string Body)>>[]
                 {
                     () => LockAsync(api, ledger.Account, ledger.Rows[3], version),
                     () => UnlockAsync(api, ledger.Account, ledger.Rows[0]),
                     () => UnlockAsync(api, ledger.Account, null)
                 })
        {
            // Act
            (HttpStatusCode Status, string Body) reply = default;
            var failure = await Record.ExceptionAsync(async () => reply = await operation());

            // Assert
            if (failure == null) reply.Status.Should().Be(HttpStatusCode.InternalServerError, reply.Body);
            else failure.ToString().Should().Contain("injected lock failure");
            (await ScalarAsync(fixture, SnapshotSql)).Should().Be(before);
        }
    }

    // ------------------------------------------------------------------ requests and replies

    private static string LockRoute(Guid accountId, Guid transactionId) =>
        $"{AccountRoute}/{accountId}/lock-balance/{transactionId}";

    private static string UnlockRoute(Guid accountId) => $"{AccountRoute}/{accountId}/unlock-balance";

    // A null version or transaction leaves the field out of the form.
    private static Task<(HttpStatusCode Status, string Body)> LockAsync(BackendFinanceClient api, Guid accountId,
        Guid transactionId, string? version) =>
        SendAsync(api.PostFormAsync(LockRoute(accountId, transactionId), Field("version", version)));

    private static Task<(HttpStatusCode Status, string Body)> UnlockAsync(BackendFinanceClient api, Guid accountId,
        Guid? transactionId) =>
        SendAsync(UnlockRequestAsync(api, accountId, transactionId));

    private static Task<HttpResponseMessage> UnlockRequestAsync(BackendFinanceClient api, Guid accountId,
        Guid? transactionId) =>
        api.PostFormAsync(UnlockRoute(accountId), Field("transactionId", transactionId?.ToString()));

    private static Dictionary<string, string> Field(string name, string? value) =>
        value == null ? new Dictionary<string, string>() : new Dictionary<string, string> { [name] = value };

    // A body with exactly this content type, without the charset that StringContent adds.
    private static ByteArrayContent Typed(string body, string contentType)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.TryAddWithoutValidation("Content-Type", contentType).Should().BeTrue();
        return content;
    }

    // Locks to the row with the version a client reads just before, and requires success.
    private static async Task<string> LockThroughAsync(BackendFinanceClient api, Guid accountId, Guid transactionId)
    {
        var (status, body) = await LockAsync(api, accountId, transactionId, await VersionAsync(api, transactionId));
        status.Should().Be(HttpStatusCode.OK, body);
        return body;
    }

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static JsonElement Json(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static string AssertError((HttpStatusCode Status, string Body) reply, HttpStatusCode code, string errorCode,
        string because)
    {
        reply.Status.Should().Be(code, $"{because}: {reply.Body}");
        reply.Body.Should().NotBeEmpty($"{because}: an answer of routing has no body");
        var root = Json(reply.Body);
        root.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(["code", "message"], because);
        root.GetProperty("code").GetString().Should().Be(errorCode, because);
        var message = root.GetProperty("message").GetString();
        message.Should().NotBeNullOrWhiteSpace(because);
        return message!;
    }

    // A 400 ValidationProblemDetails; returns the names of its fields.
    private static List<string> AssertValidationProblem((HttpStatusCode Status, string Body) reply)
    {
        reply.Status.Should().Be(HttpStatusCode.BadRequest, reply.Body);
        var root = Json(reply.Body);
        root.GetProperty("status").GetInt32().Should().Be(400);
        return root.GetProperty("errors").EnumerateObject().Select(error => error.Name).ToList();
    }

    // The account detail with the marker on the given row of the ledger, whose stored date is its business date.
    private static void AssertDetail(string body, Ledger ledger, int marker)
    {
        var root = Json(body);
        root.GetProperty("id").GetGuid().Should().Be(ledger.Account);
        root.GetProperty("lastLockedTransactionId").GetGuid().Should().Be(ledger.Rows[marker]);
        root.GetProperty("lastLockedDate").GetString().Should()
            .StartWith(Rows[marker].Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        root.GetProperty("lastLockedBalance").GetDecimal().Should().Be(Balances[marker]);
    }

    private static void AssertNoLockFields(string body) =>
        Json(body).EnumerateObject().Select(property => property.Name).Should()
            .Contain("currentBalance").And.NotContain(name => name.StartsWith("lastLocked", StringComparison.Ordinal));

    private static async Task<JsonElement> GetTransactionAsync(BackendFinanceClient api, Guid id)
    {
        var (status, body) = await SendAsync(api.GetAsync($"{TransactionRoute}/{id}"));
        status.Should().Be(HttpStatusCode.OK, body);
        return Json(body);
    }

    private static async Task<List<JsonElement>> ListAsync(BackendFinanceClient api, object? request = null)
    {
        var (status, body) = await SendAsync(api.PostJsonAsync($"{TransactionRoute}/filter", request ?? new { }));
        status.Should().Be(HttpStatusCode.OK, body);
        return Json(body).GetProperty("data").EnumerateArray().ToList();
    }

    // The version is a string that the client sends back as it is.
    private static (bool Locked, string Version) StateOf(JsonElement transaction)
    {
        var version = transaction.GetProperty("version");
        version.ValueKind.Should().Be(JsonValueKind.String);
        uint.TryParse(version.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out _)
            .Should().BeTrue("the version is the row version");
        return (transaction.GetProperty("isBalanceLocked").GetBoolean(), version.GetString()!);
    }

    private static async Task<string> VersionAsync(BackendFinanceClient api, Guid transactionId) =>
        StateOf(await GetTransactionAsync(api, transactionId)).Version;

    // As in the other balance tests, a positive amount is revenue and a negative one is spent.
    private static Dictionary<string, string> TransactionForm(Guid accountId, DateTime date, decimal amount) => new()
    {
        ["AccountId"] = accountId.ToString(),
        ["TransactionDate"] = date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        ["SpentAmount"] = Math.Max(-amount, 0m).ToString(CultureInfo.InvariantCulture),
        ["RevenueAmount"] = Math.Max(amount, 0m).ToString(CultureInfo.InvariantCulture),
        ["CategoryType"] = amount < 0m ? "Expense" : "Income",
        ["Description"] = "Reconciled transaction"
    };

    private static async Task<Guid> CreateTransactionAsync(BackendFinanceClient api, Guid accountId, DateTime date,
        decimal amount = -10m)
    {
        using var response = await api.PostFormAsync(TransactionRoute, TransactionForm(accountId, date, amount));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await BackendFinanceClient.IdOf(response);
    }

    private static async Task DeleteAsync(BackendFinanceClient api, string route)
    {
        using var response = await api.DeleteAsync(route);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ------------------------------------------------------------------ hosts and tokens

    private static HttpClient NewClient(Thm3PostgresFixture fixture) =>
        fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    // The claims of Identity's access token, which the exchange of an API key returns.
    private static string ApiKeyExchangeToken(Guid userId)
    {
        var handler = new JwtSecurityTokenHandler();
        return handler.WriteToken(handler.CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Email, "lock-api-key@characterization.test"),
                new Claim(ClaimTypes.Name, "API key user"),
                new Claim("username", "lock-api-key")
            ]),
            Expires = DateTime.UtcNow.AddMinutes(30),
            Issuer = ExternalBackend.Require("TIHOMO_TEST_JWT_ISSUER"),
            Audience = ExternalBackend.Require("TIHOMO_TEST_JWT_AUDIENCE"),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ExternalBackend.Require("TIHOMO_TEST_JWT_SECRET"))),
                SecurityAlgorithms.HmacSha256Signature)
        }));
    }

    // ------------------------------------------------------------------ data

    // One account with the five rows, their balances calculated and nothing locked.
    private static async Task<Ledger> SeedAsync(Thm3PostgresFixture fixture, TestClock clock, BackendFinanceClient api)
    {
        var accountId = await api.CreateAccountAsync("Reconciled account");
        var ids = new List<Guid>();
        foreach (var (date, amount) in Rows)
            ids.Add(await CreateTransactionAsync(api, accountId, date, amount));
        await SettleAsync(fixture, clock);
        return new Ledger(accountId, [..ids]);
    }

    // One pass of the worker after the quiet time of the writes, without its polling loop.
    private static Task SettleAsync(Thm3PostgresFixture fixture, TestClock clock)
    {
        clock.Advance(PastQuietTime);
        return ActivatorUtilities.CreateInstance<BalanceRecalculationWorker>(fixture.Factory.Services)
            .RunOnceAsync(CancellationToken.None);
    }

    private static async Task<Guid> CreateLimitAccountAsync(BackendFinanceClient api, string type, string? creditLimit,
        string initialBalance)
    {
        var form = new Dictionary<string, string>
        {
            ["Name"] = "Limit account", ["Type"] = type, ["Currency"] = "VND", ["InitialBalance"] = initialBalance,
            ["InitDate"] = BackendFinanceClient.PastInitDate
        };
        if (creditLimit != null) form["CreditLimit"] = creditLimit;
        using var response = await api.PostFormAsync(AccountRoute, form);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BackendFinanceClient.IdOf(response);
    }

    // The ledger of SeedAsync on a credit card, so its balances are the same.
    private static async Task<Ledger> SeedCardAsync(Thm3PostgresFixture fixture, TestClock clock,
        BackendFinanceClient api, string? creditLimit = CreditLimit)
    {
        var accountId = await CreateLimitAccountAsync(api, "CreditCard", creditLimit, "1000000");
        var ids = new List<Guid>();
        foreach (var (date, amount) in Rows)
            ids.Add(await CreateTransactionAsync(api, accountId, date, amount));
        await SettleAsync(fixture, clock);
        return new Ledger(accountId, [..ids]);
    }

    // The available limit of a row of the card: CreditLimit plus its balance, as no row raises the limit.
    private static decimal Available(int row) =>
        decimal.Parse(CreditLimit, CultureInfo.InvariantCulture) + Balances[row];

    private static async Task SetStatementLimitAsync(Thm3PostgresFixture fixture, Guid id, decimal amount) =>
        (await fixture.ExecuteSqlAsync("UPDATE transactions SET available_limit_bank = @amount WHERE id = @id",
            new NpgsqlParameter("amount", amount), IdParameter(id))).Should().Be(1);

    // The message of a refusal in English and Vietnamese: the date is its only number.
    private static void AssertDatedWithoutAmounts(string message, string date)
    {
        var languages = message.Split(" / ");
        languages.Should().HaveCount(2);
        languages.Should().OnlyContain(language => language.Contains(date));
        message.Replace(date, string.Empty).Should().NotMatchRegex("[0-9]");
        message.Should().NotBe(string.Format(CultureInfo.InvariantCulture,
            CoreFinanceMessages.BalanceLockMismatchFormat, date));
    }

    // Puts one condition on the ledger behind the back of the API; row 3 is the target of the lock.
    private static Task ApplyAsync(Thm3PostgresFixture fixture, Ledger ledger, string condition)
    {
        const string differs = "balance_bank = 555555.55";
        const string missing = "balance = NULL";
        return condition switch
        {
            "mark-on-target" => MarkAsync(BalanceRecalculationStatus.Pending, Rows[3].Date),
            "mark-before-target" => MarkAsync(BalanceRecalculationStatus.Pending, Rows[2].Date),
            "mark-before-marker" => MarkAsync(BalanceRecalculationStatus.Pending, Rows[0].Date),
            "mark-without-date" => MarkAsync(BalanceRecalculationStatus.Pending, null),
            "failed-mark" => MarkAsync(BalanceRecalculationStatus.Error, Rows[2].Date),
            "failed-mark-on-target" => MarkAsync(BalanceRecalculationStatus.Error, Rows[3].Date),
            "failed-mark-before-marker" => MarkAsync(BalanceRecalculationStatus.Error, Rows[0].Date),
            "failed-mark-without-date" => MarkAsync(BalanceRecalculationStatus.Error, null),
            "failed-mark-after-target" => MarkAsync(BalanceRecalculationStatus.Error, Rows[3].Date.AddSeconds(1)),
            "mark-after-target" => MarkAsync(BalanceRecalculationStatus.Pending, Rows[3].Date.AddSeconds(1)),
            "up-to-date-mark" => MarkAsync(BalanceRecalculationStatus.UpToDate, Rows[0].Date),
            "null-balance-middle" => SetRowAsync(fixture, ledger.Rows[2], missing),
            "null-balance-target" => SetRowAsync(fixture, ledger.Rows[3], missing),
            "null-balance-after-target" => SetRowAsync(fixture, ledger.Rows[4], missing),
            "statement-differs-middle" => SetRowAsync(fixture, ledger.Rows[2], differs),
            "statement-differs-target" => SetRowAsync(fixture, ledger.Rows[3], differs),
            "statement-differs-after-target" => SetRowAsync(fixture, ledger.Rows[4], differs),
            "limit-differs-middle" => SetStatementLimitAsync(fixture, ledger.Rows[2], Available(2) - 50_000m),
            "limit-differs-target" => SetStatementLimitAsync(fixture, ledger.Rows[3], Available(3) - 0.01m),
            "limit-differs-after-target" => SetStatementLimitAsync(fixture, ledger.Rows[4], Available(4) - 50_000m),
            "statement-matches" => fixture.ExecuteSqlAsync(
                "UPDATE transactions SET balance_bank = balance WHERE account_id = @id", IdParameter(ledger.Account)),
            _ => throw new ArgumentOutOfRangeException(nameof(condition), condition, null)
        };

        Task MarkAsync(BalanceRecalculationStatus status, DateTime? from) =>
            SetMarkAsync(fixture, ledger.Account, status, from);
    }

    private static async Task SetRowAsync(Thm3PostgresFixture fixture, Guid id, string set) =>
        (await fixture.ExecuteSqlAsync($"UPDATE transactions SET {set} WHERE id = @id", IdParameter(id)))
        .Should().Be(1);

    // Replaces the mark the writes left on the account.
    private static async Task SetMarkAsync(Thm3PostgresFixture fixture, Guid accountId,
        BalanceRecalculationStatus status, DateTime? from) =>
        (await fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters()
            .Where(mark => mark.AccountId == accountId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(mark => mark.Status, status)
                .SetProperty(mark => mark.RecalculateFrom, from))))
        .Should().Be(1);

    private static NpgsqlParameter IdParameter(Guid id) => new("id", NpgsqlDbType.Uuid) { Value = id };

    private static async Task<string> ScalarAsync(Thm3PostgresFixture fixture, string sql,
        params NpgsqlParameter[] parameters)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    // Flags and marker together: the first rows of the ledger are locked, its others are not.
    private static async Task AssertLockedAsync(Thm3PostgresFixture fixture, Ledger ledger, int count)
    {
        var locked = await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters()
            .Where(row => row.AccountId == ledger.Account && row.IsBalanceLocked)
            .Select(row => row.Id).ToListAsync());
        var marker = await fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters()
            .Where(account => account.Id == ledger.Account)
            .Select(account => account.LastLockedTransactionId).SingleAsync());
        locked.Should().BeEquivalentTo(ledger.Rows.Take(count));
        marker.Should().Be(count == 0 ? null : ledger.Rows[count - 1]);
    }

    private static async Task HoldAccountLockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid owner, Guid accountId)
    {
        // The lock every write of the account takes; it is released when this transaction ends.
        await using var hold = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))",
            connection, transaction);
        hold.Parameters.AddWithValue("key", $"account:{owner:N}:{accountId:N}");
        await hold.ExecuteNonQueryAsync();
    }

    private sealed record Ledger(Guid Account, Guid[] Rows);
}
