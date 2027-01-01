using System.Text.RegularExpressions;
using CoreFinance.Api.BackgroundServices;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real PostgreSQL proof of the MoveAvailableLimits migration on data entered before the system computed the
///     available limit: each case builds its own database up to AddCreditLimit, seeds rows with raw SQL, then applies
///     the migration. Covers the move of the card numbers, the recalculation marks, the refusals, atomicity, the
///     refused Down, the recalculation that follows and the statements of the release runbook.<br />
///     (VI) Bằng chứng PostgreSQL thật cho migration MoveAvailableLimits trên dữ liệu nhập từ trước khi hệ thống tự
///     tính số khả dụng: mỗi case dựng database riêng tới AddCreditLimit, seed bằng SQL thô rồi áp migration. Phủ việc
///     chuyển số của thẻ, dấu tính lại, các lần từ chối, tính trọn gói, Down bị từ chối, lượt tính lại sau đó và các
///     câu lệnh của runbook phát hành.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class CreditLimitMovePostgresTests
{
    private const string PreviousMigrationSuffix = "_AddCreditLimit";
    private const string MigrationSuffix = "_MoveAvailableLimits";
    private const string SoftDeletedMarker = "20261229000000";
    private const string FailureMarker = "limit-move-test-failure-7b2a4f";

    // Whole rows with xmin, which changes with every UPDATE of a row, even one that writes equal values.
    private const string TransactionSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(t) || jsonb_build_object('xmin', t.xmin::text) ORDER BY t.id), " +
        "'[]')::text FROM transactions t";

    private const string AccountSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(a) || jsonb_build_object('xmin', a.xmin::text) ORDER BY a.id), " +
        "'[]')::text FROM accounts a";

    private const string MarkSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(s) || jsonb_build_object('xmin', s.xmin::text) ORDER BY s.id), " +
        "'[]')::text FROM account_balance_states s";

    // Credit card is account type 2. A transaction without account belongs to no card.
    private const string OtherTypeTransactionSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(t) || jsonb_build_object('xmin', t.xmin::text) ORDER BY t.id), " +
        "'[]')::text FROM transactions t LEFT JOIN accounts a ON a.id = t.account_id WHERE a.type IS DISTINCT FROM 2";

    private const string OtherTypeAccountSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(a) || jsonb_build_object('xmin', a.xmin::text) ORDER BY a.id), " +
        "'[]')::text FROM accounts a WHERE a.type <> 2";

    // Every column the move has no business with, AvailableLimitBank and AvailableLimitCompare included.
    private const string UntouchedTransactionColumnsSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(t) - 'available_limit' - 'available_limit_manual' ORDER BY t.id), " +
        "'[]')::text FROM transactions t";

    private const string UntouchedAccountColumnsSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(a) - 'credit_limit' - 'available_limit' ORDER BY a.id), '[]')::text " +
        "FROM accounts a";

    // SC-004: the number every card and card row must still hold, read before and after the move.
    private const string EnteredAccountLimitsSql =
        "SELECT jsonb_object_agg(id, coalesce(credit_limit, available_limit))::text FROM accounts WHERE type = 2";

    private const string KeptAccountLimitsSql =
        "SELECT jsonb_object_agg(id, credit_limit)::text FROM accounts WHERE type = 2";

    private const string EnteredTransactionLimitsSql =
        "SELECT jsonb_object_agg(t.id, coalesce(t.available_limit_manual, t.available_limit))::text " +
        "FROM transactions t JOIN accounts a ON a.id = t.account_id WHERE a.type = 2";

    private const string KeptTransactionLimitsSql =
        "SELECT jsonb_object_agg(t.id, t.available_limit_manual)::text " +
        "FROM transactions t JOIN accounts a ON a.id = t.account_id WHERE a.type = 2";

    // The release runbook. Every statement returns counts only, never an amount.
    private const string NegativeCardCountSql =
        "SELECT count(*)::text FROM accounts WHERE type = 2 AND available_limit < 0";

    private const string LockedCardRowCountSql =
        "SELECT count(*)::text FROM transactions t JOIN accounts a ON a.id = t.account_id " +
        "WHERE a.type = 2 AND t.is_balance_locked AND t.available_limit IS NOT NULL";

    private const string UnownedCardCountSql =
        "SELECT count(*)::text FROM accounts WHERE type = 2 " +
        "AND (user_id IS NULL OR user_id = '00000000-0000-0000-0000-000000000000')";

    // Cards with an old number, then rows of cards with an old number.
    private const string OldCountsSql =
        "SELECT concat_ws('|', (SELECT count(available_limit) FROM accounts WHERE type = 2), " +
        "(SELECT count(t.available_limit) FROM transactions t JOIN accounts a ON a.id = t.account_id " +
        "WHERE a.type = 2))";

    private const string NewCountsSql =
        "SELECT concat_ws('|', (SELECT count(credit_limit) FROM accounts WHERE type = 2), " +
        "(SELECT count(t.available_limit_manual) FROM transactions t JOIN accounts a ON a.id = t.account_id " +
        "WHERE a.type = 2))";

    private const string MissingLimitCountSql =
        "SELECT count(*)::text FROM accounts WHERE type = 2 AND user_id IS NOT NULL " +
        "AND user_id <> '00000000-0000-0000-0000-000000000000' AND credit_limit IS NOT NULL " +
        "AND available_limit IS NULL";

    private const string MarkCardsAgainSql =
        "UPDATE account_balance_states s SET status = 1, recalculate_from = NULL, " +
        "due_at = now() AT TIME ZONE 'UTC', failure_count = 0 FROM accounts a " +
        "WHERE a.id = s.account_id AND a.type = 2 " +
        "AND a.user_id IS NOT NULL AND a.user_id <> '00000000-0000-0000-0000-000000000000'";

    // ------------------------------------------------------------------ move

    /// <summary>
    ///     (EN) Each old `AvailableLimit` of a card goes to an empty `CreditLimit` and of a card transaction to an
    ///     empty `AvailableLimitManual`, a filled target is kept, and `AvailableLimit` ends empty. Decimals, zero,
    ///     negative row numbers, soft-deleted rows and cards and cards without owner are moved, no other column
    ///     changes, and every number the card held before is still readable.<br />
    ///     (VI) Mỗi `AvailableLimit` cũ của thẻ sang `CreditLimit` còn trống và của giao dịch thẻ sang
    ///     `AvailableLimitManual` còn trống, đích đã có số được giữ, còn `AvailableLimit` thành trống. Số lẻ, số 0, số
    ///     âm trên dòng, dòng và thẻ đã xóa mềm, thẻ không có owner đều được chuyển, không cột nào khác bị đổi, và mọi
    ///     số thẻ từng giữ vẫn đọc được.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Move_Each_Old_Limit_Of_A_Card_Into_Its_Empty_Target_And_Empty_AvailableLimit()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        var owner = Guid.NewGuid();
        var expectedAccounts = new Dictionary<Guid, AccountLimits>();

        async Task<Guid> SeedCardAsync(Guid? cardOwner, AccountLimits before, AccountLimits after,
            string? isDeleted = null)
        {
            var id = await InsertAccountAsync(fixture, cardOwner, available: before.Available,
                creditLimit: before.CreditLimit, isDeleted: isDeleted);
            expectedAccounts.Add(id, after);
            return id;
        }

        // Account numbers are CreditLimit, AvailableLimit.
        var card = await SeedCardAsync(owner, new(null, 50_000_000.75m), new(50_000_000.75m, null));
        await SeedCardAsync(owner, new(9_000m, 7_000m), new(9_000m, null));
        await SeedCardAsync(owner, new(null, 0m), new(0m, null));
        await SeedCardAsync(owner, new(null, null), new(null, null));
        await SeedCardAsync(owner, new(3_000m, null), new(3_000m, null));
        var deletedCard = await SeedCardAsync(owner, new(null, 123.45m), new(123.45m, null), SoftDeletedMarker);
        var unownedCard = await SeedCardAsync(null, new(null, 11m), new(11m, null));
        var emptyOwnerCard = await SeedCardAsync(Guid.Empty, new(null, 12m), new(12m, null));
        var expectedRows = new Dictionary<Guid, Limits>();

        async Task SeedRowAsync(int number, Limits before, Limits after, Guid? accountId = null,
            string? isDeleted = null)
        {
            var rowOwner = accountId == unownedCard ? (Guid?)null
                : accountId == emptyOwnerCard ? Guid.Empty
                : owner;
            await InsertTransactionAsync(fixture, RowId(number), rowOwner, accountId ?? card, before,
                isDeleted: isDeleted);
            expectedRows.Add(RowId(number), after);
        }

        // Row numbers are AvailableLimit, AvailableLimitManual, AvailableLimitBank, AvailableLimitCompare.
        await SeedRowAsync(1, new(955_000.55m, null, 955_100.25m, 955_200m),
            new(null, 955_000.55m, 955_100.25m, 955_200m));
        // An empty bank number stays empty next to a compare number.
        await SeedRowAsync(2, new(-200.25m, null, null, 77m), new(null, -200.25m, null, 77m));
        await SeedRowAsync(3, new(0m, null, null, null), new(null, 0m, null, null));
        await SeedRowAsync(4, new(null, null, null, null), new(null, null, null, null));
        await SeedRowAsync(5, new(null, 5.5m, null, null), new(null, 5.5m, null, null));
        // A target that already holds a value wins.
        await SeedRowAsync(6, new(11m, 13m, null, null), new(null, 13m, null, null));
        // The bank and compare numbers are no source of the move.
        await SeedRowAsync(7, new(null, null, 41m, 42m), new(null, null, 41m, 42m));
        await SeedRowAsync(8, new(51m, null, null, null), new(null, 51m, null, null), isDeleted: SoftDeletedMarker);
        await SeedRowAsync(9, new(61m, null, null, null), new(null, 61m, null, null), deletedCard);
        await SeedRowAsync(10, new(71m, null, null, null), new(null, 71m, null, null), unownedCard);
        await SeedRowAsync(11, new(81m, null, null, null), new(null, 81m, null, null), emptyOwnerCard);
        var transactionColumnsBefore = await ScalarAsync(fixture, UntouchedTransactionColumnsSql);
        var accountColumnsBefore = await ScalarAsync(fixture, UntouchedAccountColumnsSql);
        var enteredAccountLimits = await ScalarAsync(fixture, EnteredAccountLimitsSql);
        var enteredRowLimits = await ScalarAsync(fixture, EnteredTransactionLimitsSql);

        // Act
        await fixture.MigrateAsync(target);

        // Assert
        (await ReadAccountLimitsAsync(fixture)).Should().BeEquivalentTo(expectedAccounts);
        (await ReadLimitsAsync(fixture)).Should().BeEquivalentTo(expectedRows);
        (await ScalarAsync(fixture, KeptAccountLimitsSql)).Should().Be(enteredAccountLimits);
        (await ScalarAsync(fixture, KeptTransactionLimitsSql)).Should().Be(enteredRowLimits);
        (await ScalarAsync(fixture, UntouchedTransactionColumnsSql)).Should().Be(transactionColumnsBefore);
        (await ScalarAsync(fixture, UntouchedAccountColumnsSql)).Should().Be(accountColumnsBefore);
        (await ReadAppliedAsync(fixture)).Should().Contain(target);
    }

    /// <summary>
    ///     (EN) Accounts of every type other than credit card, soft-deleted and negative numbers included, their
    ///     transactions and a transaction without account are not written at all, and a locked wallet row with a number
    ///     does not stop the migration.<br />
    ///     (VI) Account mọi loại khác thẻ tín dụng, kể cả đã xóa mềm và có số âm, giao dịch của chúng và giao dịch
    ///     không có account không hề bị ghi, và dòng khóa của ví còn số không làm migration dừng.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Not_Write_Accounts_Or_Transactions_Of_Another_Type()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var owner = Guid.NewGuid();
        var number = 0;
        foreach (var type in Enum.GetValues<AccountType>().Where(type => type != AccountType.CreditCard))
        {
            var account = await InsertAccountAsync(fixture, owner, type, available: 500m);
            await InsertTransactionAsync(fixture, RowId(++number), owner, account, new(45m, null, null, null));
            var negative = await InsertAccountAsync(fixture, owner, type, available: -500m, creditLimit: 100m,
                isDeleted: SoftDeletedMarker);
            await InsertTransactionAsync(fixture, RowId(++number), owner, negative, new(-45m, 7m, null, null),
                isDeleted: SoftDeletedMarker);
        }

        await InsertTransactionAsync(fixture, RowId(++number), owner, null, new(46m, null, null, null));
        // A locked row of another type with a number is no reason to refuse the migration.
        var wallet = await InsertAccountAsync(fixture, owner, AccountType.Wallet, available: 500m);
        await InsertTransactionAsync(fixture, RowId(++number), owner, wallet, new(47m, null, null, null));
        await LockAsync(fixture, wallet, RowId(number));
        var accountsBefore = await ScalarAsync(fixture, OtherTypeAccountSnapshotSql);
        var transactionsBefore = await ScalarAsync(fixture, OtherTypeTransactionSnapshotSql);

        // Act
        await fixture.MigrateAsync(fixture.MigrationId(MigrationSuffix));

        // Assert
        (await ScalarAsync(fixture, OtherTypeAccountSnapshotSql)).Should().Be(accountsBefore);
        (await ScalarAsync(fixture, OtherTypeTransactionSnapshotSql)).Should().Be(transactionsBefore);
        (await ReadMarksAsync(fixture)).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ marks

    /// <summary>
    ///     (EN) Every owned card, soft-deleted and empty ones included, ends with one mark of its owner: Pending from
    ///     the first row, no failures and due one hour later in UTC, whatever mark it had and whatever the database
    ///     time zone is. Marks of cards without owner and of other accounts are not written, and they get no new
    ///     one.<br />
    ///     (VI) Mọi thẻ có owner, kể cả đã xóa mềm hoặc không có giao dịch, có đúng một dấu của owner đó: Pending từ
    ///     dòng đầu, chưa lỗi lần nào và đến hạn sau một giờ theo UTC, dù trước đó mang dấu nào và database đặt múi giờ
    ///     nào. Dấu của thẻ không có owner và của account khác không bị ghi, và chúng không được thêm dấu mới.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Mark_Every_Owned_Card_Pending_One_Hour_Later()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        // The mark is read as UTC, so a local time of a server east of UTC would delay the recalculation by hours.
        await SetDatabaseTimeZoneAsync(fixture, "Asia/Ho_Chi_Minh");
        var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();
        var unmarked = await InsertAccountAsync(fixture, owner, available: 100m);
        var retrying = await InsertAccountAsync(fixture, owner, available: 100m);
        var stopped = await InsertAccountAsync(fixture, owner);
        var upToDate = await InsertAccountAsync(fixture, owner, creditLimit: 100m);
        var deleted = await InsertAccountAsync(fixture, owner, isDeleted: SoftDeletedMarker);
        var empty = await InsertAccountAsync(fixture, owner);
        var foreign = await InsertAccountAsync(fixture, otherOwner, available: 100m);
        await InsertAccountAsync(fixture, null, available: 100m);
        var emptyOwnerCard = await InsertAccountAsync(fixture, Guid.Empty, available: 100m);
        var wallet = await InsertAccountAsync(fixture, owner, AccountType.Wallet, available: 100m);
        await InsertAccountAsync(fixture, owner, AccountType.Bank, available: 100m);
        await InsertTransactionAsync(fixture, RowId(1), owner, unmarked, new(10m, null, null, null));
        var from = new DateTime(2026, 3, 5);
        var future = DateTime.UtcNow.AddDays(1);
        await InsertMarkAsync(fixture, retrying, owner, BalanceRecalculationStatus.Pending, from, future, 3);
        await InsertMarkAsync(fixture, stopped, owner, BalanceRecalculationStatus.Error, from, future, 6);
        await InsertMarkAsync(fixture, upToDate, owner, BalanceRecalculationStatus.UpToDate, from, future, 0);
        await InsertMarkAsync(fixture, wallet, owner, BalanceRecalculationStatus.Pending, from, future, 2);
        await InsertMarkAsync(fixture, emptyOwnerCard, Guid.Empty, BalanceRecalculationStatus.Error, from, future, 6);
        var keptMarksSql = "SELECT jsonb_agg(to_jsonb(s) || jsonb_build_object('xmin', s.xmin::text) " +
                           "ORDER BY s.id)::text FROM account_balance_states s " +
                           $"WHERE s.account_id IN ('{wallet}', '{emptyOwnerCard}')";
        var keptMarks = await ScalarAsync(fixture, keptMarksSql);

        // Act
        var before = DateTime.UtcNow;
        await fixture.MigrateAsync(target);
        var after = DateTime.UtcNow;

        // Assert
        Mark PendingFor(Guid userId) => new(userId, BalanceRecalculationStatus.Pending, null, 0);
        var marks = await ReadMarksAsync(fixture);
        marks.Keys.Should().BeEquivalentTo(
            [unmarked, retrying, stopped, upToDate, deleted, empty, foreign, wallet, emptyOwnerCard]);
        marks.Where(mark => mark.Key != wallet && mark.Key != emptyOwnerCard).Should().BeEquivalentTo(
            new Dictionary<Guid, Mark>
            {
                [unmarked] = PendingFor(owner),
                [retrying] = PendingFor(owner),
                [stopped] = PendingFor(owner),
                [upToDate] = PendingFor(owner),
                [deleted] = PendingFor(owner),
                [empty] = PendingFor(owner),
                [foreign] = PendingFor(otherOwner)
            });
        (await ScalarAsync(fixture, keptMarksSql)).Should().Be(keptMarks);
        var dueTimes = await fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters()
            .Where(state => state.AccountId != wallet && state.AccountId != emptyOwnerCard)
            .Select(state => state.DueAt).ToListAsync());
        dueTimes.Should().OnlyContain(dueAt =>
            dueAt >= before.AddMinutes(59) && dueAt <= after.AddMinutes(61));
    }

    /// <summary>
    ///     (EN) When writing the marks fails, the migration leaves every transaction, account and mark as it was and is
    ///     not recorded.<br />
    ///     (VI) Khi ghi dấu bị lỗi, migration để nguyên mọi giao dịch, account và dấu, và không được ghi nhận.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Change_Nothing_When_Marking_The_Cards_Fails()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        await SeedMarkedCardAsync(fixture);
        await fixture.ExecuteSqlAsync($"""
            CREATE FUNCTION limit_move_test_fail() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                RAISE EXCEPTION '{FailureMarker}';
            END;
            $body$;
            CREATE TRIGGER limit_move_test_fail BEFORE INSERT OR UPDATE ON account_balance_states
                FOR EACH ROW EXECUTE FUNCTION limit_move_test_fail();
            """);
        var tablesBefore = await ReadTablesAsync(fixture);

        // Act
        Func<Task> upgrade = () => fixture.MigrateAsync(target);

        // Assert
        (await upgrade.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Be(FailureMarker);
        (await ReadTablesAsync(fixture)).Should().Be(tablesBefore);
        (await ReadAppliedAsync(fixture)).Should().NotContain(target);
    }

    // ------------------------------------------------------------------ running writes

    // Statements of a write of the previous release. The seed holds no number, so every number comes from the write.
    private const string CardWriteSql = "UPDATE accounts SET available_limit = 700; ";
    private const string RowWriteSql = "UPDATE transactions SET available_limit = 900; ";
    private const string ReadSql = "SELECT * FROM transactions; SELECT * FROM account_balance_states; ";

    private const string MarkWriteSql =
        "UPDATE account_balance_states SET status = 1, recalculate_from = '2026-03-05', " +
        "due_at = now() AT TIME ZONE 'UTC', failure_count = 3; ";

    // What the write has done when the migration starts, what it does while the migration waits, and the row number.
    public static TheoryData<string, string, decimal?> RunningWrites => new()
    {
        // A write that goes from the card to another locked table deadlocks by design, so this one stops at the card.
        { CardWriteSql, "SELECT 1", null },
        { RowWriteSql, MarkWriteSql + CardWriteSql, 900m },
        { MarkWriteSql, CardWriteSql, null },
        { ReadSql, MarkWriteSql + RowWriteSql + CardWriteSql, 900m }
    };

    /// <summary>
    ///     (EN) A write of the running previous release that has changed a card, a card row or a mark, or has read the
    ///     rows and marks, when the migration starts finishes first, without a deadlock, while the migration waits. The
    ///     numbers it wrote are moved and the mark it wrote is replaced.<br />
    ///     (VI) Thao tác ghi của bản trước đang chạy, đã đổi một thẻ, một dòng của thẻ hoặc một dấu, hoặc đã đọc dòng
    ///     và dấu khi migration bắt đầu, được hoàn tất trước mà không kẹt khóa, trong lúc migration chờ. Số nó ghi được
    ///     chuyển và dấu nó ghi bị thay.
    /// </summary>
    [Theory]
    [MemberData(nameof(RunningWrites))]
    public async Task Upgrade_Should_Wait_For_A_Running_Write_And_Move_What_It_Wrote(string beforeSql,
        string duringSql, decimal? expectedRowNumber)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        var owner = Guid.NewGuid();
        var card = await InsertAccountAsync(fixture, owner);
        await InsertTransactionAsync(fixture, RowId(1), owner, card, new(null, null, null, null));
        await InsertMarkAsync(fixture, card, owner, BalanceRecalculationStatus.UpToDate, new(2026, 3, 7),
            DateTime.UtcNow, 0);
        await using var writer = await fixture.OpenConnectionAsync();
        await using var write = await writer.BeginTransactionAsync();
        await using var before = new NpgsqlCommand(beforeSql, writer, write);
        await before.ExecuteNonQueryAsync();

        // Act
        var started = DateTime.UtcNow;
        var upgrade = fixture.MigrateAsync(target);
        // A wait for a row counts too: pg_locks names no database for it.
        while (!upgrade.IsCompleted && await ScalarAsync(fixture,
                   "SELECT count(*)::text FROM pg_stat_activity " +
                   "WHERE datname = current_database() AND wait_event_type = 'Lock'") == "0")
            await Task.Delay(50);
        var waited = !upgrade.IsCompleted;
        await using var during = new NpgsqlCommand(duringSql, writer, write);
        await during.ExecuteNonQueryAsync();
        await write.CommitAsync();
        await upgrade;

        // Assert
        waited.Should().BeTrue("the migration must not pass a write in progress");
        (await ReadAccountLimitsAsync(fixture))[card].Should().Be(new AccountLimits(700m, null));
        (await ReadLimitsAsync(fixture))[RowId(1)].Should().Be(new Limits(null, expectedRowNumber, null, null));
        (await ReadMarksAsync(fixture))[card].Should()
            .Be(new Mark(owner, BalanceRecalculationStatus.Pending, null, 0));
        (await fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters()
            .Select(state => state.DueAt).SingleAsync())).Should().BeAfter(started.AddMinutes(59));
    }

    // ------------------------------------------------------------------ refusals

    /// <summary>
    ///     (EN) Cards with a negative AvailableLimit, a soft-deleted one, one without owner and one whose CreditLimit
    ///     is already filled included, stop the migration: nothing changes, it is not recorded and the message holds
    ///     their number and no other digit. Negative numbers of rows and of other accounts are not counted, and the
    ///     refusal stays this one when a locked card row holds a number too. After the numbers are fixed and the row is
    ///     unlocked the migration runs.<br />
    ///     (VI) Thẻ có AvailableLimit âm, kể cả thẻ đã xóa mềm, thẻ không có owner và thẻ đã có CreditLimit, làm
    ///     migration dừng: không gì đổi, migration không được ghi nhận và thông báo chỉ có số lượng thẻ, không có chữ
    ///     số nào khác. Số âm của dòng và của account khác không bị đếm, và lời từ chối vẫn là lời này khi còn dòng khóa
    ///     của thẻ giữ số. Sửa số và mở khóa xong thì migration chạy.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Be_Refused_For_Cards_With_A_Negative_AvailableLimit_Until_They_Are_Fixed()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        var owner = Guid.NewGuid();
        var live = await InsertAccountAsync(fixture, owner, available: -0.01m);
        await InsertAccountAsync(fixture, owner, available: -7_654_321.89m, isDeleted: SoftDeletedMarker);
        await InsertAccountAsync(fixture, null, available: -5m);
        await InsertAccountAsync(fixture, owner, available: -6m, creditLimit: 100m);
        var valid = await InsertAccountAsync(fixture, owner, available: 500m);
        await InsertAccountAsync(fixture, owner, AccountType.Wallet, available: -500m);
        await InsertTransactionAsync(fixture, RowId(1), owner, live, new(-20m, null, null, null));
        await InsertTransactionAsync(fixture, RowId(2), owner, valid, new(30m, null, null, null));
        await InsertMarkAsync(fixture, valid, owner, BalanceRecalculationStatus.Pending, new(2026, 3, 5),
            DateTime.UtcNow, 2);
        // The negative cards are checked before the locked rows.
        await LockAsync(fixture, valid, RowId(2));
        var tablesBefore = await ReadTablesAsync(fixture);

        // Act
        Func<Task> upgrade = () => fixture.MigrateAsync(target);

        // Assert
        var failure = (await upgrade.Should().ThrowAsync<PostgresException>()).Which;
        failure.SqlState.Should().Be(PostgresErrorCodes.RaiseException);
        Regex.Matches(failure.MessageText, @"\d+").Select(match => match.Value).Should().Equal("4");
        (await ReadTablesAsync(fixture)).Should().Be(tablesBefore);
        (await ReadAppliedAsync(fixture)).Should().NotContain(target);

        // Act
        await fixture.ExecuteSqlAsync(
            "UPDATE accounts SET available_limit = 1000 WHERE type = 2 AND available_limit < 0");
        await UnlockAsync(fixture, valid);
        await fixture.MigrateAsync(target);

        // Assert
        (await ReadAppliedAsync(fixture)).Should().Contain(target);
        (await ReadAccountLimitsAsync(fixture))[live].Should().Be(new AccountLimits(1_000m, null));
        (await ReadLimitsAsync(fixture))[RowId(1)].Should().Be(new Limits(null, -20m, null, null));
    }

    /// <summary>
    ///     (EN) Locked card rows that hold an AvailableLimit, a manual number empty or filled, stop the migration with a
    ///     message that names the reason and their count, without an amount: nothing changes and it is not recorded. A
    ///     row that is not locked is not counted. After the unlock the migration runs.<br />
    ///     (VI) Dòng khóa của thẻ còn AvailableLimit, số tay trống hay đã có, làm migration dừng với thông báo nêu lý do
    ///     và số dòng, không có số tiền: không gì đổi và migration không được ghi nhận. Dòng không khóa không bị đếm.
    ///     Mở khóa xong thì migration chạy.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upgrade_Should_Be_Refused_For_A_Locked_Row_With_An_Old_Limit_Until_It_Is_Unlocked(
        bool hasManualNumber)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        var owner = Guid.NewGuid();
        var card = await InsertAccountAsync(fixture, owner, available: 5_000m);
        decimal? manual = hasManualNumber ? 7m : null;
        await InsertTransactionAsync(fixture, RowId(1), owner, card, new(100m, manual, null, null), Day(1));
        await InsertTransactionAsync(fixture, RowId(2), owner, card, new(200m, null, null, null), Day(2));
        await InsertTransactionAsync(fixture, RowId(3), owner, card, new(300m, null, null, null), Day(3));
        await LockAsync(fixture, card, RowId(1));
        await LockAsync(fixture, card, RowId(2));
        var tablesBefore = await ReadTablesAsync(fixture);

        // Act
        Func<Task> upgrade = () => fixture.MigrateAsync(target);

        // Assert
        var failure = (await upgrade.Should().ThrowAsync<PostgresException>()).Which;
        failure.SqlState.Should().Be(PostgresErrorCodes.RaiseException);
        failure.MessageText.Should().Be("locked credit card transactions with an old available_limit: 2");
        (await ReadTablesAsync(fixture)).Should().Be(tablesBefore);
        (await ReadAppliedAsync(fixture)).Should().NotContain(target);

        // Act
        await UnlockAsync(fixture, card);
        await fixture.MigrateAsync(target);

        // Assert
        (await ReadAppliedAsync(fixture)).Should().Contain(target);
        (await ReadAccountLimitsAsync(fixture))[card].Should().Be(new AccountLimits(5_000m, null));
        (await ReadLimitsAsync(fixture)).Should().BeEquivalentTo(new Dictionary<Guid, Limits>
        {
            [RowId(1)] = new(null, manual ?? 100m, null, null),
            [RowId(2)] = new(null, 200m, null, null),
            [RowId(3)] = new(null, 300m, null, null)
        });
    }

    /// <summary>
    ///     (EN) Rows without an old number, locked or not, are not written, so a locked row without one does not stop
    ///     the migration; the other rows and the locked card account are moved.<br />
    ///     (VI) Dòng không có số cũ, khóa hay không, không bị ghi, nên dòng khóa không có số cũ không làm migration
    ///     dừng; các dòng khác và account thẻ đang khóa vẫn được chuyển.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Pass_A_Locked_Row_Without_An_Old_Limit()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        var owner = Guid.NewGuid();
        var card = await InsertAccountAsync(fixture, owner, available: 500m);
        await InsertTransactionAsync(fixture, RowId(1), owner, card, new(null, 5m, 6m, null), Day(1));
        await InsertTransactionAsync(fixture, RowId(2), owner, card, new(null, null, null, null), Day(2));
        await InsertTransactionAsync(fixture, RowId(3), owner, card, new(30m, null, null, null), Day(3));
        await LockAsync(fixture, card, RowId(1));
        var unwrittenSql = "SELECT jsonb_agg(to_jsonb(t) || jsonb_build_object('xmin', t.xmin::text) " +
                           "ORDER BY t.id)::text FROM transactions t " +
                           $"WHERE t.id IN ('{RowId(1)}', '{RowId(2)}')";
        var unwritten = await ScalarAsync(fixture, unwrittenSql);

        // Act
        await fixture.MigrateAsync(target);

        // Assert
        (await ScalarAsync(fixture, unwrittenSql)).Should().Be(unwritten);
        (await ReadLimitsAsync(fixture))[RowId(3)].Should().Be(new Limits(null, 30m, null, null));
        (await ReadAccountLimitsAsync(fixture))[card].Should().Be(new AccountLimits(500m, null));
        (await ReadMarksAsync(fixture)).Should().ContainKey(card);
        (await ReadAppliedAsync(fixture)).Should().Contain(target);
    }

    // ------------------------------------------------------------------ down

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
        await SeedMarkedCardAsync(fixture);
        await fixture.MigrateAsync(target);
        var tablesBefore = await ReadTablesAsync(fixture);
        var appliedBefore = await ReadAppliedAsync(fixture);

        // Act
        Func<Task> downgrade = () => fixture.MigrateAsync(fixture.MigrationId(PreviousMigrationSuffix));

        // Assert
        var failure = (await downgrade.Should().ThrowAsync<PostgresException>()).Which;
        failure.SqlState.Should().Be(PostgresErrorCodes.RaiseException);
        failure.MessageText.Should().Contain($"irreversible: {target}");
        (await ReadAppliedAsync(fixture)).Should().Equal(appliedBefore);
        (await ReadTablesAsync(fixture)).Should().Be(tablesBefore);
    }

    // ------------------------------------------------------------------ recalculation and runbook

    /// <summary>
    ///     (EN) After the move the job leaves the marks alone for an hour, then gives every owned card of both owners
    ///     the hand calculated available limits; a card without an old number stays without one, cards without owner
    ///     are not calculated and the wallet keeps its numbers. The runbook counts before the move match those after
    ///     it.<br />
    ///     (VI) Sau khi chuyển, job để yên các dấu trong một giờ, rồi cho mọi thẻ có owner của cả hai owner số khả dụng
    ///     đúng như tính tay; thẻ không có số cũ vẫn trống, thẻ không có owner không được tính và ví giữ số của nó. Các
    ///     câu đếm của runbook trước khi chuyển khớp với sau khi chuyển.
    /// </summary>
    [Fact]
    public async Task Upgrade_Then_Job_Should_Compute_Every_Owned_Card_Once_The_Mark_Is_Due()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock,
            targetMigration: PreviousMigrationSuffix);
        var data = await SeedReleaseDataAsync(fixture);
        (await ScalarAsync(fixture, NegativeCardCountSql)).Should().Be("0");
        (await ScalarAsync(fixture, LockedCardRowCountSql)).Should().Be("0");
        (await ScalarAsync(fixture, UnownedCardCountSql)).Should().Be("2");
        var oldCounts = await ScalarAsync(fixture, OldCountsSql);
        oldCounts.Should().Be("5|6", "the seed holds these old numbers");

        // Act
        await fixture.MigrateAsync(fixture.MigrationId(MigrationSuffix));
        var newCounts = await ScalarAsync(fixture, NewCountsSql);
        SynchronizeWithNow(clock);
        clock.Advance(TimeSpan.FromMinutes(59));
        await RunJobOnceAsync(fixture);
        var marksBeforeDue = await ReadMarksAsync(fixture);
        var missingBeforeDue = await ScalarAsync(fixture, MissingLimitCountSql);
        clock.Advance(TimeSpan.FromMinutes(2));
        await RunJobOnceAsync(fixture);

        // Assert
        newCounts.Should().Be(oldCounts);
        marksBeforeDue.Should().HaveCount(4)
            .And.OnlyContain(mark => mark.Value.Status == BalanceRecalculationStatus.Pending);
        missingBeforeDue.Should().Be("3");
        (await ReadMarksAsync(fixture)).Should().HaveCount(4)
            .And.OnlyContain(mark => mark.Value.Status == BalanceRecalculationStatus.UpToDate);
        (await ReadAccountLimitsAsync(fixture)).Should().BeEquivalentTo(new Dictionary<Guid, AccountLimits>
        {
            [data.Card] = new(50_000_000m, 60_000_000m),
            [data.ForeignCard] = new(5_000_000.50m, 5_001_000.50m),
            [data.DeletedCard] = new(300m, 250m),
            [data.CardWithoutLimit] = new(null, null),
            [data.UnownedCard] = new(400m, null),
            [data.EmptyOwnerCard] = new(600m, null),
            [data.Wallet] = new(null, 123m)
        });
        (await ReadLimitsAsync(fixture)).Should().BeEquivalentTo(new Dictionary<Guid, Limits>
        {
            [RowId(1)] = new(47_500_000m, 49_500_000m, null, null),
            [RowId(2)] = new(57_500_000m, null, null, null),
            [RowId(3)] = new(60_000_000m, 1m, null, null),
            [RowId(4)] = new(250m, 999m, null, null),
            [RowId(5)] = new(null, 777m, null, null),
            [RowId(6)] = new(null, 5m, null, null),
            [RowId(7)] = new(null, 8m, null, null),
            [RowId(8)] = new(45m, null, null, null)
        });
        (await ScalarAsync(fixture, MissingLimitCountSql)).Should().Be("0");
        (await ScalarAsync(fixture, NewCountsSql)).Should().Be(oldCounts, "the job writes no input of the limits");
    }

    /// <summary>
    ///     (EN) The statement of the runbook marks every owned card again, not only the one the previous job left without
    ///     a limit, so the next run also corrects the empty and the wrong row of a card whose account holds a number;
    ///     marks of a wallet and of a card without owner are not written.<br />
    ///     (VI) Câu lệnh của runbook đánh dấu lại mọi thẻ có owner, không chỉ thẻ bị job của bản trước để trống số, nên
    ///     lượt tính sau sửa cả dòng trống và dòng sai của thẻ mà account đang có số; dấu của ví và của thẻ không có
    ///     owner không bị ghi.
    /// </summary>
    [Fact]
    public async Task Runbook_Should_Mark_Every_Owned_Card_Again_So_The_Job_Corrects_Every_Number()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock,
            targetMigration: PreviousMigrationSuffix);
        var data = await SeedReleaseDataAsync(fixture);
        var owner = Guid.NewGuid();
        var stale = await InsertAccountAsync(fixture, owner, available: 1_000_000m);
        await InsertTransactionAsync(fixture, RowId(9), owner, stale, new(null, null, null, null), Day(1),
            spent: 100m);
        await InsertTransactionAsync(fixture, RowId(10), owner, stale, new(null, null, null, null), Day(2),
            spent: 200m);
        await InsertMarkAsync(fixture, data.Wallet, owner, BalanceRecalculationStatus.UpToDate, new(2026, 3, 1),
            DateTime.UtcNow, 0);
        await InsertMarkAsync(fixture, data.EmptyOwnerCard, Guid.Empty, BalanceRecalculationStatus.UpToDate,
            new(2026, 3, 1), DateTime.UtcNow, 0);
        await fixture.MigrateAsync(fixture.MigrationId(MigrationSuffix));
        // The previous release knows no CreditLimit: it ends the mark and leaves AvailableLimit empty.
        await fixture.ExecuteSqlAsync("UPDATE account_balance_states SET status = 0 WHERE account_id = @account",
            Param("account", NpgsqlDbType.Uuid, data.Card));
        SynchronizeWithNow(clock);
        clock.Advance(TimeSpan.FromMinutes(61));
        await RunJobOnceAsync(fixture);
        // A card that holds its number while one row is wrong and one is empty, with nothing left to recalculate it.
        await fixture.ExecuteSqlAsync(
            "UPDATE transactions SET available_limit = CASE WHEN id = @wrong THEN 5 END WHERE account_id = @account",
            Param("wrong", NpgsqlDbType.Uuid, RowId(9)), Param("account", NpgsqlDbType.Uuid, stale));
        var missing = await ScalarAsync(fixture, MissingLimitCountSql);

        // Act
        var marked = await fixture.ExecuteSqlAsync(MarkCardsAgainSql);
        await RunJobOnceAsync(fixture);

        // Assert
        // The count of the runbook sees only the account that lost its number, not the stale rows.
        missing.Should().Be("1");
        // Card, ForeignCard, DeletedCard, CardWithoutLimit and the stale card.
        marked.Should().Be(5);
        (await ScalarAsync(fixture, MissingLimitCountSql)).Should().Be("0");
        var accounts = await ReadAccountLimitsAsync(fixture);
        accounts[data.Card].Should().Be(new AccountLimits(50_000_000m, 60_000_000m));
        accounts[data.ForeignCard].Should().Be(new AccountLimits(5_000_000.50m, 5_001_000.50m));
        accounts[data.DeletedCard].Should().Be(new AccountLimits(300m, 250m));
        accounts[data.CardWithoutLimit].Should().Be(new AccountLimits(null, null));
        accounts[stale].Should().Be(new AccountLimits(1_000_000m, 999_700m));
        var rows = await ReadLimitsAsync(fixture);
        rows.ToDictionary(row => row.Key, row => row.Value.Available).Should().BeEquivalentTo(
            new Dictionary<Guid, decimal?>
            {
                [RowId(1)] = 47_500_000m,
                [RowId(2)] = 57_500_000m,
                [RowId(3)] = 60_000_000m,
                [RowId(4)] = 250m,
                [RowId(5)] = null,
                [RowId(6)] = null,
                [RowId(7)] = null,
                [RowId(8)] = 45m,
                [RowId(9)] = 999_900m,
                [RowId(10)] = 999_700m
            });
    }

    // ------------------------------------------------------------------ seeds

    // One card with an old limit, a row with an old number and a mark that is retrying.
    private static async Task SeedMarkedCardAsync(Thm3PostgresFixture fixture)
    {
        var owner = Guid.NewGuid();
        var card = await InsertAccountAsync(fixture, owner, available: 955_000.55m);
        await InsertTransactionAsync(fixture, RowId(1), owner, card, new(-10.25m, null, null, null));
        await InsertMarkAsync(fixture, card, owner, BalanceRecalculationStatus.Pending, new(2026, 3, 5),
            DateTime.UtcNow, 2);
    }

    // The data of a release: rows 1 to 3 are the acceptance example of the spec, with the numbers a client had sent.
    private static async Task<ReleaseData> SeedReleaseDataAsync(Thm3PostgresFixture fixture)
    {
        var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();
        var data = new ReleaseData(
            await InsertAccountAsync(fixture, owner, available: 50_000_000m, initialBalance: -2_000_000m),
            await InsertAccountAsync(fixture, otherOwner, available: 5_000_000.50m, initialBalance: 1_000m),
            await InsertAccountAsync(fixture, owner, available: 300m, isDeleted: SoftDeletedMarker),
            await InsertAccountAsync(fixture, owner),
            await InsertAccountAsync(fixture, null, available: 400m),
            await InsertAccountAsync(fixture, Guid.Empty, available: 600m),
            await InsertAccountAsync(fixture, owner, AccountType.Wallet, available: 123m));
        await InsertTransactionAsync(fixture, RowId(1), owner, data.Card, new(49_500_000m, null, null, null), Day(1),
            spent: 500_000m);
        await InsertTransactionAsync(fixture, RowId(2), owner, data.Card, new(null, null, null, null), Day(2),
            increase: 10_000_000m);
        await InsertTransactionAsync(fixture, RowId(3), owner, data.Card, new(1m, null, null, null), Day(3),
            revenue: 2_500_000m);
        await InsertTransactionAsync(fixture, RowId(4), owner, data.DeletedCard, new(999m, null, null, null), Day(1),
            spent: 50m);
        await InsertTransactionAsync(fixture, RowId(5), owner, data.CardWithoutLimit, new(777m, null, null, null),
            Day(1), spent: 20m);
        await InsertTransactionAsync(fixture, RowId(6), null, data.UnownedCard, new(5m, null, null, null), Day(1),
            spent: 1m);
        await InsertTransactionAsync(fixture, RowId(7), Guid.Empty, data.EmptyOwnerCard, new(8m, null, null, null),
            Day(1), spent: 1m);
        await InsertTransactionAsync(fixture, RowId(8), owner, data.Wallet, new(45m, null, null, null), Day(1),
            spent: 2m);
        return data;
    }

    // ------------------------------------------------------------------ database

    // One pass of the recalculation job, without its polling loop.
    private static Task RunJobOnceAsync(Thm3PostgresFixture fixture) =>
        ActivatorUtilities.CreateInstance<BalanceRecalculationWorker>(fixture.Factory.Services)
            .RunOnceAsync(CancellationToken.None);

    // The marks of the migration are dated by the database, so the clock starts again from the current time.
    private static void SynchronizeWithNow(TestClock clock) =>
        clock.Advance(DateTime.UtcNow - clock.GetUtcNow().UtcDateTime);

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
        AccountType type = AccountType.CreditCard, decimal? available = null, decimal? creditLimit = null,
        decimal initialBalance = 0m, string? isDeleted = null)
    {
        var id = Guid.NewGuid();
        await fixture.ExecuteSqlAsync(
            "INSERT INTO accounts (id, user_id, name, type, currency, initial_balance, current_balance, " +
            "available_limit, credit_limit, is_active, is_deleted) VALUES (@id, @owner, 'Limit account', @type, " +
            "'VND', @initial, @initial, @available, @limit, true, @deleted)",
            Param("id", NpgsqlDbType.Uuid, id), Param("owner", NpgsqlDbType.Uuid, owner),
            Param("type", NpgsqlDbType.Integer, (int)type), Param("initial", NpgsqlDbType.Numeric, initialBalance),
            Param("available", NpgsqlDbType.Numeric, available), Param("limit", NpgsqlDbType.Numeric, creditLimit),
            Param("deleted", NpgsqlDbType.Text, isDeleted));
        return id;
    }

    private static Task<int> InsertTransactionAsync(Thm3PostgresFixture fixture, Guid id, Guid? owner,
        Guid? accountId, Limits limits, DateTime? transactionDate = null, decimal revenue = 0m, decimal spent = 0m,
        decimal? increase = null, string? isDeleted = null) =>
        fixture.ExecuteSqlAsync(
            "INSERT INTO transactions (id, user_id, account_id, transaction_date, no, is_deleted, revenue_amount, " +
            "spent_amount, increase_credit_limit, available_limit, available_limit_manual, available_limit_bank, " +
            "available_limit_compare, category_type, sync_misa, sync_sms, vn) VALUES (@id, @owner, @account, " +
            "@date, 1, @deleted, @revenue, @spent, @increase, @available, @manual, @bank, @compare, 0, false, " +
            "false, false)",
            Param("id", NpgsqlDbType.Uuid, id), Param("owner", NpgsqlDbType.Uuid, owner),
            Param("account", NpgsqlDbType.Uuid, accountId),
            Param("date", NpgsqlDbType.Timestamp, transactionDate ?? Day(10)),
            Param("deleted", NpgsqlDbType.Text, isDeleted), Param("revenue", NpgsqlDbType.Numeric, revenue),
            Param("spent", NpgsqlDbType.Numeric, spent), Param("increase", NpgsqlDbType.Numeric, increase),
            Param("available", NpgsqlDbType.Numeric, limits.Available),
            Param("manual", NpgsqlDbType.Numeric, limits.Manual), Param("bank", NpgsqlDbType.Numeric, limits.Bank),
            Param("compare", NpgsqlDbType.Numeric, limits.Compare));

    private static Task<int> InsertMarkAsync(Thm3PostgresFixture fixture, Guid accountId, Guid owner,
        BalanceRecalculationStatus status, DateTime recalculateFrom, DateTime dueAt, int failureCount) =>
        fixture.ExecuteSqlAsync(
            "INSERT INTO account_balance_states (id, account_id, user_id, status, recalculate_from, due_at, " +
            "failure_count) VALUES (@id, @account, @owner, @status, @from, @due, @failures)",
            Param("id", NpgsqlDbType.Uuid, Guid.NewGuid()), Param("account", NpgsqlDbType.Uuid, accountId),
            Param("owner", NpgsqlDbType.Uuid, owner), Param("status", NpgsqlDbType.Integer, (int)status),
            Param("from", NpgsqlDbType.Timestamp, recalculateFrom), Param("due", NpgsqlDbType.Timestamp, dueAt),
            Param("failures", NpgsqlDbType.Integer, failureCount));

    // The statements of the lock operation: only they may set the flag and the marker.
    private static Task<int> LockAsync(Thm3PostgresFixture fixture, Guid accountId, Guid transactionId) =>
        fixture.ExecuteSqlAsync("""
            SELECT set_config('corefinance.balance_lock', 'on', true);
            UPDATE transactions SET is_balance_locked = true WHERE id = @transaction;
            UPDATE accounts SET last_locked_transaction_id = @transaction WHERE id = @account;
            """, Param("account", NpgsqlDbType.Uuid, accountId),
            Param("transaction", NpgsqlDbType.Uuid, transactionId));

    private static Task<int> UnlockAsync(Thm3PostgresFixture fixture, Guid accountId) =>
        fixture.ExecuteSqlAsync("""
            SELECT set_config('corefinance.balance_lock', 'on', true);
            UPDATE accounts SET last_locked_transaction_id = NULL WHERE id = @account;
            UPDATE transactions SET is_balance_locked = false WHERE account_id = @account AND is_balance_locked;
            """, Param("account", NpgsqlDbType.Uuid, accountId));

    private static async Task<Dictionary<Guid, Limits>> ReadLimitsAsync(Thm3PostgresFixture fixture)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT id, available_limit, available_limit_manual, available_limit_bank, available_limit_compare " +
            "FROM transactions", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new Dictionary<Guid, Limits>();
        while (await reader.ReadAsync())
            rows.Add(reader.GetGuid(0), new Limits(Amount(1), Amount(2), Amount(3), Amount(4)));
        return rows;

        decimal? Amount(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDecimal(ordinal);
    }

    private static Task<Dictionary<Guid, AccountLimits>> ReadAccountLimitsAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters().AsNoTracking()
            .ToDictionaryAsync(account => account.Id,
                account => new AccountLimits(account.CreditLimit, account.AvailableLimit)));

    private static Task<Dictionary<Guid, Mark>> ReadMarksAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters().AsNoTracking()
            .ToDictionaryAsync(state => state.AccountId,
                state => new Mark(state.UserId, state.Status, state.RecalculateFrom, state.FailureCount)));

    private static Task<List<string>> ReadAppliedAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(async database => (await database.Database.GetAppliedMigrationsAsync()).ToList());

    // The three tables the migration could write, as one comparable text.
    private static async Task<string> ReadTablesAsync(Thm3PostgresFixture fixture) =>
        string.Join('\n', await ScalarAsync(fixture, TransactionSnapshotSql),
            await ScalarAsync(fixture, AccountSnapshotSql), await ScalarAsync(fixture, MarkSnapshotSql));

    private static async Task<string> ScalarAsync(Thm3PostgresFixture fixture, string sql)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static DateTime Day(int day) => new(2026, 3, day, 9, 0, 0);

    private static Guid RowId(int number) => new($"00000000-0000-0000-0000-{number:D12}");

    private static NpgsqlParameter Param(string name, NpgsqlDbType type, object? value) =>
        new(name, type) { Value = value ?? DBNull.Value };

    private sealed record Limits(decimal? Available, decimal? Manual, decimal? Bank, decimal? Compare);

    private sealed record AccountLimits(decimal? CreditLimit, decimal? Available);

    private sealed record Mark(Guid? UserId, BalanceRecalculationStatus Status, DateTime? RecalculateFrom,
        int FailureCount);

    private sealed record ReleaseData(Guid Card, Guid ForeignCard, Guid DeletedCard, Guid CardWithoutLimit,
        Guid UnownedCard, Guid EmptyOwnerCard, Guid Wallet);
}
