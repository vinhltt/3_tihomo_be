using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using CoreFinance.Api.BackgroundServices;
using CoreFinance.Application.Interfaces;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.UnitOfWorks;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof that the write paths of transactions, expected transactions and accounts refuse
///     the locked region with 409 and change nothing, that they still do so when the balance lock triggers are switched off
///     (the check of the services), that the permitted writes succeed, and that writes racing with lock to leave no
///     unlocked row inside the region. The debt paths are in <see cref="BalanceLockDebtPostgresTests" />.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật rằng các đường ghi giao dịch, kỳ dự kiến và account từ chối đoạn khóa bằng
///     409 và không đổi gì, vẫn từ chối khi tắt trigger khóa số dư (kiểm của service), các thao tác được phép vẫn chạy, và
///     ghi đồng thời với lock to không để dòng chưa khóa nào lọt vào đoạn khóa. Đường nợ nằm ở
///     <see cref="BalanceLockDebtPostgresTests" />.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceLockWritePathPostgresTests
{
    private const string TransactionRoute = "/api/Transaction";
    private const string AccountRoute = "/api/Account";
    private const string TransactionLocked = "transaction_balance_locked";
    private const string AccountLocked = "account_has_locked_transactions";
    private const string BeforeInitDate = "transaction_before_init_date";

    // The business date (UTC+7) of MarkerDate, one day after its stored date.
    internal const string LockedThrough = "2026-03-10";

    internal const string AccountInitDate = "2026-02-01";

    private const string SnapshotSql = """
        SELECT concat(
          (SELECT jsonb_agg(to_jsonb(t) || jsonb_build_object('xmin', t.xmin::text) ORDER BY t.id) FROM transactions t),
          (SELECT jsonb_agg(to_jsonb(a) || jsonb_build_object('xmin', a.xmin::text) ORDER BY a.id) FROM accounts a),
          (SELECT jsonb_agg(to_jsonb(e) || jsonb_build_object('xmin', e.xmin::text) ORDER BY e.id)
           FROM expected_transactions e),
          (SELECT jsonb_agg(to_jsonb(s) || jsonb_build_object('xmin', s.xmin::text) ORDER BY s.account_id)
           FROM account_balance_states s))
        """;

    private static readonly DateTime FirstDate = new(2026, 3, 1, 9, 0, 0);
    private static readonly DateTime InsideDate = new(2026, 3, 5, 9, 0, 0);
    private static readonly DateTime MarkerDate = new(2026, 3, 9, 20, 0, 0);
    private static readonly DateTime AfterDate = new(2026, 3, 20, 9, 0, 0);

    // One second more than the quiet time of a recalculation mark.
    private static readonly TimeSpan PastQuietTime = TimeSpan.FromSeconds(11);

    // Every write that adds, removes or moves a row of the region, or changes the opening of the locked account.
    public static TheoryData<string> PositionWrites => new()
    {
        "create", "record-payment", "move-within-region", "move-out-of-region", "change-no", "change-account",
        "move-date-into-region", "move-account-into-region", "delete", "delete-marker", "change-initial-balance",
        "change-init-date", "delete-account"
    };

    // An amount is not a position: which columns a locked row may change is the rule of the trigger.
    public static TheoryData<string> EveryWrite
    {
        get
        {
            var writes = PositionWrites;
            writes.Add("change-amount");
            return writes;
        }
    }

    // ------------------------------------------------------------------ refused writes

    /// <summary>
    ///     (EN) Every write into the locked region answers 409 {code,message} with the date locked through and leaves
    ///     transactions, accounts, expected transactions and recalculation marks as they were.<br />
    ///     (VI) Mọi thao tác ghi vào đoạn khóa trả 409 {code,message} kèm ngày đã khóa tới và giữ nguyên giao dịch,
    ///     account, kỳ dự kiến và dấu tính lại.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryWrite))]
    public async Task Write_Should_Be_Refused_And_Change_Nothing(string write)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-write");
        var ledger = await SeedAsync(fixture, api);
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await SendAsync(WriteAsync(api, ledger, write));

        // Assert
        AssertRefused(reply, CodeOf(write), write);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) With the balance lock triggers switched off, every write that adds, removes or moves a row of the region, or
    ///     changes the opening of a locked account, is still refused with the same 409 before anything is written: the
    ///     services check the position themselves.<br />
    ///     (VI) Khi tắt trigger khóa số dư, mọi thao tác thêm, bỏ, dời dòng của đoạn khóa hoặc đổi điểm bắt đầu của account
    ///     đang khóa vẫn bị từ chối bằng đúng 409 đó trước khi ghi: service tự kiểm vị trí.
    /// </summary>
    [Theory]
    [MemberData(nameof(PositionWrites))]
    public async Task Service_Should_Refuse_A_Write_By_Position_Without_The_Triggers(string write)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-write-service");
        var ledger = await SeedAsync(fixture, api);
        await DisableLockTriggersAsync(fixture);
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await SendAsync(WriteAsync(api, ledger, write));

        // Assert
        AssertRefused(reply, CodeOf(write), write);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A hard delete of a locked row, which no route offers, throws transaction_balance_locked from the service,
    ///     with and without the triggers, and deletes nothing.<br />
    ///     (VI) Xóa cứng dòng khóa, không route nào có, ném transaction_balance_locked từ service, dù bật hay tắt trigger, và
    ///     không xóa gì.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HardDelete_Should_Be_Refused_For_A_Locked_Transaction(bool triggers)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-write-hard");
        var ledger = await SeedAsync(fixture, api);
        if (!triggers) await DisableLockTriggersAsync(fixture);
        var before = await SnapshotAsync(fixture);

        // Act
        Func<Task> act = () => fixture.WithOwnerAsync(api.UserId,
            services => services.GetRequiredService<ITransactionService>().DeleteHardAsync(ledger.First));

        // Assert
        (await act.Should().ThrowAsync<BalanceLockException>()).Which.Code.Should().Be(TransactionLocked);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A hard delete of an account with locked rows throws account_has_locked_transactions and deletes
    ///     nothing.<br />
    ///     (VI) Xóa cứng account còn dòng khóa ném account_has_locked_transactions và không xóa gì.
    /// </summary>
    [Fact]
    public async Task HardDelete_Should_Be_Refused_For_A_Locked_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-write-hard-account");
        var ledger = await SeedAsync(fixture, api);
        var before = await SnapshotAsync(fixture);

        // Act
        Func<Task> act = () => fixture.WithOwnerAsync(api.UserId,
            services => services.GetRequiredService<IAccountService>().DeleteHardAsync(ledger.Account));

        // Assert
        (await act.Should().ThrowAsync<BalanceLockException>()).Which.Code.Should().Be(AccountLocked);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    // ------------------------------------------------------------------ order of the checks

    /// <summary>
    ///     (EN) A write into the locked region that also breaks a data rule or starts before InitDate is answered for that
    ///     first: invalid data 400, a payment of a period without a date 400, a day before InitDate 409
    ///     transaction_before_init_date, a later InitDate 400. Nothing changes.<br />
    ///     (VI) Thao tác vào đoạn khóa mà còn sai dữ liệu hoặc trước InitDate được trả lời theo lỗi đó trước: dữ liệu sai
    ///     400, ghi nhận kỳ không có ngày 400, ngày trước InitDate 409 transaction_before_init_date, InitDate muộn hơn 400.
    ///     Không gì đổi.
    /// </summary>
    [Theory]
    [InlineData("create-before-init-date", HttpStatusCode.Conflict)]
    [InlineData("create-negative-amount", HttpStatusCode.BadRequest)]
    [InlineData("move-before-init-date", HttpStatusCode.Conflict)]
    [InlineData("update-negative-amount", HttpStatusCode.BadRequest)]
    [InlineData("payment-before-init-date", HttpStatusCode.Conflict)]
    [InlineData("payment-without-date", HttpStatusCode.BadRequest)]
    [InlineData("init-date-later", HttpStatusCode.BadRequest)]
    public async Task Write_Should_Report_Data_And_InitDate_Errors_Before_The_Lock(string write,
        HttpStatusCode status)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-write-order");
        var ledger = await SeedAsync(fixture, api);
        var tooEarly = new DateTime(2026, 1, 15, 9, 0, 0);
        if (write.StartsWith("payment-", StringComparison.Ordinal))
        {
            var date = write == "payment-without-date" ? default : tooEarly;
            (await fixture.ReadAsync(database => database.ExpectedTransactions.IgnoreQueryFilters()
                    .Where(period => period.Id == ledger.Expected)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(period => period.ExpectedDate, date))))
                .Should().Be(1);
        }

        var negative = TransactionForm(ledger.Account, InsideDate, -10m);
        negative["SpentAmount"] = "-10";
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await SendAsync(write switch
        {
            "create-before-init-date" => api.PostFormAsync(TransactionRoute,
                TransactionForm(ledger.Account, tooEarly, -10m)),
            "create-negative-amount" => api.PostFormAsync(TransactionRoute, negative),
            "move-before-init-date" => PutAsync(api, ledger.First, ledger.Account, tooEarly, -10m),
            "update-negative-amount" => api.PutFormAsync($"{TransactionRoute}/{ledger.First}",
                new Dictionary<string, string>(negative) { ["Id"] = ledger.First.ToString() }),
            "init-date-later" => PutAccountAsync(api, ledger.Account, "Locked account", "1000000", "2026-02-15"),
            _ => api.RecordPaymentAsync(ledger.Expected)
        });

        // Assert
        reply.Status.Should().Be(status, reply.Body);
        if (status == HttpStatusCode.Conflict) AssertError(reply, status, BeforeInitDate, write);
        reply.Body.Should().NotContain(LockedThrough).And.NotContain(TransactionLocked);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) With the ids of another owner's locked account and rows, every write answers as it does for a missing one,
    ///     without the locked date, and changes nothing.<br />
    ///     (VI) Với id account và dòng đang khóa của người khác, mọi thao tác ghi trả lời như với id không tồn tại, không
    ///     nêu ngày khóa, và không đổi gì.
    /// </summary>
    [Fact]
    public async Task Write_Should_Not_Reveal_The_Lock_Of_Another_Owner()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var owner = await fixture.LoginAsync("lock-write-owner");
        using var caller = await fixture.LoginAsync("lock-write-caller");
        var foreign = await SeedAsync(fixture, owner);
        var accountId = await caller.CreateAccountAsync("Caller account");
        var row = await CreateRowAsync(caller, accountId, InsideDate, -10m);
        var unbound = await caller.CreateExpectedAsync(InsideDate, 50m);
        var before = await SnapshotAsync(fixture);
        (string Case, HttpStatusCode Status, Func<Task<HttpResponseMessage>> Send)[] writes =
        [
            ("create", HttpStatusCode.BadRequest, () => caller.PostFormAsync(TransactionRoute,
                TransactionForm(foreign.Account, InsideDate, -10m))),
            ("move an own row in", HttpStatusCode.BadRequest,
                () => PutAsync(caller, row, foreign.Account, InsideDate, -10m)),
            ("record payment", HttpStatusCode.NotFound, () => caller.RecordPaymentAsync(unbound, foreign.Account)),
            ("update a foreign row", HttpStatusCode.NotFound,
                () => PutAsync(caller, foreign.First, accountId, InsideDate, -10m)),
            ("delete a foreign row", HttpStatusCode.NotFound,
                () => caller.DeleteAsync($"{TransactionRoute}/{foreign.First}")),
            ("update a foreign account", HttpStatusCode.NotFound,
                () => PutAccountAsync(caller, foreign.Account, "Taken", "1", AccountInitDate)),
            ("delete a foreign account", HttpStatusCode.NotFound,
                () => caller.DeleteAsync($"{AccountRoute}/{foreign.Account}"))
        ];

        foreach (var write in writes)
        {
            // Act
            var reply = await SendAsync(write.Send());

            // Assert
            reply.Status.Should().Be(write.Status, $"{write.Case}: {reply.Body}");
            reply.Body.Should().NotContain(LockedThrough, write.Case).And.NotContain(TransactionLocked, write.Case)
                .And.NotContain(AccountLocked, write.Case);
        }

        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    // ------------------------------------------------------------------ description edits and omitted fields

    /// <summary>
    ///     (EN) Editing only the description of a locked row with exactly the payload of the web detail panel succeeds, with
    ///     an empty note and group and with every field filled; every other column keeps its value and the row stays
    ///     locked.<br />
    ///     (VI) Chỉ sửa mô tả của dòng khóa bằng đúng payload của panel chi tiết trên web thì được, khi note và group trống
    ///     lẫn khi mọi trường có giá trị; mọi cột khác giữ nguyên và dòng vẫn khóa.
    /// </summary>
    [Theory]
    [InlineData("note = '', \"group\" = ''")]
    [InlineData(FilledColumns)]
    public async Task Update_Should_Save_A_Description_Sent_By_The_Web_Detail_Panel(string columns)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-write-web");
        var ledger = await SeedAsync(fixture, api, columns);
        var stored = await GetTransactionAsync(api, ledger.Marker);
        // Every column but the edited one and the audit pair, with an empty text read as null.
        const string rowSql = """
            SELECT jsonb_object_agg(column_value.key,
                       CASE WHEN column_value.value = '""'::jsonb THEN 'null'::jsonb ELSE column_value.value END)::text
            FROM transactions t,
                 jsonb_each(to_jsonb(t) - 'description' - 'updated_at' - 'update_by') column_value
            WHERE t.id = @id
            """;
        var row = await ScalarAsync(fixture, rowSql, IdParameter(ledger.Marker));

        // Act
        var reply = await SendAsync(api.PutFormAsync($"{TransactionRoute}/{ledger.Marker}",
            DetailPanelForm(stored, "Edited description")));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        (await ScalarAsync(fixture, rowSql, IdParameter(ledger.Marker))).Should().Be(row);
        (await ScalarAsync(fixture, "SELECT concat(description, '|', is_balance_locked) FROM transactions " +
                                    "WHERE id = @id", IdParameter(ledger.Marker)))
            .Should().Be("Edited description|t");
    }

    private const string FilledColumns =
        "note = 'Stored note', \"group\" = 'Stored group', category_summary = 'Food', balance_bank = 555, " +
        "balance_manual = 77, available_limit = 100.5, available_limit_compare = 90, transaction_code = 'TX-1', " +
        "sync_misa = true, sync_sms = true, vn = true, import_from = 'csv', increase_credit_limit = 10, " +
        "used_percent = 25";

    /// <summary>
    ///     (EN) On a locked row, leaving out a field that an update clears is refused and changes nothing; leaving out No or
    ///     BalanceBank, which an update keeps, is accepted.<br />
    ///     (VI) Trên dòng khóa, bỏ sót một trường mà thao tác sửa sẽ xóa thì bị từ chối và không đổi gì; bỏ sót No hoặc
    ///     BalanceBank, vốn được giữ, thì được.
    /// </summary>
    [Fact]
    public async Task Update_Should_Refuse_An_Omitted_Field_That_Would_Clear_A_Locked_Value()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-write-omitted");
        var ledger = await SeedAsync(fixture, api, FilledColumns);
        var complete = DetailPanelForm(await GetTransactionAsync(api, ledger.Marker), "Reconciled transaction");
        string[] cleared =
        [
            "note", "group", "categorySummary", "transactionCode", "syncMisa", "syncSms", "vn", "availableLimit",
            "availableLimitCompare", "importFrom", "increaseCreditLimit", "usedPercent", "categoryType", "spentAmount"
        ];
        complete.Keys.Should().Contain(cleared).And.Contain(["no", "balanceBank"]);

        foreach (var field in cleared)
        {
            var form = new Dictionary<string, string>(complete);
            form.Remove(field);
            var before = await SnapshotAsync(fixture);

            // Act
            var reply = await SendAsync(api.PutFormAsync($"{TransactionRoute}/{ledger.Marker}", form));

            // Assert
            AssertRefused(reply, TransactionLocked, field);
            (await SnapshotAsync(fixture)).Should().Be(before, field);
        }

        foreach (var field in new[] { "no", "balanceBank" })
        {
            var form = new Dictionary<string, string>(complete);
            form.Remove(field);

            // Act
            var reply = await SendAsync(api.PutFormAsync($"{TransactionRoute}/{ledger.Marker}", form));

            // Assert
            reply.Status.Should().Be(HttpStatusCode.OK, $"{field}: {reply.Body}");
        }
    }

    // ------------------------------------------------------------------ permitted writes

    /// <summary>
    ///     (EN) A pending expected transaction can be confirmed with a locked row, which is not changed.<br />
    ///     (VI) Kỳ dự kiến đang chờ confirm được với dòng khóa, dòng đó không đổi.
    /// </summary>
    [Fact]
    public async Task Confirm_Should_Link_A_Locked_Row()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-write-confirm");
        var ledger = await SeedAsync(fixture, api);
        const string rowSql = "SELECT concat(to_jsonb(t), t.xmin) FROM transactions t WHERE t.id = @id";
        var row = await ScalarAsync(fixture, rowSql, IdParameter(ledger.First));

        // Act
        var reply = await SendAsync(api.ConfirmExpectedAsync(ledger.Expected, ledger.First));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        (await ScalarAsync(fixture, "SELECT actual_transaction_id::text FROM expected_transactions WHERE id = @id",
            IdParameter(ledger.Expected))).Should().Be(ledger.First.ToString());
        (await ScalarAsync(fixture, rowSql, IdParameter(ledger.First))).Should().Be(row);
    }

    /// <summary>
    ///     (EN) After the marker, on its own business day too, create, record payment, update and delete succeed, also for
    ///     a row at the instant of the marker, which gets a higher No.<br />
    ///     (VI) Sau mốc, kể cả cùng ngày nghiệp vụ, tạo, ghi nhận thanh toán, sửa và xóa đều được, kể cả dòng cùng thời điểm
    ///     với mốc vì nhận No lớn hơn.
    /// </summary>
    [Fact]
    public async Task Writes_After_The_Marker_Should_Succeed_On_The_Same_Business_Day()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-write-after");
        var ledger = await SeedAsync(fixture, api);
        var sameDay = MarkerDate.AddHours(3);
        var period = await api.CreateExpectedAsync(sameDay, 50m, accountId: ledger.Account);

        // Act
        var atMarker = await CreateRowAsync(api, ledger.Account, MarkerDate, -5m);
        var later = await CreateRowAsync(api, ledger.Account, sameDay, -5m);
        var payment = await SendAsync(api.RecordPaymentAsync(period));
        var update = await SendAsync(PutAsync(api, later, ledger.Account, sameDay.AddHours(-1), -6m));
        var deleted = await SendAsync(api.DeleteAsync($"{TransactionRoute}/{later}"));

        // Assert
        payment.Status.Should().Be(HttpStatusCode.OK, payment.Body);
        update.Status.Should().Be(HttpStatusCode.OK, update.Body);
        deleted.Status.Should().Be(HttpStatusCode.OK, deleted.Body);
        (await ScalarAsync(fixture,
                "SELECT (t.no > m.no)::text FROM transactions t, transactions m WHERE t.id = @id AND m.id = @marker",
                IdParameter(atMarker), new NpgsqlParameter("marker", ledger.Marker)))
            .Should().Be("true");
    }

    /// <summary>
    ///     (EN) An account with locked rows can be renamed; no transaction changes.<br />
    ///     (VI) Account còn dòng khóa vẫn đổi tên được; không giao dịch nào đổi.
    /// </summary>
    [Fact]
    public async Task Rename_Should_Succeed_On_A_Locked_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("lock-write-rename");
        var ledger = await SeedAsync(fixture, api);
        const string rowsSql =
            "SELECT string_agg(concat(to_jsonb(t), t.xmin), '|' ORDER BY t.id) FROM transactions t";
        var rows = await ScalarAsync(fixture, rowsSql);

        // Act
        var reply = await SendAsync(PutAccountAsync(api, ledger.Account, "Renamed account", "1000000",
            AccountInitDate));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        (await ScalarAsync(fixture, "SELECT name FROM accounts WHERE id = @id", IdParameter(ledger.Account)))
            .Should().Be("Renamed account");
        (await ScalarAsync(fixture, rowsSql)).Should().Be(rows);
    }

    // ------------------------------------------------------------------ concurrency

    /// <summary>
    ///     (EN) A create, a move into the region or a delete racing with lock to never leaves an unlocked row inside the
    ///     region: after the lock the write is refused; before it the write succeeds and the lock is refused as pending.
    ///     Without the triggers the write that waited for the lock is still refused, so it reads the marker under the account
    ///     lock.<br />
    ///     (VI) Tạo, chuyển vào đoạn hoặc xóa đồng thời với lock to không bao giờ để dòng chưa khóa trong đoạn: sau khi khóa
    ///     thì thao tác ghi bị từ chối; trước khi khóa thì ghi được và khóa bị từ chối vì còn chờ tính. Khi tắt trigger, thao
    ///     tác chờ khóa vẫn bị từ chối, tức là nó đọc mốc dưới khóa account.
    /// </summary>
    [Theory]
    [InlineData("create", true, true)]
    [InlineData("create", true, false)]
    [InlineData("move-date-into-region", true, true)]
    [InlineData("move-date-into-region", true, false)]
    [InlineData("delete", true, true)]
    [InlineData("create", false, true)]
    [InlineData("move-date-into-region", false, true)]
    [InlineData("delete", false, true)]
    public async Task Parallel_Write_And_LockTo_Should_Leave_No_Unlocked_Row_In_The_Region(string write,
        bool lockFirst, bool triggers)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("lock-write-race");
        var accountId = await api.CreateAccountAsync("Raced account");
        var first = await CreateRowAsync(api, accountId, FirstDate, -10m);
        var target = await CreateRowAsync(api, accountId, MarkerDate, -20m);
        var after = await CreateRowAsync(api, accountId, AfterDate, -30m);
        clock.Advance(PastQuietTime);
        await ActivatorUtilities.CreateInstance<BalanceRecalculationWorker>(fixture.Factory.Services)
            .RunOnceAsync(CancellationToken.None);
        var version = (await GetTransactionAsync(api, target)).GetProperty("version").GetString()!;
        if (!triggers) await DisableLockTriggersAsync(fixture);
        var ledger = new Ledger(accountId, first, target, after, default, default, default);

        Task<Reply> LockAsync() => SendAsync(api.PostFormAsync($"{AccountRoute}/{accountId}/lock-balance/{target}",
            new Dictionary<string, string> { ["version"] = version }));

        Task<Reply> locking;
        Task<Reply> writing;

        // Act
        // Waiters get an advisory lock in the order they asked for it.
        await using (var connection = await fixture.OpenConnectionAsync())
        await using (var holder = await connection.BeginTransactionAsync())
        {
            await using var hold = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))",
                connection, holder);
            hold.Parameters.AddWithValue("key", $"account:{api.UserId:N}:{accountId:N}");
            await hold.ExecuteNonQueryAsync();
            if (lockFirst)
            {
                locking = LockAsync();
                await WaitForLockWaitersAsync(fixture, 1, locking);
                writing = SendAsync(WriteAsync(api, ledger, write));
            }
            else
            {
                writing = SendAsync(WriteAsync(api, ledger, write));
                await WaitForLockWaitersAsync(fixture, 1, writing);
                locking = LockAsync();
            }

            await WaitForLockWaitersAsync(fixture, 2, locking, writing);
        }

        var lockReply = await locking;
        var writeReply = await writing;

        // Assert
        if (lockFirst)
        {
            lockReply.Status.Should().Be(HttpStatusCode.OK, lockReply.Body);
            writeReply.Status.Should().Be(HttpStatusCode.Conflict, writeReply.Body);
            // A delete read its row before the wait, so the row version may refuse it first.
            Json(writeReply.Body).GetProperty("code").GetString().Should().BeOneOf(
                write == "delete" ? [TransactionLocked, "concurrency_conflict"] : [TransactionLocked]);
        }
        else
        {
            writeReply.Status.Should().Be(HttpStatusCode.OK, writeReply.Body);
            AssertError(lockReply, HttpStatusCode.Conflict, "balance_lock_pending", write);
        }

        (await ScalarAsync(fixture, "SELECT count(*)::text FROM transactions WHERE is_balance_locked"))
            .Should().Be(lockFirst ? "2" : "0");
        (await ScalarAsync(fixture, """
            SELECT count(*)::text
            FROM accounts a
            JOIN transactions m ON m.id = a.last_locked_transaction_id
            JOIN transactions t ON t.account_id = a.id AND t.is_deleted IS NULL
            WHERE NOT t.is_balance_locked
              AND (t.transaction_date, t.no IS NULL, coalesce(t.no, 0), t.id)
                  <= (m.transaction_date, m.no IS NULL, coalesce(m.no, 0), m.id)
            """)).Should().Be("0");
    }

    // ------------------------------------------------------------------ writes

    private static string CodeOf(string write) =>
        write is "change-initial-balance" or "change-init-date" or "delete-account"
            ? AccountLocked
            : TransactionLocked;

    private static Task<HttpResponseMessage> WriteAsync(BackendFinanceClient api, Ledger ledger, string write) =>
        write switch
        {
            "create" => api.PostFormAsync(TransactionRoute, TransactionForm(ledger.Account, InsideDate, -10m)),
            "record-payment" => api.RecordPaymentAsync(ledger.Expected),
            "move-within-region" => PutAsync(api, ledger.First, ledger.Account, InsideDate, -10m),
            "move-out-of-region" => PutAsync(api, ledger.First, ledger.Account, AfterDate.AddDays(1), -10m),
            "change-no" => PutAsync(api, ledger.First, ledger.Account, FirstDate, -10m, no: 7),
            "change-account" => PutAsync(api, ledger.First, ledger.OtherAccount, FirstDate, -10m),
            "change-amount" => PutAsync(api, ledger.First, ledger.Account, FirstDate, -11m),
            "move-date-into-region" => PutAsync(api, ledger.After, ledger.Account, InsideDate, -30m),
            "move-account-into-region" => PutAsync(api, ledger.OtherRow, ledger.Account, InsideDate, -40m),
            "delete" => api.DeleteAsync($"{TransactionRoute}/{ledger.First}"),
            "delete-marker" => api.DeleteAsync($"{TransactionRoute}/{ledger.Marker}"),
            "change-initial-balance" => PutAccountAsync(api, ledger.Account, "Locked account", "2000000",
                AccountInitDate),
            "change-init-date" => PutAccountAsync(api, ledger.Account, "Locked account", "1000000", "2026-01-01"),
            "delete-account" => api.DeleteAsync($"{AccountRoute}/{ledger.Account}"),
            _ => throw new ArgumentOutOfRangeException(nameof(write), write, null)
        };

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

    private static Task<HttpResponseMessage> PutAsync(BackendFinanceClient api, Guid id, Guid accountId, DateTime date,
        decimal amount, int? no = null)
    {
        var form = TransactionForm(accountId, date, amount);
        form["Id"] = id.ToString();
        if (no != null) form["No"] = no.Value.ToString(CultureInfo.InvariantCulture);
        return api.PutFormAsync($"{TransactionRoute}/{id}", form);
    }

    private static Task<HttpResponseMessage> PutAccountAsync(BackendFinanceClient api, Guid id, string name,
        string initialBalance, string initDate) =>
        api.PutFormAsync($"{AccountRoute}/{id}", new Dictionary<string, string>
        {
            ["Id"] = id.ToString(), ["Name"] = name, ["Type"] = "Bank", ["Currency"] = "VND",
            ["InitialBalance"] = initialBalance, ["InitDate"] = initDate
        });

    // What TransactionDetailPanel of the web (origin/feature/epic-26) sends when only the description changed: the fields
    // of its form filled from the API answer, through buildTransactionUpdatePayload; ConvertObjectToFormData then leaves
    // out every falsy value but 0.
    private static Dictionary<string, string> DetailPanelForm(JsonElement stored, string description)
    {
        var form = new Dictionary<string, string> { ["description"] = description };
        string[] copied =
        [
            "id", "accountId", "transactionDate", "no", "balanceBank", "availableLimit", "availableLimitCompare",
            "transactionCode", "syncMisa", "syncSms", "vn", "categorySummary", "note", "importFrom",
            "increaseCreditLimit", "usedPercent", "group"
        ];
        foreach (var name in copied)
        {
            if (!stored.TryGetProperty(name, out var value)) continue;
            var text = value.ValueKind switch
            {
                JsonValueKind.True => "true",
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.String => value.GetString(),
                _ => null
            };
            if (!string.IsNullOrEmpty(text)) form[name] = text;
        }

        var revenue = stored.GetProperty("revenueAmount").GetDecimal();
        var spent = stored.GetProperty("spentAmount").GetDecimal();
        form["revenueAmount"] = (revenue > 0 ? revenue : 0).ToString(CultureInfo.InvariantCulture);
        form["spentAmount"] = (revenue > 0 ? 0 : spent).ToString(CultureInfo.InvariantCulture);
        form["categoryType"] = ((int)Enum.Parse<CategoryType>(stored.GetProperty("categoryType").GetString()!))
            .ToString(CultureInfo.InvariantCulture);
        return form;
    }

    // ------------------------------------------------------------------ data

    // A locked account with a row before the marker, the marker and a row after it, an open account with a row dated
    // inside the region, and a pending period dated inside it. markerColumns sets columns of the marker before the lock.
    private static async Task<Ledger> SeedAsync(Thm3PostgresFixture fixture, BackendFinanceClient api,
        string? markerColumns = null)
    {
        var accountId = await api.CreateAccountAsync("Locked account");
        var first = await CreateRowAsync(api, accountId, FirstDate, -10m);
        var marker = await CreateRowAsync(api, accountId, MarkerDate, -20m);
        var after = await CreateRowAsync(api, accountId, AfterDate, -30m);
        var otherAccount = await api.CreateAccountAsync("Open account");
        var otherRow = await CreateRowAsync(api, otherAccount, InsideDate, -40m);
        var expected = await api.CreateExpectedAsync(InsideDate, 50m, accountId: accountId);
        if (markerColumns != null)
            (await fixture.ExecuteSqlAsync($"UPDATE transactions SET {markerColumns} WHERE id = @id",
                IdParameter(marker))).Should().Be(1);
        await LockThroughAsync(fixture, marker);
        return new Ledger(accountId, first, marker, after, otherAccount, otherRow, expected);
    }

    // Moves InitDate up to AccountInitDate and locks the account of the marker up to it, as lock to does, without
    // waiting for the balances.
    internal static async Task LockThroughAsync(Thm3PostgresFixture fixture, Guid marker)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand($"""
            SELECT set_config('corefinance.balance_lock', 'on', true);
            UPDATE accounts SET init_date = date '{AccountInitDate}'
            WHERE id = (SELECT account_id FROM transactions WHERE id = @marker);
            UPDATE transactions t SET is_balance_locked = true
            FROM transactions m
            WHERE m.id = @marker AND t.account_id = m.account_id AND t.is_deleted IS NULL
              AND (t.transaction_date, t.no IS NULL, coalesce(t.no, 0), t.id)
                  <= (m.transaction_date, m.no IS NULL, coalesce(m.no, 0), m.id);
            UPDATE accounts SET last_locked_transaction_id = @marker
            WHERE id = (SELECT account_id FROM transactions WHERE id = @marker);
            """, connection, transaction);
        command.Parameters.AddWithValue("marker", marker);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }

    // Leaves the services as the only guard of the region.
    internal static Task<int> DisableLockTriggersAsync(Thm3PostgresFixture fixture) => fixture.ExecuteSqlAsync("""
        ALTER TABLE transactions DISABLE TRIGGER balance_lock_insert;
        ALTER TABLE transactions DISABLE TRIGGER balance_lock_update;
        ALTER TABLE transactions DISABLE TRIGGER balance_lock_delete;
        ALTER TABLE accounts DISABLE TRIGGER balance_lock_insert;
        ALTER TABLE accounts DISABLE TRIGGER balance_lock_update;
        ALTER TABLE accounts DISABLE TRIGGER balance_lock_delete;
        """);

    internal static Task<string> SnapshotAsync(Thm3PostgresFixture fixture) => ScalarAsync(fixture, SnapshotSql);

    private static async Task<string> ScalarAsync(Thm3PostgresFixture fixture, string sql,
        params NpgsqlParameter[] parameters)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static NpgsqlParameter IdParameter(Guid id) => new("id", NpgsqlDbType.Uuid) { Value = id };

    private static async Task<Guid> CreateRowAsync(BackendFinanceClient api, Guid accountId, DateTime date,
        decimal amount)
    {
        using var response = await api.PostFormAsync(TransactionRoute, TransactionForm(accountId, date, amount));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BackendFinanceClient.IdOf(response);
    }

    private static async Task<JsonElement> GetTransactionAsync(BackendFinanceClient api, Guid id)
    {
        var reply = await SendAsync(api.GetAsync($"{TransactionRoute}/{id}"));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        return Json(reply.Body);
    }

    private static async Task WaitForLockWaitersAsync(Thm3PostgresFixture fixture, int count,
        params Task[] operations)
    {
        var waited = Stopwatch.StartNew();
        while (int.Parse(await ScalarAsync(fixture,
                   "SELECT count(*)::text FROM pg_stat_activity WHERE datname = current_database() " +
                   "AND wait_event_type = 'Lock'"), CultureInfo.InvariantCulture) < count)
        {
            operations.Should().NotContain(operation => operation.IsCompleted, "every operation must wait");
            waited.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20), "lock waiters are expected");
            await Task.Delay(10);
        }
    }

    // ------------------------------------------------------------------ replies

    internal static async Task<Reply> SendAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static JsonElement Json(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    internal static string AssertError(Reply reply, HttpStatusCode status, string code, string because)
    {
        reply.Status.Should().Be(status, $"{because}: {reply.Body}");
        var root = Json(reply.Body);
        root.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(["code", "message"], because);
        root.GetProperty("code").GetString().Should().Be(code, because);
        return root.GetProperty("message").GetString()!;
    }

    // The service and the trigger answer with one message, which names the date locked through.
    internal static void AssertRefused(Reply reply, string code, string because) =>
        AssertError(reply, HttpStatusCode.Conflict, code, because).Should().Be(string.Format(
            CultureInfo.InvariantCulture,
            code == AccountLocked
                ? CoreFinanceMessages.AccountHasLockedTransactionsFormat
                : CoreFinanceMessages.TransactionBalanceLockedFormat,
            LockedThrough), because);

    internal sealed record Reply(HttpStatusCode Status, string Body);

    private sealed record Ledger(Guid Account, Guid First, Guid Marker, Guid After, Guid OtherAccount, Guid OtherRow,
        Guid Expected);

    // Only the current time is controlled: timers stay real.
    private sealed class TestClock : TimeProvider
    {
        private long _utcTicks = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
    }
}
