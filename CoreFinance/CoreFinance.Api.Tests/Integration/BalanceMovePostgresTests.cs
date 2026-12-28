using System.Diagnostics;
using CoreFinance.Api.Tests.Helpers;
using CoreFinance.Application.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real PostgreSQL proof of the MoveBalancesToManual migration on data of the previous release: each case builds
///     its own database up to that release, seeds rows with raw SQL, then applies the migration. Covers the move, the
///     recalculation marks, atomicity, the refused Down, the recalculation that follows and the shipped switch.<br />
///     (VI) Bằng chứng PostgreSQL thật cho migration MoveBalancesToManual trên dữ liệu của bản phát hành trước: mỗi case
///     dựng database riêng tới bản đó, seed bằng SQL thô rồi áp migration. Phủ việc chuyển số, dấu tính lại, tính trọn gói,
///     Down bị từ chối, lượt tính lại sau đó và công tắc trong file cấu hình.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceMovePostgresTests
{
    private const string PreviousMigrationSuffix = "_AddTransactionBalanceColumns";
    private const string MigrationSuffix = "_MoveBalancesToManual";
    private const string SoftDeletedMarker = "20261229000000";
    private const string FailureMarker = "balance-move-test-failure-4c1d9e";

    private const string TransactionSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(t) ORDER BY t.id), '[]')::text FROM transactions t";

    // Every column the move has no business with, BalanceCompare included.
    private const string UntouchedColumnsSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(t) - 'balance' - 'balance_manual' - 'balance_bank' ORDER BY t.id), " +
        "'[]')::text FROM transactions t";

    private const string AccountSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(a) ORDER BY a.id), '[]')::text FROM accounts a";

    private const string MarkSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(s) ORDER BY s.id), '[]')::text FROM account_balance_states s";

    // The counts of the release runbook: the old columns before the move, the new ones after it.
    private const string OldCountsSql =
        "SELECT concat_ws('|', count(*), count(balance), sum(balance), count(balance_compare), sum(balance_compare)) " +
        "FROM transactions";

    private const string NewCountsSql =
        "SELECT concat_ws('|', count(*), count(balance_manual), sum(balance_manual), count(balance_bank), " +
        "sum(balance_bank)) FROM transactions";

    /// <summary>
    ///     (EN) Each old `Balance` goes to an empty `BalanceManual` and each `BalanceCompare` to an empty `BalanceBank`, a
    ///     filled target is kept, and `Balance` ends empty. Soft-deleted rows and rows of soft-deleted or unowned accounts
    ///     are moved too, and no other column of transactions or accounts changes.<br />
    ///     (VI) Mỗi `Balance` cũ sang `BalanceManual` còn trống và mỗi `BalanceCompare` sang `BalanceBank` còn trống, đích
    ///     đã có số được giữ, còn `Balance` thành trống. Dòng xóa mềm và dòng của account đã xóa hoặc không có owner cũng
    ///     được chuyển, không cột nào khác của giao dịch hay account bị đổi.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Move_Each_Old_Balance_Into_Its_Empty_Target_And_Empty_Balance()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        var owner = Guid.NewGuid();
        var account = await InsertAccountAsync(fixture, owner);
        var deletedAccount = await InsertAccountAsync(fixture, owner, isDeleted: SoftDeletedMarker);
        var unownedAccount = await InsertAccountAsync(fixture, null);
        var emptyOwnerAccount = await InsertAccountAsync(fixture, Guid.Empty);
        var expected = new Dictionary<Guid, Amounts>();

        async Task SeedAsync(int id, Amounts before, Amounts after, Guid? accountId = null, string? isDeleted = null)
        {
            var rowOwner = accountId == unownedAccount ? (Guid?)null
                : accountId == emptyOwnerAccount ? Guid.Empty
                : owner;
            await InsertTransactionAsync(fixture, RowId(id), rowOwner, accountId ?? account, before,
                isDeleted: isDeleted);
            expected.Add(RowId(id), after);
        }

        // Amounts are Balance, BalanceManual, BalanceBank, BalanceCompare.
        await SeedAsync(1, new(955000.55m, null, null, 955100.25m), new(null, 955000.55m, 955100.25m, 955100.25m));
        await SeedAsync(2, new(-10.25m, null, null, null), new(null, -10.25m, null, null));
        await SeedAsync(3, new(0m, null, null, 0m), new(null, 0m, 0m, 0m));
        // Rows written by the previous release have no balance; its API could still write BalanceCompare.
        await SeedAsync(4, new(null, null, null, null), new(null, null, null, null));
        await SeedAsync(5, new(null, 5.5m, 6.5m, null), new(null, 5.5m, 6.5m, null));
        await SeedAsync(9, new(null, null, null, 42m), new(null, null, 42m, 42m));
        // A target that already holds a value wins.
        await SeedAsync(6, new(11m, 13m, 14m, 12m), new(null, 13m, 14m, 12m));
        await SeedAsync(7, new(21m, 23m, null, 22m), new(null, 23m, 22m, 22m));
        await SeedAsync(8, new(31m, null, 34m, 32m), new(null, 31m, 34m, 32m));
        await SeedAsync(10, new(51m, null, null, 52m), new(null, 51m, 52m, 52m), isDeleted: SoftDeletedMarker);
        await SeedAsync(11, new(61m, null, null, 62m), new(null, 61m, 62m, 62m), deletedAccount);
        await SeedAsync(12, new(71m, null, null, 72m), new(null, 71m, 72m, 72m), unownedAccount);
        await SeedAsync(13, new(81m, null, null, 82m), new(null, 81m, 82m, 82m), emptyOwnerAccount);
        var untouchedBefore = await ScalarAsync(fixture, UntouchedColumnsSql);
        var accountsBefore = await ScalarAsync(fixture, AccountSnapshotSql);

        // Act
        await fixture.MigrateAsync(target);

        // Assert
        (await ReadAmountsAsync(fixture)).Should().BeEquivalentTo(expected);
        (await ScalarAsync(fixture, UntouchedColumnsSql)).Should().Be(untouchedBefore);
        (await ScalarAsync(fixture, AccountSnapshotSql)).Should().Be(accountsBefore);
        (await ReadAppliedAsync(fixture)).Should().Contain(target);
    }

    /// <summary>
    ///     (EN) Every owned account, soft-deleted and empty ones included, ends with one mark of its owner: Pending from the
    ///     first row, no failures and due now in UTC, whatever mark it had and whatever the database time zone is. An
    ///     account without owner, null or the all-zero id, gets none.<br />
    ///     (VI) Mọi account có owner, kể cả đã xóa mềm hoặc không có giao dịch, có đúng một dấu của owner đó: Pending từ dòng
    ///     đầu, chưa lỗi lần nào và đến hạn ngay theo UTC, dù trước đó mang dấu nào và database đặt múi giờ nào. Account
    ///     không có owner, null hoặc id toàn số 0, không có dấu.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Mark_Every_Owned_Account_Pending_From_The_First_Row()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        // The mark is read as UTC, so a local time of a server east of UTC would delay the recalculation by hours.
        await SetDatabaseTimeZoneAsync(fixture, "Asia/Ho_Chi_Minh");
        var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();
        var unmarked = await InsertAccountAsync(fixture, owner);
        var retrying = await InsertAccountAsync(fixture, owner);
        var stopped = await InsertAccountAsync(fixture, owner);
        var upToDate = await InsertAccountAsync(fixture, owner);
        var deleted = await InsertAccountAsync(fixture, owner, isDeleted: SoftDeletedMarker);
        var empty = await InsertAccountAsync(fixture, owner);
        var foreign = await InsertAccountAsync(fixture, otherOwner);
        await InsertAccountAsync(fixture, null);
        await InsertAccountAsync(fixture, Guid.Empty);
        await InsertTransactionAsync(fixture, RowId(1), owner, unmarked, new(10m, null, null, null));
        var future = DateTime.UtcNow.AddDays(1);
        await InsertMarkAsync(fixture, retrying, owner, BalanceRecalculationStatus.Pending, new(2026, 3, 5), future, 3);
        await InsertMarkAsync(fixture, stopped, owner, BalanceRecalculationStatus.Error, new(2026, 3, 6), future, 6);
        await InsertMarkAsync(fixture, upToDate, owner, BalanceRecalculationStatus.UpToDate, new(2026, 3, 7), future, 0);

        // Act
        var before = DateTime.UtcNow;
        await fixture.MigrateAsync(target);
        var after = DateTime.UtcNow;

        // Assert
        Mark PendingFor(Guid userId) => new(userId, BalanceRecalculationStatus.Pending, null, 0);
        (await ReadMarksAsync(fixture)).Should().BeEquivalentTo(new Dictionary<Guid, Mark>
        {
            [unmarked] = PendingFor(owner),
            [retrying] = PendingFor(owner),
            [stopped] = PendingFor(owner),
            [upToDate] = PendingFor(owner),
            [deleted] = PendingFor(owner),
            [empty] = PendingFor(owner),
            [foreign] = PendingFor(otherOwner)
        });
        var dueTimes = await fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters()
            .Select(state => state.DueAt).ToListAsync());
        dueTimes.Should().OnlyContain(dueAt => dueAt >= before.AddMinutes(-1) && dueAt <= after.AddMinutes(1));
    }

    /// <summary>
    ///     (EN) A write of the running previous release that has read a transaction and its mark when the migration starts
    ///     finishes first, without a deadlock, and its mark does not narrow the one of the migration: the account is still
    ///     recalculated from its first row.<br />
    ///     (VI) Thao tác ghi của bản trước đang chạy, đã đọc giao dịch và dấu khi migration bắt đầu, được hoàn tất trước mà
    ///     không kẹt khóa, và dấu của nó không thu hẹp dấu của migration: account vẫn được tính lại từ dòng đầu.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Wait_For_A_Running_Write_And_Still_Mark_The_Account_From_Its_First_Row()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        var owner = Guid.NewGuid();
        var account = await InsertAccountAsync(fixture, owner);
        var from = new DateTime(2026, 3, 5);
        await InsertTransactionAsync(fixture, RowId(1), owner, account, new(955000.55m, null, null, 955100.25m));
        await InsertMarkAsync(fixture, account, owner, BalanceRecalculationStatus.Pending, from, DateTime.UtcNow, 0);
        // The statements of linking a debt to a transaction, which saves the mark before the row.
        await using var writer = await fixture.OpenConnectionAsync();
        await using var write = await writer.BeginTransactionAsync();
        await using var read = new NpgsqlCommand(
            "SELECT * FROM transactions; SELECT * FROM account_balance_states", writer, write);
        await read.ExecuteNonQueryAsync();

        // Act
        var upgrade = fixture.MigrateAsync(target);
        while (!upgrade.IsCompleted && await ScalarAsync(fixture,
                   "SELECT count(*)::text FROM pg_locks WHERE NOT granted AND database = " +
                   "(SELECT oid FROM pg_database WHERE datname = current_database())") == "0")
            await Task.Delay(50);
        await using var save = new NpgsqlCommand(
            "UPDATE account_balance_states SET recalculate_from = @from; UPDATE transactions SET description = 'Linked'",
            writer, write);
        save.Parameters.Add(Param("from", NpgsqlDbType.Timestamp, from));
        await save.ExecuteNonQueryAsync();
        await write.CommitAsync();
        await upgrade;

        // Assert
        (await ReadMarksAsync(fixture)).Should().BeEquivalentTo(new Dictionary<Guid, Mark>
        {
            [account] = new(owner, BalanceRecalculationStatus.Pending, null, 0)
        });
        (await ReadAmountsAsync(fixture)).Should().Equal(new Dictionary<Guid, Amounts>
        {
            [RowId(1)] = new(null, 955000.55m, 955100.25m, 955100.25m)
        });
    }

    /// <summary>
    ///     (EN) When writing the marks fails, the migration leaves every transaction, account and mark as it was and is not
    ///     recorded.<br />
    ///     (VI) Khi ghi dấu bị lỗi, migration để nguyên mọi giao dịch, account và dấu, và không được ghi nhận.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Change_Nothing_When_Marking_The_Accounts_Fails()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        await SeedMarkedAndUnmarkedAccountAsync(fixture);
        await fixture.ExecuteSqlAsync($"""
            CREATE FUNCTION balance_move_test_fail() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                RAISE EXCEPTION '{FailureMarker}';
            END;
            $body$;
            CREATE TRIGGER balance_move_test_fail BEFORE INSERT OR UPDATE ON account_balance_states
                FOR EACH ROW EXECUTE FUNCTION balance_move_test_fail();
            """);
        var transactionsBefore = await ScalarAsync(fixture, TransactionSnapshotSql);
        var accountsBefore = await ScalarAsync(fixture, AccountSnapshotSql);
        var marksBefore = await ScalarAsync(fixture, MarkSnapshotSql);

        // Act
        Func<Task> upgrade = () => fixture.MigrateAsync(target);

        // Assert
        (await upgrade.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Be(FailureMarker);
        (await ScalarAsync(fixture, TransactionSnapshotSql)).Should().Be(transactionsBefore);
        (await ScalarAsync(fixture, AccountSnapshotSql)).Should().Be(accountsBefore);
        (await ScalarAsync(fixture, MarkSnapshotSql)).Should().Be(marksBefore);
        (await ReadAppliedAsync(fixture)).Should().NotContain(target);
    }

    /// <summary>
    ///     (EN) Down is refused with the `irreversible:` marker and the migration id, and changes nothing.<br />
    ///     (VI) Down bị từ chối với dấu `irreversible:` và id của migration, và không đổi gì.
    /// </summary>
    [Fact]
    public async Task Downgrade_Should_Be_Refused_As_Irreversible_And_Change_Nothing()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        await SeedMarkedAndUnmarkedAccountAsync(fixture);
        await fixture.MigrateAsync(target);
        var transactionsBefore = await ScalarAsync(fixture, TransactionSnapshotSql);
        var accountsBefore = await ScalarAsync(fixture, AccountSnapshotSql);
        var marksBefore = await ScalarAsync(fixture, MarkSnapshotSql);
        var appliedBefore = await ReadAppliedAsync(fixture);

        // Act
        Func<Task> downgrade = () => fixture.MigrateAsync(fixture.MigrationId(PreviousMigrationSuffix));

        // Assert
        var failure = (await downgrade.Should().ThrowAsync<PostgresException>()).Which;
        failure.SqlState.Should().Be(PostgresErrorCodes.RaiseException);
        failure.MessageText.Should().Contain($"irreversible: {target}");
        (await ReadAppliedAsync(fixture)).Should().Equal(appliedBefore);
        (await ScalarAsync(fixture, TransactionSnapshotSql)).Should().Be(transactionsBefore);
        (await ScalarAsync(fixture, AccountSnapshotSql)).Should().Be(accountsBefore);
        (await ScalarAsync(fixture, MarkSnapshotSql)).Should().Be(marksBefore);
    }

    /// <summary>
    ///     (EN) After the move, the worker brings every owned account of both owners to UpToDate with hand calculated row
    ///     and account balances, unowned accounts stay as they were, and the runbook counts of the old columns equal those
    ///     of the new ones.<br />
    ///     (VI) Sau khi chuyển, worker đưa mọi account có owner của cả hai owner về UpToDate với số dư dòng và tài khoản
    ///     đúng như tính tay, account không có owner giữ nguyên, và các câu đếm của runbook trên cột cũ bằng trên cột mới.
    /// </summary>
    [Fact]
    public async Task Upgrade_Then_Worker_Should_Recalculate_Every_Owned_Account_And_Keep_The_Runbook_Counts()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();
        var main = await InsertAccountAsync(fixture, owner, initialBalance: 1_000_000m, currentBalance: 5m);
        var empty = await InsertAccountAsync(fixture, owner);
        var foreign = await InsertAccountAsync(fixture, otherOwner, initialBalance: 500m);
        var deleted = await InsertAccountAsync(fixture, owner, initialBalance: 10m, isDeleted: SoftDeletedMarker);
        var unowned = await InsertAccountAsync(fixture, null);
        var emptyOwner = await InsertAccountAsync(fixture, Guid.Empty);
        var day1 = new DateTime(2026, 3, 1, 9, 0, 0);
        var day2 = new DateTime(2026, 3, 10, 9, 0, 0);
        await InsertTransactionAsync(fixture, RowId(1), owner, main, new(999m, null, null, 998m), day1,
            revenue: 500_000m, spent: 0m);
        await InsertTransactionAsync(fixture, RowId(2), owner, main, new(997m, null, null, null), day2,
            spent: 200_000m, no: 2);
        // Written by the previous release: no balance yet, and before row 2 by its No.
        await InsertTransactionAsync(fixture, RowId(3), owner, main, new(null, null, null, null), day2,
            revenue: 7m, spent: 0m, no: 1);
        await InsertTransactionAsync(fixture, RowId(4), owner, main, new(996m, null, null, 995m), day1,
            spent: 1m, isDeleted: SoftDeletedMarker);
        await InsertTransactionAsync(fixture, RowId(5), otherOwner, foreign, new(994m, null, null, null), day1,
            revenue: 25m, spent: 0m);
        await InsertTransactionAsync(fixture, RowId(6), owner, deleted, new(993m, null, null, 992m), day1, spent: 3m);
        await InsertTransactionAsync(fixture, RowId(7), null, unowned, new(991m, null, null, 990m), day1);
        await InsertTransactionAsync(fixture, RowId(8), Guid.Empty, emptyOwner, new(989m, null, null, 988m), day1);
        await InsertMarkAsync(fixture, foreign, otherOwner, BalanceRecalculationStatus.Error, day2, DateTime.UtcNow, 6);
        var oldCounts = await ScalarAsync(fixture, OldCountsSql);
        oldCounts.Should().Be("8|7|6959.00|5|4963.00", "the seed holds these old balances");

        // Act
        await fixture.MigrateAsync();
        var newCounts = await ScalarAsync(fixture, NewCountsSql);
        await fixture.StartBalanceWorkerAsync();
        await WaitUntilEveryMarkIsUpToDateAsync(fixture);

        // Assert
        newCounts.Should().Be(oldCounts);
        (await ScalarAsync(fixture, NewCountsSql)).Should().Be(oldCounts, "the recalculation writes Balance only");
        Mark UpToDate(Guid userId) => new(userId, BalanceRecalculationStatus.UpToDate, null, 0);
        (await ReadMarksAsync(fixture)).Should().BeEquivalentTo(new Dictionary<Guid, Mark>
        {
            [main] = UpToDate(owner),
            [empty] = UpToDate(owner),
            [foreign] = UpToDate(otherOwner),
            [deleted] = UpToDate(owner)
        });
        (await ReadAmountsAsync(fixture)).ToDictionary(row => row.Key, row => row.Value.Balance)
            .Should().BeEquivalentTo(new Dictionary<Guid, decimal?>
            {
                [RowId(1)] = 1_500_000m,
                [RowId(2)] = 1_300_007m,
                [RowId(3)] = 1_500_007m,
                [RowId(4)] = null,
                [RowId(5)] = 525m,
                [RowId(6)] = 7m,
                [RowId(7)] = null,
                [RowId(8)] = null
            });
        var currentBalances = await fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters()
            .ToDictionaryAsync(account => account.Id, account => account.CurrentBalance));
        currentBalances.Should().BeEquivalentTo(new Dictionary<Guid, decimal>
        {
            [main] = 1_300_007m,
            [empty] = 100m,
            [foreign] = 525m,
            [deleted] = 7m,
            [unowned] = 250m,
            [emptyOwner] = 250m
        });
    }

    /// <summary>
    ///     (EN) `appsettings.json` turns the balance recalculation on and a Testing host has it off through
    ///     `appsettings.Testing.json`.<br />
    ///     (VI) `appsettings.json` bật việc tính lại số dư và host Testing tắt nó qua `appsettings.Testing.json`.
    /// </summary>
    [Fact]
    public async Task BalanceRecalculation_Should_Be_On_By_Default_And_Off_Under_Testing()
    {
        // Arrange
        await using var testingHost = new LogPrivacyHost();
        var contentRoot = testingHost.Services.GetRequiredService<IHostEnvironment>().ContentRootPath;

        // Act
        var shipped = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(contentRoot, "appsettings.json"), optional: false)
            .Build();
        var testing = testingHost.Services.GetRequiredService<IOptions<BalanceRecalculationSettings>>().Value;

        // Assert
        shipped[$"{BalanceRecalculationSettings.SectionName}:{nameof(BalanceRecalculationSettings.Enabled)}"]
            .Should().BeEquivalentTo(bool.TrueString);
        testing.Enabled.Should().BeFalse();
    }

    // Old balances on an account with a mark that is retrying and on one without a mark.
    private static async Task SeedMarkedAndUnmarkedAccountAsync(Thm3PostgresFixture fixture)
    {
        var owner = Guid.NewGuid();
        var marked = await InsertAccountAsync(fixture, owner);
        var unmarked = await InsertAccountAsync(fixture, owner);
        await InsertTransactionAsync(fixture, RowId(1), owner, marked, new(955000.55m, null, null, 955100.25m));
        await InsertTransactionAsync(fixture, RowId(2), owner, unmarked, new(-10.25m, null, null, null),
            isDeleted: SoftDeletedMarker);
        await InsertMarkAsync(fixture, marked, owner, BalanceRecalculationStatus.Pending, new(2026, 3, 5),
            DateTime.UtcNow, 2);
    }

    private static async Task SetDatabaseTimeZoneAsync(Thm3PostgresFixture fixture, string timeZone)
    {
        var database = new NpgsqlConnectionStringBuilder(fixture.ConnectionString).Database;
        await fixture.ExecuteSqlAsync($"ALTER DATABASE \"{database}\" SET timezone TO '{timeZone}'");
        // The setting reaches new sessions only, so the pooled ones are dropped.
        await using var pool = new NpgsqlConnection(fixture.ConnectionString);
        NpgsqlConnection.ClearPool(pool);
        (await ScalarAsync(fixture, "SELECT current_setting('TimeZone')")).Should().Be(timeZone);
    }

    private static async Task<Guid> InsertAccountAsync(Thm3PostgresFixture fixture, Guid? owner,
        decimal initialBalance = 100m, decimal currentBalance = 250m, string? isDeleted = null)
    {
        var id = Guid.NewGuid();
        await fixture.ExecuteSqlAsync(
            "INSERT INTO accounts (id, user_id, name, type, currency, initial_balance, current_balance, is_active, " +
            "is_deleted) VALUES (@id, @owner, 'Balance account', 0, 'VND', @initial, @current, true, @deleted)",
            Param("id", NpgsqlDbType.Uuid, id), Param("owner", NpgsqlDbType.Uuid, owner),
            Param("initial", NpgsqlDbType.Numeric, initialBalance),
            Param("current", NpgsqlDbType.Numeric, currentBalance), Param("deleted", NpgsqlDbType.Text, isDeleted));
        return id;
    }

    private static Task<int> InsertTransactionAsync(Thm3PostgresFixture fixture, Guid id, Guid? owner, Guid accountId,
        Amounts amounts, DateTime? transactionDate = null, decimal revenue = 0m, decimal spent = 10m, double no = 1,
        string? isDeleted = null) =>
        fixture.ExecuteSqlAsync(
            "INSERT INTO transactions (id, user_id, account_id, transaction_date, no, is_deleted, revenue_amount, " +
            "spent_amount, balance, balance_manual, balance_bank, balance_compare, category_type, sync_misa, " +
            "sync_sms, vn) VALUES (@id, @owner, @account, @date, @no, @deleted, @revenue, @spent, @balance, @manual, " +
            "@bank, @compare, 0, false, false, false)",
            Param("id", NpgsqlDbType.Uuid, id), Param("owner", NpgsqlDbType.Uuid, owner),
            Param("account", NpgsqlDbType.Uuid, accountId),
            Param("date", NpgsqlDbType.Timestamp, transactionDate ?? new DateTime(2026, 3, 10, 1, 0, 0)),
            Param("no", NpgsqlDbType.Double, no), Param("deleted", NpgsqlDbType.Text, isDeleted),
            Param("revenue", NpgsqlDbType.Numeric, revenue), Param("spent", NpgsqlDbType.Numeric, spent),
            Param("balance", NpgsqlDbType.Numeric, amounts.Balance),
            Param("manual", NpgsqlDbType.Numeric, amounts.Manual), Param("bank", NpgsqlDbType.Numeric, amounts.Bank),
            Param("compare", NpgsqlDbType.Numeric, amounts.Compare));

    private static Task<int> InsertMarkAsync(Thm3PostgresFixture fixture, Guid accountId, Guid owner,
        BalanceRecalculationStatus status, DateTime recalculateFrom, DateTime dueAt, int failureCount) =>
        fixture.ExecuteSqlAsync(
            "INSERT INTO account_balance_states (id, account_id, user_id, status, recalculate_from, due_at, " +
            "failure_count) VALUES (@id, @account, @owner, @status, @from, @due, @failures)",
            Param("id", NpgsqlDbType.Uuid, Guid.NewGuid()), Param("account", NpgsqlDbType.Uuid, accountId),
            Param("owner", NpgsqlDbType.Uuid, owner), Param("status", NpgsqlDbType.Integer, (int)status),
            Param("from", NpgsqlDbType.Timestamp, recalculateFrom), Param("due", NpgsqlDbType.Timestamp, dueAt),
            Param("failures", NpgsqlDbType.Integer, failureCount));

    private static async Task<Dictionary<Guid, Amounts>> ReadAmountsAsync(Thm3PostgresFixture fixture)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT id, balance, balance_manual, balance_bank, balance_compare FROM transactions", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new Dictionary<Guid, Amounts>();
        while (await reader.ReadAsync())
            rows.Add(reader.GetGuid(0), new Amounts(Amount(1), Amount(2), Amount(3), Amount(4)));
        return rows;

        decimal? Amount(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDecimal(ordinal);
    }

    private static Task<Dictionary<Guid, Mark>> ReadMarksAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters().AsNoTracking()
            .ToDictionaryAsync(state => state.AccountId,
                state => new Mark(state.UserId, state.Status, state.RecalculateFrom, state.FailureCount)));

    private static Task<List<string>> ReadAppliedAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(async database => (await database.Database.GetAppliedMigrationsAsync()).ToList());

    private static async Task WaitUntilEveryMarkIsUpToDateAsync(Thm3PostgresFixture fixture)
    {
        var waited = Stopwatch.StartNew();
        while (await fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters()
                   .AnyAsync(state => state.Status != BalanceRecalculationStatus.UpToDate)))
        {
            waited.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), "the worker must finish every mark");
            await Task.Delay(100);
        }
    }

    private static async Task<string> ScalarAsync(Thm3PostgresFixture fixture, string sql)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static Guid RowId(int number) => new($"00000000-0000-0000-0000-{number:D12}");

    private static NpgsqlParameter Param(string name, NpgsqlDbType type, object? value) =>
        new(name, type) { Value = value ?? DBNull.Value };

    private sealed record Amounts(decimal? Balance, decimal? Manual, decimal? Bank, decimal? Compare);

    private sealed record Mark(Guid? UserId, BalanceRecalculationStatus Status, DateTime? RecalculateFrom,
        int FailureCount);
}
