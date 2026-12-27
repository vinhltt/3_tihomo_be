using System.Globalization;
using CoreFinance.Application.Utilities;
using CoreFinance.Migrations;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real PostgreSQL proof of the AddAccountInitDate upgrade: each case takes its own database back to the previous
///     migration, seeds legacy rows with raw SQL, then applies the migration. Covers the backfill of `No` and
///     `InitDate`, unchanged rows and money, the abort on lost ownership, and the Down.<br />
///     (VI) Bằng chứng PostgreSQL thật cho bước nâng cấp AddAccountInitDate: mỗi case đưa database riêng về migration liền
///     trước, seed dữ liệu cũ bằng SQL thô rồi áp migration. Phủ việc điền `No` và `InitDate`, số dòng và số tiền không
///     đổi, dừng khi dữ liệu mất owner, và Down.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class InitDateBackfillPostgresTests
{
    private const string MigrationSuffix = "_AddAccountInitDate";
    private const string SoftDeletedMarker = "20261123000000";
    private const string SeededDescription = "Seeded legacy row";
    private const int DefectiveRowCount = 7;

    private const string TransactionSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(t) - 'no' ORDER BY t.id), '[]')::text FROM transactions t";

    private const string AccountSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(a) - 'init_date' ORDER BY a.id), '[]')::text FROM accounts a";

    private const string TotalsSql =
        "SELECT concat_ws('|', count(*), sum(revenue_amount), sum(spent_amount)) FROM transactions";

    private const string InitDateColumnSql =
        "SELECT coalesce(string_agg(data_type || ':' || is_nullable, ','), '') FROM information_schema.columns " +
        "WHERE table_schema = current_schema() AND table_name = 'accounts' AND column_name = 'init_date'";

    public enum OwnershipDefect
    {
        TransactionWithoutOwner,
        TransactionWithoutAccount,
        OwnerDiffersFromAccountOwner,
        AccountWithoutOwner
    }

    /// <summary>
    ///     (EN) A missing `No` becomes the floor of the largest `No` of the same account and UTC+7 date plus the position
    ///     by transaction time, creation time and id; existing values, including duplicates and fractions, are kept.<br />
    ///     (VI) `No` thiếu bằng phần nguyên dưới của `No` lớn nhất cùng account và ngày UTC+7 cộng thứ tự theo giờ giao dịch,
    ///     thời điểm tạo và id; giá trị đã có, kể cả trùng và số lẻ, được giữ nguyên.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Number_Missing_No_After_The_Largest_No_Of_The_Account_Business_Day()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var target = await DowngradeToPreviousAsync(fixture);
        var owner = Guid.NewGuid();
        var account = await InsertAccountAsync(fixture, owner);
        var otherAccount = await InsertAccountAsync(fixture, owner);
        var expected = new Dictionary<Guid, double?>();

        async Task SeedAsync(Guid accountId, int id, string transactionDate, double? no, double expectedNo,
            string createdAt = "2026-04-01T00:00:00")
        {
            await InsertTransactionAsync(fixture, RowId(id), owner, accountId, At(transactionDate), At(createdAt), no);
            expected.Add(RowId(id), expectedNo);
        }

        // UTC+7 date 2026-03-10: kept values 5.5, 3, 3; the missing rows continue from floor(5.5).
        await SeedAsync(account, 1, "2026-03-09T18:00:00", 5.5, 5.5);
        await SeedAsync(account, 2, "2026-03-10T03:00:00", 3, 3);
        await SeedAsync(account, 3, "2026-03-10T04:00:00", 3, 3);
        await SeedAsync(account, 12, "2026-03-10T02:00:00", null, 9, "2026-03-12T00:00:00");
        await SeedAsync(account, 11, "2026-03-10T02:00:00", null, 8, "2026-03-12T00:00:00");
        await SeedAsync(account, 13, "2026-03-10T02:00:00", null, 7, "2026-03-11T00:00:00");
        await SeedAsync(account, 14, "2026-03-09T17:00:00", null, 6, "2026-03-20T00:00:00");
        // UTC+7 date 2026-03-09, one second before the boundary.
        await SeedAsync(account, 21, "2026-03-09T16:59:59", 40, 40);
        await SeedAsync(account, 22, "2026-03-09T02:00:00", null, 41);
        // A date without any No starts at 1.
        await SeedAsync(account, 31, "2026-03-11T04:00:00", null, 2);
        await SeedAsync(account, 32, "2026-03-11T03:00:00", null, 1);
        // Another account on the same date has its own maximum.
        await SeedAsync(otherAccount, 41, "2026-03-10T01:00:00", 100, 100);
        await SeedAsync(otherAccount, 42, "2026-03-10T02:00:00", null, 101);

        // Act
        await fixture.MigrateAsync(target);

        // Assert
        (await ReadNumbersAsync(fixture)).Should().BeEquivalentTo(expected);
    }

    /// <summary>
    ///     (EN) Soft-deleted rows without `No` are numbered too, and the `No` of a soft-deleted row counts in the maximum
    ///     of its date.<br />
    ///     (VI) Dòng xóa mềm thiếu `No` cũng được đánh số, và `No` của dòng xóa mềm được tính vào giá trị lớn nhất của ngày.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Number_Soft_Deleted_Rows_And_Count_Their_No_In_The_Day_Maximum()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var target = await DowngradeToPreviousAsync(fixture);
        var owner = Guid.NewGuid();
        var account = await InsertAccountAsync(fixture, owner);
        await InsertTransactionAsync(fixture, RowId(1), owner, account, At("2026-03-10T01:00:00"), null, 8,
            SoftDeletedMarker);
        await InsertTransactionAsync(fixture, RowId(2), owner, account, At("2026-03-10T02:00:00"), null, null,
            SoftDeletedMarker);
        await InsertTransactionAsync(fixture, RowId(3), owner, account, At("2026-03-10T03:00:00"));

        // Act
        await fixture.MigrateAsync(target);

        // Assert
        (await ReadNumbersAsync(fixture)).Should().BeEquivalentTo(new Dictionary<Guid, double?>
        {
            [RowId(1)] = 8,
            [RowId(2)] = 9,
            [RowId(3)] = 10
        });
    }

    /// <summary>
    ///     (EN) `InitDate` is the earlier of the first live transaction and `CreatedAt`, both as UTC+7 dates; soft-deleted
    ///     transactions are ignored, and whichever value exists is used when the other is missing.<br />
    ///     (VI) `InitDate` là ngày sớm hơn giữa giao dịch chưa xóa đầu tiên và `CreatedAt`, cùng tính theo ngày UTC+7; giao
    ///     dịch xóa mềm bị bỏ qua, và khi thiếu một giá trị thì dùng giá trị còn lại.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Set_InitDate_To_The_Earlier_Of_First_Live_Transaction_And_CreatedAt()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var target = await DowngradeToPreviousAsync(fixture);
        var owner = Guid.NewGuid();
        var transactionFirst = await InsertAccountAsync(fixture, owner, At("2026-02-01T00:00:00"));
        var createdFirst = await InsertAccountAsync(fixture, owner, At("2025-12-31T17:00:00"));
        var deletedEarlier = await InsertAccountAsync(fixture, owner, At("2026-05-01T00:00:00"));
        var withoutCreatedAt = await InsertAccountAsync(fixture, owner);
        var emptyAfterBoundary = await InsertAccountAsync(fixture, owner, At("2026-06-30T17:00:00"));
        var emptyBeforeBoundary = await InsertAccountAsync(fixture, owner, At("2026-08-01T16:59:59"));
        await InsertTransactionAsync(fixture, RowId(1), owner, transactionFirst, At("2026-01-20T00:00:00"));
        await InsertTransactionAsync(fixture, RowId(2), owner, transactionFirst, At("2026-01-04T18:00:00"));
        await InsertTransactionAsync(fixture, RowId(3), owner, createdFirst, At("2026-03-01T00:00:00"));
        await InsertTransactionAsync(fixture, RowId(4), owner, deletedEarlier, At("2025-01-01T00:00:00"),
            isDeleted: SoftDeletedMarker);
        await InsertTransactionAsync(fixture, RowId(5), owner, deletedEarlier, At("2026-04-10T00:00:00"));
        await InsertTransactionAsync(fixture, RowId(6), owner, withoutCreatedAt, At("2026-09-14T23:30:00"));

        // Act
        await fixture.MigrateAsync(target);

        // Assert
        (await ReadInitDatesAsync(fixture)).Should().BeEquivalentTo(new Dictionary<Guid, DateOnly?>
        {
            [transactionFirst] = new DateOnly(2026, 1, 5),
            [createdFirst] = new DateOnly(2026, 1, 1),
            [deletedEarlier] = new DateOnly(2026, 4, 10),
            [withoutCreatedAt] = new DateOnly(2026, 9, 15),
            [emptyAfterBoundary] = new DateOnly(2026, 7, 1),
            [emptyBeforeBoundary] = new DateOnly(2026, 8, 1)
        });
    }

    /// <summary>
    ///     (EN) An account without `CreatedAt` and without a live transaction, whether empty or holding only soft-deleted
    ///     rows, gets the UTC+7 date of the upgrade.<br />
    ///     (VI) Account không có `CreatedAt` và không có giao dịch chưa xóa, dù rỗng hay chỉ còn dòng xóa mềm, nhận ngày
    ///     nâng cấp theo UTC+7.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Use_The_Upgrade_Date_When_Account_Has_No_CreatedAt_And_No_Live_Transaction()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var target = await DowngradeToPreviousAsync(fixture);
        var owner = Guid.NewGuid();
        var empty = await InsertAccountAsync(fixture, owner);
        var onlyDeleted = await InsertAccountAsync(fixture, owner);
        await InsertTransactionAsync(fixture, RowId(1), owner, onlyDeleted, At("2025-01-01T00:00:00"),
            isDeleted: SoftDeletedMarker);
        var calendar = new BusinessCalendar(TimeProvider.System);
        var before = DateOnly.FromDateTime(calendar.Today);

        // Act
        await fixture.MigrateAsync(target);
        var after = DateOnly.FromDateTime(calendar.Today);

        // Assert
        var initDates = await ReadInitDatesAsync(fixture);
        initDates[empty].Should().NotBeNull();
        initDates[empty]!.Value.Should().BeOneOf(before, after);
        initDates[onlyDeleted].Should().NotBeNull();
        initDates[onlyDeleted]!.Value.Should().BeOneOf(before, after);
    }

    /// <summary>
    ///     (EN) The upgrade keeps the transaction count and both money sums, and changes no column of transactions other
    ///     than `no` and no column of accounts other than `init_date`.<br />
    ///     (VI) Nâng cấp giữ nguyên số giao dịch và hai tổng tiền, không đổi cột nào của giao dịch ngoài `no` và cột nào của
    ///     account ngoài `init_date`.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Keep_Row_Counts_Money_Sums_And_Every_Other_Column()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var target = await DowngradeToPreviousAsync(fixture);
        await SeedMixedLegacyDataAsync(fixture, Guid.NewGuid());
        var totalsBefore = await ScalarAsync(fixture, TotalsSql);
        var transactionsBefore = await ScalarAsync(fixture, TransactionSnapshotSql);
        var accountsBefore = await ScalarAsync(fixture, AccountSnapshotSql);

        // Act
        await fixture.MigrateAsync(target);

        // Assert
        totalsBefore.Should().Be("4|7.00|31.00", "the seed holds four transactions with distinct amounts");
        (await ScalarAsync(fixture, TotalsSql)).Should().Be(totalsBefore);
        (await ScalarAsync(fixture, TransactionSnapshotSql)).Should().Be(transactionsBefore);
        (await ScalarAsync(fixture, AccountSnapshotSql)).Should().Be(accountsBefore);
    }

    /// <summary>
    ///     (EN) `init_date` is a nullable date, so an insert that does not name it, as the previous API does, still
    ///     succeeds.<br />
    ///     (VI) `init_date` là cột date cho phép null, nên lệnh insert không nêu cột này, như API bản trước, vẫn thành công.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Add_A_Nullable_InitDate_So_The_Previous_Api_Can_Still_Insert_Accounts()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var target = await DowngradeToPreviousAsync(fixture);

        // Act
        await fixture.MigrateAsync(target);
        var account = await InsertAccountAsync(fixture, Guid.NewGuid());

        // Assert
        (await ScalarAsync(fixture, InitDateColumnSql)).Should().Be("date:YES");
        (await ReadInitDatesAsync(fixture))[account].Should().BeNull();
    }

    /// <summary>
    ///     (EN) Down drops `init_date` only; the backfilled `No` values stay.<br />
    ///     (VI) Down chỉ bỏ cột `init_date`; các giá trị `No` đã điền được giữ lại.
    /// </summary>
    [Fact]
    public async Task Downgrade_Should_Drop_InitDate_And_Keep_The_Backfilled_No()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var target = await DowngradeToPreviousAsync(fixture);
        var owner = Guid.NewGuid();
        var account = await InsertAccountAsync(fixture, owner);
        await InsertTransactionAsync(fixture, RowId(1), owner, account, At("2026-03-10T01:00:00"));
        await fixture.MigrateAsync(target);

        // Act
        await DowngradeToPreviousAsync(fixture);

        // Assert
        (await ScalarAsync(fixture, InitDateColumnSql)).Should().BeEmpty();
        (await ReadNumbersAsync(fixture)).Should().BeEquivalentTo(new Dictionary<Guid, double?> { [RowId(1)] = 1 });
    }

    /// <summary>
    ///     (EN) A live transaction without owner, without account, with an owner other than the account owner, or on an
    ///     account without owner stops the upgrade with an error that states the row count; the column is not added, the
    ///     migration is not recorded and no row changes.<br />
    ///     (VI) Giao dịch chưa xóa mất owner, mất account, owner khác chủ account, hoặc thuộc account không có owner làm
    ///     nâng cấp dừng với lỗi nêu số dòng; cột không được thêm, migration không được ghi nhận và không dòng nào đổi.
    /// </summary>
    [Theory]
    [InlineData(OwnershipDefect.TransactionWithoutOwner)]
    [InlineData(OwnershipDefect.TransactionWithoutAccount)]
    [InlineData(OwnershipDefect.OwnerDiffersFromAccountOwner)]
    [InlineData(OwnershipDefect.AccountWithoutOwner)]
    public async Task Upgrade_Should_Abort_And_Change_Nothing_When_Ownership_Is_Broken(OwnershipDefect defect)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var target = await DowngradeToPreviousAsync(fixture);
        var owner = Guid.NewGuid();
        await SeedMixedLegacyDataAsync(fixture, owner);
        for (var index = 0; index < DefectiveRowCount; index++)
            await InsertDefectiveTransactionAsync(fixture, Guid.NewGuid(), owner, defect);
        var transactionsBefore = await ScalarAsync(fixture, TransactionSnapshotSql);
        var numbersBefore = await ReadNumbersAsync(fixture);
        var accountsBefore = await ScalarAsync(fixture, AccountSnapshotSql);

        // Act
        Func<Task> upgrade = () => fixture.MigrateAsync(target);

        // Assert
        var failure = (await upgrade.Should().ThrowAsync<PostgresException>()).Which;
        failure.SqlState.Should().Be(PostgresErrorCodes.RaiseException);
        failure.MessageText.Should().MatchRegex($@"\b{DefectiveRowCount}\b");
        failure.MessageText.Should().NotContain(SeededDescription);
        (await ScalarAsync(fixture, InitDateColumnSql)).Should().BeEmpty();
        (await fixture.ReadAsync(database => database.Database.GetAppliedMigrationsAsync())).Should().NotContain(target);
        (await ScalarAsync(fixture, TransactionSnapshotSql)).Should().Be(transactionsBefore);
        (await ReadNumbersAsync(fixture)).Should().BeEquivalentTo(numbersBefore);
        (await ScalarAsync(fixture, AccountSnapshotSql)).Should().Be(accountsBefore);
    }

    /// <summary>
    ///     (EN) The same four ownership defects on a soft-deleted transaction do not stop the upgrade: the column is added,
    ///     the migration is recorded, the row gets a `No` and no other transaction column changes.<br />
    ///     (VI) Cùng bốn lỗi owner đó trên giao dịch đã xóa mềm không làm nâng cấp dừng: cột được thêm, migration được ghi
    ///     nhận, dòng đó được gán `No` và không cột nào khác của giao dịch bị đổi.
    /// </summary>
    [Theory]
    [InlineData(OwnershipDefect.TransactionWithoutOwner)]
    [InlineData(OwnershipDefect.TransactionWithoutAccount)]
    [InlineData(OwnershipDefect.OwnerDiffersFromAccountOwner)]
    [InlineData(OwnershipDefect.AccountWithoutOwner)]
    public async Task Upgrade_Should_Succeed_And_Number_The_Row_When_Broken_Ownership_Is_On_A_Soft_Deleted_Transaction(
        OwnershipDefect defect)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var target = await DowngradeToPreviousAsync(fixture);
        await InsertDefectiveTransactionAsync(fixture, RowId(1), Guid.NewGuid(), defect, SoftDeletedMarker);
        var transactionsBefore = await ScalarAsync(fixture, TransactionSnapshotSql);

        // Act
        await fixture.MigrateAsync(target);

        // Assert
        (await ScalarAsync(fixture, InitDateColumnSql)).Should().Be("date:YES");
        (await fixture.ReadAsync(database => database.Database.GetAppliedMigrationsAsync())).Should().Contain(target);
        (await ReadNumbersAsync(fixture)).Should().BeEquivalentTo(new Dictionary<Guid, double?> { [RowId(1)] = 1 });
        (await ScalarAsync(fixture, TransactionSnapshotSql)).Should().Be(transactionsBefore);
    }

    private static async Task<string> DowngradeToPreviousAsync(Thm3PostgresFixture fixture)
    {
        await using var context = new CoreFinanceDbContext(
            DesignTimeDbContextFactory.CreateOptions(fixture.ConnectionString), null!);
        var migrations = context.Database.GetMigrations().ToList();
        var target = migrations.Single(id => id.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        await fixture.MigrateAsync(migrations[migrations.IndexOf(target) - 1]);
        return target;
    }

    // Missing No, duplicate No, a soft-deleted row and an empty account.
    private static async Task SeedMixedLegacyDataAsync(Thm3PostgresFixture fixture, Guid owner)
    {
        var account = await InsertAccountAsync(fixture, owner, At("2026-01-01T00:00:00"));
        await InsertAccountAsync(fixture, owner);
        await InsertTransactionAsync(fixture, RowId(901), owner, account, At("2026-03-10T01:00:00"), revenue: 7m,
            spent: 0m);
        await InsertTransactionAsync(fixture, RowId(902), owner, account, At("2026-03-10T02:00:00"), no: 2,
            spent: 1m);
        await InsertTransactionAsync(fixture, RowId(903), owner, account, At("2026-03-10T03:00:00"), no: 2,
            spent: 10m);
        await InsertTransactionAsync(fixture, RowId(904), owner, account, At("2026-03-10T04:00:00"),
            isDeleted: SoftDeletedMarker, spent: 20m);
    }

    private static async Task InsertDefectiveTransactionAsync(Thm3PostgresFixture fixture, Guid id, Guid owner,
        OwnershipDefect defect, string? isDeleted = null)
    {
        // For a row without owner the account has none either, so the owner comparison alone cannot catch it.
        var accountOwner = defect is OwnershipDefect.TransactionWithoutOwner or OwnershipDefect.AccountWithoutOwner
            ? (Guid?)null
            : owner;
        var account = await InsertAccountAsync(fixture, accountOwner);
        Guid? transactionOwner = defect switch
        {
            OwnershipDefect.TransactionWithoutOwner => null,
            OwnershipDefect.OwnerDiffersFromAccountOwner => Guid.NewGuid(),
            _ => owner
        };
        Guid? transactionAccount = defect == OwnershipDefect.TransactionWithoutAccount ? null : account;
        await InsertTransactionAsync(fixture, id, transactionOwner, transactionAccount, At("2026-03-10T01:00:00"),
            isDeleted: isDeleted);
    }

    private static async Task<Guid> InsertAccountAsync(Thm3PostgresFixture fixture, Guid? owner,
        DateTime? createdAt = null)
    {
        var id = Guid.NewGuid();
        await fixture.ExecuteSqlAsync(
            "INSERT INTO accounts (id, user_id, name, type, currency, initial_balance, current_balance, is_active, " +
            "created_at) VALUES (@id, @owner, 'Legacy account', 0, 'VND', 100, 100, true, @created)",
            Param("id", NpgsqlDbType.Uuid, id), Param("owner", NpgsqlDbType.Uuid, owner),
            Param("created", NpgsqlDbType.Timestamp, createdAt));
        return id;
    }

    private static Task<int> InsertTransactionAsync(Thm3PostgresFixture fixture, Guid id, Guid? owner, Guid? accountId,
        DateTime transactionDate, DateTime? createdAt = null, double? no = null, string? isDeleted = null,
        decimal revenue = 0m, decimal spent = 10m) =>
        fixture.ExecuteSqlAsync(
            "INSERT INTO transactions (id, user_id, account_id, transaction_date, created_at, no, is_deleted, " +
            "revenue_amount, spent_amount, balance, category_type, sync_misa, sync_sms, vn, description) " +
            "VALUES (@id, @owner, @account, @date, @created, @no, @deleted, @revenue, @spent, 0, 0, false, false, " +
            "false, @description)",
            Param("id", NpgsqlDbType.Uuid, id), Param("owner", NpgsqlDbType.Uuid, owner),
            Param("account", NpgsqlDbType.Uuid, accountId),
            Param("date", NpgsqlDbType.Timestamp, transactionDate),
            Param("created", NpgsqlDbType.Timestamp, createdAt), Param("no", NpgsqlDbType.Double, no),
            Param("deleted", NpgsqlDbType.Text, isDeleted), Param("revenue", NpgsqlDbType.Numeric, revenue),
            Param("spent", NpgsqlDbType.Numeric, spent),
            Param("description", NpgsqlDbType.Text, SeededDescription));

    private static async Task<Dictionary<Guid, double?>> ReadNumbersAsync(Thm3PostgresFixture fixture)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT id, no FROM transactions", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var numbers = new Dictionary<Guid, double?>();
        while (await reader.ReadAsync())
            numbers.Add(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetDouble(1));
        return numbers;
    }

    private static Task<Dictionary<Guid, DateOnly?>> ReadInitDatesAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.Set<Account>().AsNoTracking()
            .Select(account => new { account.Id, account.InitDate })
            .ToDictionaryAsync(account => account.Id, account => (DateOnly?)account.InitDate));

    private static async Task<string> ScalarAsync(Thm3PostgresFixture fixture, string sql)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static Guid RowId(int number) => new($"00000000-0000-0000-0000-{number:D12}");

    private static DateTime At(string timestamp) => DateTime.Parse(timestamp, CultureInfo.InvariantCulture);

    private static NpgsqlParameter Param(string name, NpgsqlDbType type, object? value) =>
        new(name, type) { Value = value ?? DBNull.Value };
}
