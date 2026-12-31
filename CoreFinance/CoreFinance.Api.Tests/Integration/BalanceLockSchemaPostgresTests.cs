using System.Diagnostics;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.UnitOfWorks;
using CoreFinance.Migrations;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real PostgreSQL proof of the balance lock at the data layer: the schema of the AddBalanceLock migration, what
///     the triggers refuse for direct SQL and for the repositories, how the refusals are translated, and that the
///     recalculation leaves locked rows alone, and the limit columns and guards of AddCreditLimit. A lock or unlock is
///     played with raw SQL, marked by <c>corefinance.balance_lock</c>.<br />
///     (VI) Bằng chứng PostgreSQL thật cho khóa số dư ở lớp dữ liệu: schema của migration AddBalanceLock, những gì trigger
///     từ chối với SQL thẳng và với repository, cách lỗi được dịch, việc tính lại không đụng dòng khóa, và các cột hạn
///     mức cùng lớp chặn của AddCreditLimit. Thao tác khóa hoặc mở được giả lập bằng SQL thô, đánh dấu bằng
///     <c>corefinance.balance_lock</c>.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceLockSchemaPostgresTests
{
    private const string MigrationSuffix = "_AddBalanceLock";
    private const string LimitMigrationSuffix = "_AddCreditLimit";
    private const string RegionRefused = "BL001";
    private const string AccountRefused = "BL002";
    private const string TransactionLockedCode = "transaction_balance_locked";
    private const string AccountLockedCode = "account_has_locked_transactions";
    private const string MarkSql = "SELECT set_config('corefinance.balance_lock', 'on', true)";

    // The business date (UTC+7) of MarkerDate, one day after its stored date.
    private const string LockedThrough = "2026-03-10";

    private const string PositionUpToMarker =
        "(t.transaction_date, t.no IS NULL, coalesce(t.no, 0), t.id) <= " +
        "(SELECT m.transaction_date, m.no IS NULL, coalesce(m.no, 0), m.id FROM transactions m WHERE m.id = @marker)";

    private const string RowsSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(t) || jsonb_build_object('xmin', t.xmin::text) ORDER BY t.id), '[]')::text " +
        "FROM transactions t";

    private const string AccountsSnapshotSql =
        "SELECT coalesce(jsonb_agg(to_jsonb(a) || jsonb_build_object('xmin', a.xmin::text) ORDER BY a.id), '[]')::text " +
        "FROM accounts a";

    private const string SchemaSql = """
        SELECT jsonb_build_object(
          'columns', (SELECT jsonb_agg(jsonb_build_array(table_name, column_name, data_type, is_nullable, column_default)
                      ORDER BY table_name, column_name)
                      FROM information_schema.columns WHERE table_schema = current_schema()),
          'triggers', (SELECT jsonb_agg(pg_get_triggerdef(oid) ORDER BY pg_get_triggerdef(oid))
                       FROM pg_trigger WHERE NOT tgisinternal),
          'functions', (SELECT jsonb_agg(jsonb_build_array(proname, prosrc) ORDER BY proname, prosrc)
                        FROM pg_proc WHERE pronamespace = current_schema()::regnamespace),
          'indexes', (SELECT jsonb_agg(indexdef ORDER BY indexdef) FROM pg_indexes WHERE schemaname = current_schema()),
          'constraints', (SELECT jsonb_agg(jsonb_build_array(conname, pg_get_constraintdef(oid))
                          ORDER BY conname, pg_get_constraintdef(oid))
                          FROM pg_constraint WHERE connamespace = current_schema()::regnamespace))::text
        """;

    // The only columns a locked row may change; every other column, a future one included, is locked.
    private static readonly string[] EditableColumns =
        ["description", "debt_id", "debt_link_id", "debt_link_kind", "debt_link_permanent", "updated_at", "update_by"];

    private static readonly DateTime FirstDate = new(2026, 3, 1, 9, 0, 0);
    private static readonly DateTime MarkerDate = new(2026, 3, 9, 20, 0, 0);
    private static readonly DateTime LaterDate = new(2026, 3, 20, 9, 0, 0);

    // ------------------------------------------------------------------ schema

    /// <summary>
    ///     (EN) The lock flag is a required boolean that defaults to false, the marker of the account is a nullable uuid
    ///     without foreign key, and Version adds no physical column.<br />
    ///     (VI) Cờ khóa là boolean bắt buộc mặc định false, mốc của account là uuid cho phép null và không có khóa ngoại, và
    ///     Version không thêm cột vật lý.
    /// </summary>
    [Fact]
    public async Task Migration_Should_Add_The_Lock_Flag_And_The_Marker_Without_A_Foreign_Key()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();

        // Act
        var transactionColumns = await ReadColumnsAsync(fixture, "transactions");
        var accountColumns = await ReadColumnsAsync(fixture, "accounts");
        var foreignKeys = await ScalarAsync(fixture,
            "SELECT count(*)::text FROM pg_constraint c JOIN pg_attribute a " +
            "ON a.attrelid = c.conrelid AND a.attnum = ANY(c.conkey) WHERE c.contype = 'f' " +
            "AND c.conrelid = 'accounts'::regclass AND a.attname = 'last_locked_transaction_id'");

        // Assert
        transactionColumns.Should().ContainSingle(column => column.Name == "is_balance_locked")
            .Which.Should().Be(new ColumnInfo("is_balance_locked", "boolean", false, "false"));
        accountColumns.Should().ContainSingle(column => column.Name == "last_locked_transaction_id")
            .Which.Should().Be(new ColumnInfo("last_locked_transaction_id", "uuid", true, null));
        foreignKeys.Should().Be("0");
        transactionColumns.Select(column => column.Name).Should().NotContain(["version", "xmin"]);
    }

    /// <summary>
    ///     (EN) Down restores the schema of the previous migration, triggers and functions included, and keeps the data;
    ///     Up again adds them back with every row unlocked and no marker.<br />
    ///     (VI) Down trả schema về đúng migration trước, gồm cả trigger và hàm, và giữ dữ liệu; Up lại thêm chúng với mọi
    ///     dòng chưa khóa và không có mốc.
    /// </summary>
    [Fact]
    public async Task Migration_Should_Go_Down_To_The_Previous_Schema_And_Up_Again()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: MigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        var previous = PreviousMigrationId(fixture, target);
        await using var reference = await Thm3PostgresFixture.CreateAsync(targetMigration: previous);
        var previousSchema = await ScalarAsync(reference, SchemaSql);
        var lockedSchema = await ScalarAsync(fixture, SchemaSql);
        var ledger = await SeedLockedLedgerAsync(fixture);
        const string dataSql =
            "SELECT concat((SELECT jsonb_agg(to_jsonb(t) - 'is_balance_locked' ORDER BY t.id) FROM transactions t), " +
            "(SELECT jsonb_agg(to_jsonb(a) - 'last_locked_transaction_id' ORDER BY a.id) FROM accounts a))";
        var data = await ScalarAsync(fixture, dataSql);

        // Act
        await fixture.MigrateAsync(previous);
        var downSchema = await ScalarAsync(fixture, SchemaSql);
        var downData = await ScalarAsync(fixture, dataSql);
        await fixture.MigrateAsync(target);

        // Assert
        lockedSchema.Should().NotBe(previousSchema);
        downSchema.Should().Be(previousSchema);
        downData.Should().Be(data);
        (await ScalarAsync(fixture, SchemaSql)).Should().Be(lockedSchema);
        (await ScalarAsync(fixture, "SELECT count(*)::text FROM transactions WHERE is_balance_locked IS NOT FALSE"))
            .Should().Be("0");
        (await ScalarAsync(fixture,
                "SELECT count(*)::text FROM accounts WHERE last_locked_transaction_id IS NOT NULL"))
            .Should().Be("0");
        (await UpdateRowAsync(fixture, ledger.First, "spent_amount = spent_amount + 1")).Should().Be(1);
    }

    /// <summary>
    ///     (EN) The credit limit of the account and the typed and bank available limits of a transaction are nullable
    ///     numeric(18,2) without a default.<br />
    ///     (VI) Hạn mức tổng của account, hạn mức khả dụng nhập tay và của ngân hàng trên giao dịch là numeric(18,2) cho phép
    ///     null, không có giá trị mặc định.
    /// </summary>
    [Fact]
    public async Task Migration_Should_Add_The_Limit_Columns_As_Nullable_Money()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();

        // Act
        var columns = await ScalarAsync(fixture,
            "SELECT coalesce(string_agg(concat_ws(' ', table_name || '.' || column_name, data_type, numeric_precision, " +
            "numeric_scale, is_nullable, coalesce(column_default, '-')), ', ' ORDER BY table_name, column_name), '') " +
            "FROM information_schema.columns WHERE table_schema = current_schema() AND (table_name, column_name) IN " +
            "(('accounts', 'credit_limit'), ('transactions', 'available_limit_manual'), " +
            "('transactions', 'available_limit_bank'))");

        // Assert
        columns.Should().Be(
            "accounts.credit_limit numeric 18 2 YES -, " +
            "transactions.available_limit_bank numeric 18 2 YES -, " +
            "transactions.available_limit_manual numeric 18 2 YES -");
    }

    /// <summary>
    ///     (EN) On a database with a locked account, Down of AddCreditLimit restores the schema of the previous migration,
    ///     the account guard included, and keeps the other data; Up again adds the columns empty and guards the credit card
    ///     type again.<br />
    ///     (VI) Trên database có account đang khóa, Down của AddCreditLimit trả schema về đúng migration trước, gồm cả lớp
    ///     chặn của account, và giữ dữ liệu khác; Up lại thêm các cột trống và lại chặn đổi loại thẻ tín dụng.
    /// </summary>
    [Fact]
    public async Task CreditLimitMigration_Should_Go_Down_To_The_Previous_Guard_And_Up_Again()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: LimitMigrationSuffix);
        var target = fixture.MigrationId(LimitMigrationSuffix);
        var previous = PreviousMigrationId(fixture, target);
        await using var reference = await Thm3PostgresFixture.CreateAsync(targetMigration: previous);
        var previousSchema = await ScalarAsync(reference, SchemaSql);
        var limitSchema = await ScalarAsync(fixture, SchemaSql);
        var ledger = await SeedLedgerAsync(fixture);
        await UpdateRowAsync(fixture, ledger.First, "available_limit_manual = 1, available_limit_bank = 2");
        await UpdateAccountAsync(fixture, ledger.Account, "credit_limit = 3");
        await LockAsync(fixture, ledger.Account, ledger.Marker);
        const string dataSql =
            "SELECT concat((SELECT jsonb_agg(to_jsonb(t) - ARRAY['available_limit_manual', 'available_limit_bank'] " +
            "ORDER BY t.id) FROM transactions t), " +
            "(SELECT jsonb_agg(to_jsonb(a) - 'credit_limit' ORDER BY a.id) FROM accounts a))";
        var data = await ScalarAsync(fixture, dataSql);

        // Act
        await fixture.MigrateAsync(previous);
        var downSchema = await ScalarAsync(fixture, SchemaSql);
        var downData = await ScalarAsync(fixture, dataSql);
        await fixture.MigrateAsync(target);

        // Assert
        limitSchema.Should().NotBe(previousSchema);
        downSchema.Should().Be(previousSchema);
        downData.Should().Be(data);
        (await ScalarAsync(fixture, SchemaSql)).Should().Be(limitSchema);
        (await ScalarAsync(fixture,
                "SELECT concat((SELECT count(credit_limit) FROM accounts), ':', " +
                "(SELECT count(available_limit_manual) + count(available_limit_bank) FROM transactions))"))
            .Should().Be("0:0");
        (await RefusalAsync(() => UpdateAccountAsync(fixture, ledger.Account, "type = 2")))
            .Should().Be(AccountRefused);
    }

    // ------------------------------------------------------------------ locked rows

    /// <summary>
    ///     (EN) On a locked row, the marker included, changing or clearing any column outside the editable list, taken from
    ///     information_schema, is refused with BL001 and changes nothing.<br />
    ///     (VI) Trên dòng khóa, kể cả dòng mốc, đổi hay xóa trống bất kỳ cột nào ngoài danh sách được sửa, lấy từ
    ///     information_schema, đều bị từ chối với BL001 và không đổi gì.
    /// </summary>
    [Fact]
    public async Task Update_Should_Be_Refused_For_Every_Column_Outside_The_Editable_List()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        var otherAccount = await InsertAccountAsync(fixture, ledger.Owner);
        var columns = await ReadColumnsAsync(fixture, "transactions");
        columns.Select(column => column.Name).Should()
            .Contain(["is_balance_locked", "account_id", "transaction_date", "no", "balance", "note", "is_deleted"])
            .And.Contain(EditableColumns);
        // Every column holds a value before the lock, so clearing it is a change too.
        foreach (var id in new[] { ledger.First, ledger.Marker })
        foreach (var column in columns.Where(column => column.Name != "is_deleted"))
            await UpdateRowAsync(fixture, id,
                $"{Quoted(column)} = coalesce({Quoted(column)}, {FilledValue(column)})");
        await LockAsync(fixture, ledger.Account, ledger.Marker);
        var rows = await ScalarAsync(fixture, RowsSnapshotSql);
        var outcomes = new Dictionary<string, string?>();

        // Act
        // The id goes last: a wrongly accepted change of it would hide the row from the later statements.
        foreach (var (label, id) in new[] { ("first", ledger.First), ("marker", ledger.Marker) })
        foreach (var column in columns.Where(column => !EditableColumns.Contains(column.Name))
                     .OrderBy(column => column.Name == "id"))
        {
            var changed = column.Name == "account_id" ? $"'{otherAccount}'::uuid" : ChangedValue(column);
            outcomes[$"{label}: change {column.Name}"] = await RefusalAsync(() =>
                UpdateRowAsync(fixture, id, $"{Quoted(column)} = {changed}"));
            if (column.Nullable && column.Name != "is_deleted")
                outcomes[$"{label}: clear {column.Name}"] = await RefusalAsync(() =>
                    UpdateRowAsync(fixture, id, $"{Quoted(column)} = NULL"));
        }

        outcomes["editable together with locked"] = await RefusalAsync(() =>
            UpdateRowAsync(fixture, ledger.First, "description = 'Edited', spent_amount = spent_amount + 1"));

        // Assert
        outcomes.Should().BeEquivalentTo(outcomes.Keys.ToDictionary(key => key, _ => RegionRefused));
        (await ScalarAsync(fixture, RowsSnapshotSql)).Should().Be(rows);
    }

    /// <summary>
    ///     (EN) Every editable column of a locked row can be changed, and cleared when nullable, without a lock mark; the row
    ///     stays locked.<br />
    ///     (VI) Mọi cột được sửa của dòng khóa đều đổi được, và xóa trống được nếu cho phép null, không cần dấu khóa; dòng
    ///     vẫn khóa.
    /// </summary>
    [Fact]
    public async Task Update_Should_Be_Allowed_For_Every_Editable_Column_Of_A_Locked_Row()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        var columns = (await ReadColumnsAsync(fixture, "transactions"))
            .Where(column => EditableColumns.Contains(column.Name)).ToList();
        columns.Should().HaveCount(EditableColumns.Length);

        foreach (var column in columns)
        {
            // Act
            var changed = await ScalarAsync(fixture,
                $"UPDATE transactions SET {Quoted(column)} = {ChangedValue(column)} WHERE id = @id " +
                $"RETURNING concat({Quoted(column)})", Param("id", NpgsqlDbType.Uuid, ledger.First));
            var cleared = column.Nullable
                ? await UpdateRowAsync(fixture, ledger.First, $"{Quoted(column)} = NULL")
                : 1;

            // Assert
            changed.Should().NotBeNullOrEmpty(column.Name);
            cleared.Should().Be(1, column.Name);
        }

        (await IsLockedAsync(fixture, ledger.First)).Should().BeTrue();
    }

    /// <summary>
    ///     (EN) Writing back the stored values of every column of a locked row, or an empty string where null is stored and
    ///     the reverse, is not a change; an empty IsDeleted still counts as a delete and is refused.<br />
    ///     (VI) Ghi lại đúng giá trị đang lưu của mọi cột trên dòng khóa, hoặc chuỗi rỗng thay null và ngược lại, không phải
    ///     là sửa; IsDeleted rỗng vẫn là xóa và bị từ chối.
    /// </summary>
    [Fact]
    public async Task Update_Should_Treat_Equal_Values_And_Empty_Text_As_Unchanged()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        var columns = await ReadColumnsAsync(fixture, "transactions");
        var textColumns = columns.Where(column =>
            column.Type is "text" or "character varying" && column.Name != "is_deleted" &&
            !EditableColumns.Contains(column.Name)).ToList();
        textColumns.Select(column => column.Name).Should().Contain(["note", "group", "transaction_code"]);
        // First keeps null in every text column, Marker gets an empty string.
        await UpdateRowAsync(fixture, ledger.Marker,
            string.Join(", ", textColumns.Select(column => $"{Quoted(column)} = ''")));
        await LockAsync(fixture, ledger.Account, ledger.Marker);
        var sameValues = string.Join(", ", columns.Select(column => $"{Quoted(column)} = {Quoted(column)}"));
        var outcomes = new Dictionary<string, int>();

        // Act
        outcomes["same values"] = await UpdateRowAsync(fixture, ledger.First, sameValues);
        foreach (var column in textColumns)
        {
            outcomes[$"{column.Name}: null to empty"] =
                await UpdateRowAsync(fixture, ledger.First, $"{Quoted(column)} = ''");
            outcomes[$"{column.Name}: empty to null"] =
                await UpdateRowAsync(fixture, ledger.Marker, $"{Quoted(column)} = NULL");
        }

        var emptyDelete = await RefusalAsync(() => UpdateRowAsync(fixture, ledger.First, "is_deleted = ''"));

        // Assert
        outcomes.Values.Should().OnlyContain(affected => affected == 1);
        emptyDelete.Should().Be(RegionRefused);
    }

    /// <summary>
    ///     (EN) A column added after the triggers is locked without changing them, and stays writable on an unlocked row.<br />
    ///     (VI) Cột thêm sau trigger tự bị khóa mà không sửa trigger, và vẫn ghi được trên dòng chưa khóa.
    /// </summary>
    [Fact]
    public async Task Update_Should_Be_Refused_For_A_Column_Added_Later()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        await fixture.ExecuteSqlAsync("ALTER TABLE transactions ADD COLUMN future_column text");

        // Act
        var locked = await RefusalAsync(() => UpdateRowAsync(fixture, ledger.First, "future_column = 'value'"));
        var unlocked = await UpdateRowAsync(fixture, ledger.Later, "future_column = 'value'");

        // Assert
        locked.Should().Be(RegionRefused);
        unlocked.Should().Be(1);
    }

    /// <summary>
    ///     (EN) On a locked row, setting, changing or clearing the typed or the bank available limit is refused with BL001,
    ///     with or without the lock mark, and changes nothing; an unlocked row accepts both.<br />
    ///     (VI) Trên dòng khóa, nhập, đổi hoặc xóa hạn mức khả dụng nhập tay hay của ngân hàng đều bị từ chối với BL001, có
    ///     hay không có dấu khóa, và không đổi gì; dòng chưa khóa nhận cả hai.
    /// </summary>
    [Theory]
    [InlineData("available_limit_manual")]
    [InlineData("available_limit_bank")]
    public async Task Update_Should_Be_Refused_For_A_Limit_Column_Of_A_Locked_Row(string column)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        // First holds a value and Marker holds none, so a change, a clear and a first entry are all covered.
        await UpdateRowAsync(fixture, ledger.First, $"{column} = 47500000");
        await LockAsync(fixture, ledger.Account, ledger.Marker);
        var rows = await ScalarAsync(fixture, RowsSnapshotSql);
        var outcomes = new Dictionary<string, string?>();

        // Act
        outcomes["change"] = await RefusalWithMessageAsync(() =>
            UpdateRowAsync(fixture, ledger.First, $"{column} = 47450000"));
        outcomes["clear"] = await RefusalWithMessageAsync(() =>
            UpdateRowAsync(fixture, ledger.First, $"{column} = NULL"));
        outcomes["first entry"] = await RefusalWithMessageAsync(() =>
            UpdateRowAsync(fixture, ledger.Marker, $"{column} = 47500000"));
        outcomes["change with the lock mark"] = await RefusalWithMessageAsync(async () =>
        {
            await using var connection = await fixture.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await ExecuteAsync(connection, MarkSql);
            await ExecuteAsync(connection, $"UPDATE transactions SET {column} = 47450000 WHERE id = @id",
                Param("id", NpgsqlDbType.Uuid, ledger.First));
            await transaction.CommitAsync();
        });
        var unchanged = await ScalarAsync(fixture, RowsSnapshotSql);
        var unlocked = await UpdateRowAsync(fixture, ledger.Later, $"{column} = 47500000");

        // Assert
        outcomes.Should().BeEquivalentTo(
            outcomes.Keys.ToDictionary(key => key, _ => $"{RegionRefused}:{LockedThrough}"));
        unchanged.Should().Be(rows);
        unlocked.Should().Be(1);
    }

    // ------------------------------------------------------------------ rows entering or leaving the region

    /// <summary>
    ///     (EN) An insert or a move of an unlocked row is refused when its position, by date, then No with a missing No last,
    ///     then id, is before the marker, and allowed when it is after it, for a marker with and without No.<br />
    ///     (VI) Thêm hoặc dời dòng chưa khóa bị từ chối khi vị trí, theo ngày, rồi No với No trống xếp cuối, rồi id, đứng
    ///     trước mốc, và được khi đứng sau, với mốc có và không có No.
    /// </summary>
    [Theory]
    [InlineData(2d)]
    [InlineData(null)]
    public async Task InsertAndMove_Should_Be_Refused_Only_Before_The_Marker(double? markerNo)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture, markerNo,
            Guid.Parse("80000000-0000-0000-0000-000000000000"));
        var lower = Guid.Parse("7fffffff-0000-0000-0000-000000000000");
        var higher = Guid.Parse("80000000-0000-0000-0000-000000000001");
        var second = TimeSpan.FromSeconds(1);
        (string Case, DateTime Date, double? No, Guid Id, bool Refused)[] positions = markerNo is null
            ?
            [
                ("earlier date without No", MarkerDate - second, null, higher, true),
                ("later date with No", MarkerDate + second, 1, lower, false),
                ("same date with any No", MarkerDate, 99, higher, true),
                ("same date without No, lower id", MarkerDate, null, lower, true),
                ("same date without No, higher id", MarkerDate, null, higher, false)
            ]
            :
            [
                ("earlier date without No", MarkerDate - second, null, higher, true),
                ("earlier date with a higher No", MarkerDate - second, 99, higher, true),
                ("later date with a lower No", MarkerDate + second, 0, lower, false),
                ("same date, lower No", MarkerDate, 1.5, higher, true),
                ("same date, higher No", MarkerDate, 2.5, lower, false),
                ("same date without No", MarkerDate, null, lower, false),
                ("same date and No, lower id", MarkerDate, 2, lower, true),
                ("same date and No, higher id", MarkerDate, 2, higher, false)
            ];
        var expected = new Dictionary<string, string?>();
        var outcomes = new Dictionary<string, string?>();

        foreach (var position in positions)
        {
            expected[$"insert, {position.Case}"] = position.Refused ? RegionRefused : null;
            expected[$"move, {position.Case}"] = position.Refused ? RegionRefused : null;

            // Act
            outcomes[$"insert, {position.Case}"] = await RefusalAsync(() => InsertTransactionAsync(fixture,
                ledger.Owner, ledger.Account, position.Date, position.No, position.Id));
            await fixture.ExecuteSqlAsync("DELETE FROM transactions WHERE id = @id AND NOT is_balance_locked",
                Param("id", NpgsqlDbType.Uuid, position.Id));
            await InsertTransactionAsync(fixture, ledger.Owner, ledger.Account, LaterDate, id: position.Id);
            outcomes[$"move, {position.Case}"] = await RefusalAsync(() => UpdateRowAsync(fixture, position.Id,
                "transaction_date = @date, no = @no", Param("date", NpgsqlDbType.Timestamp, position.Date),
                Param("no", NpgsqlDbType.Double, position.No)));
            await fixture.ExecuteSqlAsync("DELETE FROM transactions WHERE id = @id",
                Param("id", NpgsqlDbType.Uuid, position.Id));
        }

        // Assert
        outcomes.Should().BeEquivalentTo(expected);
    }

    /// <summary>
    ///     (EN) Moving a row from another account or from none into the region, restoring a soft-deleted row inside it, and
    ///     soft or hard deleting a locked row are refused and change nothing.<br />
    ///     (VI) Dời dòng từ account khác hoặc không có account vào đoạn khóa, khôi phục dòng đã xóa mềm trong đoạn, và xóa
    ///     mềm hay xóa cứng dòng khóa đều bị từ chối và không đổi gì.
    /// </summary>
    [Fact]
    public async Task MoveRestoreAndDelete_Should_Be_Refused_For_The_Locked_Region()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        var deleted = await InsertTransactionAsync(fixture, ledger.Owner, ledger.Account, FirstDate.AddDays(1),
            isDeleted: "20260310000000");
        await LockAsync(fixture, ledger.Account, ledger.Marker);
        var other = await InsertAccountAsync(fixture, ledger.Owner);
        var elsewhere = await InsertTransactionAsync(fixture, ledger.Owner, other, FirstDate);
        var unassigned = await InsertTransactionAsync(fixture, ledger.Owner, null, FirstDate);
        var rows = await ScalarAsync(fixture, RowsSnapshotSql);
        var account = Param("account", NpgsqlDbType.Uuid, ledger.Account);
        var outcomes = new Dictionary<string, string?>();

        // Act
        outcomes["move from another account"] = await RefusalAsync(() =>
            UpdateRowAsync(fixture, elsewhere, "account_id = @account", account.Clone()));
        outcomes["move from no account"] = await RefusalAsync(() =>
            UpdateRowAsync(fixture, unassigned, "account_id = @account", account.Clone()));
        outcomes["restore"] = await RefusalAsync(() => UpdateRowAsync(fixture, deleted, "is_deleted = NULL"));
        outcomes["soft delete the first row"] = await RefusalAsync(() =>
            UpdateRowAsync(fixture, ledger.First, "is_deleted = '20261229000000'"));
        outcomes["soft delete the marker"] = await RefusalAsync(() =>
            UpdateRowAsync(fixture, ledger.Marker, "is_deleted = '20261229000000'"));
        foreach (var (label, id) in new[] { ("first row", ledger.First), ("marker", ledger.Marker) })
            outcomes[$"hard delete the {label}"] = await RefusalAsync(() => DeleteRowAsync(fixture, id));

        // Assert
        outcomes.Should().BeEquivalentTo(outcomes.Keys.ToDictionary(key => key, _ => RegionRefused));
        (await ScalarAsync(fixture, RowsSnapshotSql)).Should().Be(rows);
    }

    /// <summary>
    ///     (EN) Writes that leave the region alone succeed: rows after the marker, rows of an account without marker or
    ///     without account, and a soft-deleted row dated inside the region.<br />
    ///     (VI) Thao tác không đụng đoạn khóa vẫn được: dòng sau mốc, dòng của account không có mốc hoặc không có account, và
    ///     dòng đã xóa mềm có ngày trong đoạn khóa.
    /// </summary>
    [Fact]
    public async Task Write_Should_Be_Allowed_Outside_The_Locked_Region()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        var deleted = await InsertTransactionAsync(fixture, ledger.Owner, ledger.Account, FirstDate.AddDays(1),
            isDeleted: "20260310000000");
        var deletedLater = await InsertTransactionAsync(fixture, ledger.Owner, ledger.Account, LaterDate,
            isDeleted: "20260310000000");
        await LockAsync(fixture, ledger.Account, ledger.Marker);
        var other = await InsertAccountAsync(fixture, ledger.Owner);

        // Act
        var writes = new List<int>
        {
            await UpdateRowAsync(fixture, deleted, "spent_amount = spent_amount + 1"),
            await DeleteRowAsync(fixture, deleted),
            await UpdateRowAsync(fixture, deletedLater, "is_deleted = NULL"),
            await UpdateRowAsync(fixture, ledger.Later, "spent_amount = 5, transaction_date = transaction_date + " +
                                                        "interval '1 day'"),
            await UpdateRowAsync(fixture, ledger.Later, "is_deleted = '20261229000000'"),
            await DeleteRowAsync(fixture, ledger.Later)
        };
        foreach (var accountId in new Guid?[] { other, null })
        {
            var id = await InsertTransactionAsync(fixture, ledger.Owner, accountId, FirstDate);
            writes.Add(await UpdateRowAsync(fixture, id, "spent_amount = spent_amount + 1"));
            writes.Add(await DeleteRowAsync(fixture, id));
        }

        // Assert
        writes.Should().OnlyContain(affected => affected == 1);
    }

    // ------------------------------------------------------------------ flag, marker and mark

    /// <summary>
    ///     (EN) Without the lock mark, setting or clearing the flag, inserting an already locked row and changing the marker
    ///     are refused and change nothing.<br />
    ///     (VI) Không có dấu khóa thì bật, tắt cờ, thêm dòng đã khóa sẵn và đổi mốc đều bị từ chối và không đổi gì.
    /// </summary>
    [Fact]
    public async Task LockState_Should_Not_Change_Without_The_Lock_Mark()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        var other = await InsertAccountAsync(fixture, ledger.Owner);
        var elsewhere = await InsertTransactionAsync(fixture, ledger.Owner, other, FirstDate);
        var rows = await ScalarAsync(fixture, RowsSnapshotSql);
        var accounts = await ScalarAsync(fixture, AccountsSnapshotSql);
        var flags = new Dictionary<string, string?>();
        var markers = new Dictionary<string, string?>();

        // Act
        flags["unlock a locked row"] = await RefusalAsync(() =>
            UpdateRowAsync(fixture, ledger.First, "is_balance_locked = false"));
        flags["lock a row after the marker"] = await RefusalAsync(() =>
            UpdateRowAsync(fixture, ledger.Later, "is_balance_locked = true"));
        flags["lock a row of an account without marker"] = await RefusalAsync(() =>
            UpdateRowAsync(fixture, elsewhere, "is_balance_locked = true"));
        flags["insert a locked row"] = await RefusalAsync(() => fixture.ExecuteSqlAsync(
            "INSERT INTO transactions (id, user_id, account_id, transaction_date, revenue_amount, spent_amount, " +
            "category_type, sync_misa, sync_sms, vn, is_balance_locked) " +
            "VALUES (gen_random_uuid(), @owner, @account, @date, 0, 10, 0, false, false, false, true)",
            Param("owner", NpgsqlDbType.Uuid, ledger.Owner), Param("account", NpgsqlDbType.Uuid, other),
            Param("date", NpgsqlDbType.Timestamp, LaterDate)));
        markers["move the marker"] = await RefusalAsync(() => SetMarkerAsync(fixture, ledger.Account, ledger.Later));
        markers["clear the marker"] = await RefusalAsync(() => SetMarkerAsync(fixture, ledger.Account, null));
        markers["set a first marker"] = await RefusalAsync(() => SetMarkerAsync(fixture, other, elsewhere));

        // Assert
        flags.Values.Should().OnlyContain(state => state == RegionRefused);
        markers.Values.Should().OnlyContain(state => state == RegionRefused || state == AccountRefused);
        (await ScalarAsync(fixture, RowsSnapshotSql)).Should().Be(rows);
        (await ScalarAsync(fixture, AccountsSnapshotSql)).Should().Be(accounts);
    }

    /// <summary>
    ///     (EN) With the lock mark, changing an amount, soft or hard deleting a locked row and inserting into the region are
    ///     still refused.<br />
    ///     (VI) Có dấu khóa thì đổi số tiền, xóa mềm, xóa cứng dòng khóa và thêm vào đoạn khóa vẫn bị từ chối.
    /// </summary>
    [Fact]
    public async Task LockMark_Should_Not_Open_The_Locked_Region_To_Other_Writes()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        var rows = await ScalarAsync(fixture, RowsSnapshotSql);
        var outcomes = new Dictionary<string, string?>();

        // Act
        foreach (var (label, sql) in new[]
                 {
                     ("amount", "UPDATE transactions SET spent_amount = spent_amount + 1 WHERE id = @id"),
                     ("amount with unlock",
                         "UPDATE transactions SET is_balance_locked = false, spent_amount = 1 WHERE id = @id"),
                     ("soft delete", "UPDATE transactions SET is_deleted = '20261229000000' WHERE id = @id"),
                     ("hard delete", "DELETE FROM transactions WHERE id = @id"),
                     ("insert",
                         "INSERT INTO transactions (id, user_id, account_id, transaction_date, revenue_amount, " +
                         "spent_amount, category_type, sync_misa, sync_sms, vn) SELECT gen_random_uuid(), user_id, " +
                         "account_id, transaction_date, 0, 10, 0, false, false, false FROM transactions WHERE id = @id")
                 })
            outcomes[label] = await RefusalAsync(async () =>
            {
                await using var connection = await fixture.OpenConnectionAsync();
                await using var transaction = await connection.BeginTransactionAsync();
                await ExecuteAsync(connection, MarkSql);
                await ExecuteAsync(connection, sql, Param("id", NpgsqlDbType.Uuid, ledger.First));
                await transaction.CommitAsync();
            });

        // Assert
        outcomes.Should().BeEquivalentTo(outcomes.Keys.ToDictionary(key => key, _ => RegionRefused));
        (await ScalarAsync(fixture, RowsSnapshotSql)).Should().Be(rows);
    }

    /// <summary>
    ///     (EN) With the lock mark, a row being locked keeps every column outside the editable list: locking it together with
    ///     another amount, position or a delete is refused and changes nothing.<br />
    ///     (VI) Có dấu khóa thì dòng đang được khóa giữ nguyên mọi cột ngoài danh sách được sửa: khóa kèm đổi số tiền, vị trí
    ///     hoặc xóa đều bị từ chối và không đổi gì.
    /// </summary>
    [Theory]
    [InlineData("spent_amount = spent_amount + 1")]
    [InlineData("transaction_date = transaction_date + interval '1 day'")]
    [InlineData("is_deleted = '20261229000000'")]
    public async Task LockMark_Should_Not_Let_A_Row_Change_While_It_Is_Locked(string change)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        var rows = await ScalarAsync(fixture, RowsSnapshotSql);
        await using var connection = await fixture.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await ExecuteAsync(connection, MarkSql);

        // Act
        var outcome = await RefusalAsync(() => ExecuteAsync(connection,
            $"UPDATE transactions SET is_balance_locked = true, {change} WHERE id = @id",
            Param("id", NpgsqlDbType.Uuid, ledger.Later)));
        await transaction.RollbackAsync();

        // Assert
        outcome.Should().Be(RegionRefused);
        (await ScalarAsync(fixture, RowsSnapshotSql)).Should().Be(rows);
    }

    /// <summary>
    ///     (EN) An account cannot be inserted with a marker, with or without the lock mark: a new account has no row to
    ///     lock.<br />
    ///     (VI) Không thêm được account có sẵn mốc, dù có hay không có dấu khóa: account mới chưa có dòng nào để khóa.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Account_Should_Not_Be_Inserted_With_A_Marker(bool marked)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        var accounts = await ScalarAsync(fixture, AccountsSnapshotSql);
        await using var connection = await fixture.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        if (marked) await ExecuteAsync(connection, MarkSql);

        // Act
        var outcome = await RefusalAsync(async () =>
        {
            await ExecuteAsync(connection,
                "INSERT INTO accounts (id, user_id, name, type, currency, initial_balance, current_balance, is_active, " +
                "last_locked_transaction_id) VALUES (gen_random_uuid(), @owner, 'Copy', 0, 'VND', 0, 0, true, @marker)",
                Param("owner", NpgsqlDbType.Uuid, ledger.Owner), Param("marker", NpgsqlDbType.Uuid, ledger.Marker));
            await transaction.CommitAsync();
        });

        // Assert
        outcome.Should().Be(RegionRefused);
        (await ScalarAsync(fixture, AccountsSnapshotSql)).Should().Be(accounts);
    }

    /// <summary>
    ///     (EN) With the lock mark the marker moves back and is cleared: the rows after it become editable, the earlier ones
    ///     stay locked.<br />
    ///     (VI) Có dấu khóa thì mốc dời lùi và xóa được: dòng sau mốc sửa được, dòng trước vẫn khóa.
    /// </summary>
    [Fact]
    public async Task Unlock_Should_Make_The_Rows_After_The_New_Marker_Editable()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        const string change = "spent_amount = spent_amount + 1";

        // Act
        await UnlockAsync(fixture, ledger.Account, ledger.First);
        var markerAfterStep = await UpdateRowAsync(fixture, ledger.Marker, change);
        var firstAfterStep = await RefusalAsync(() => UpdateRowAsync(fixture, ledger.First, change));
        await UnlockAsync(fixture, ledger.Account, null);
        var firstAfterAll = await UpdateRowAsync(fixture, ledger.First, change);

        // Assert
        markerAfterStep.Should().Be(1);
        firstAfterStep.Should().Be(RegionRefused);
        firstAfterAll.Should().Be(1);
    }

    /// <summary>
    ///     (EN) The lock mark ends with its transaction: on the same connection, after a commit or a rollback, the flag can no
    ///     longer be changed.<br />
    ///     (VI) Dấu khóa hết hiệu lực cùng transaction: trên cùng kết nối, sau commit hoặc rollback, không đổi cờ được nữa.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LockMark_Should_End_With_Its_Transaction(bool commit)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        await using var connection = await fixture.OpenConnectionAsync();
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await ExecuteAsync(connection, MarkSql);
            await ExecuteAsync(connection, "UPDATE transactions SET is_balance_locked = true WHERE id = @id",
                Param("id", NpgsqlDbType.Uuid, ledger.Later));
            if (commit) await transaction.CommitAsync();
            else await transaction.RollbackAsync();
        }

        // Act
        var outcome = await RefusalAsync(() => ExecuteAsync(connection,
            "UPDATE transactions SET is_balance_locked = false WHERE id = @id",
            Param("id", NpgsqlDbType.Uuid, ledger.First)));

        // Assert
        outcome.Should().Be(RegionRefused);
    }

    // ------------------------------------------------------------------ account

    /// <summary>
    ///     (EN) While a marker exists, changing InitialBalance or InitDate, soft deleting and hard deleting the account are
    ///     refused with BL002; its name and balance can change, and after unlocking everything the refused writes succeed.<br />
    ///     (VI) Khi còn mốc, đổi InitialBalance hoặc InitDate, xóa mềm và xóa cứng account bị từ chối với BL002; tên và số dư
    ///     đổi được, và sau khi mở toàn bộ thì các thao tác bị từ chối chạy được.
    /// </summary>
    [Fact]
    public async Task Account_Should_Keep_Its_Opening_And_Existence_While_A_Marker_Exists()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        var accounts = await ScalarAsync(fixture, AccountsSnapshotSql);
        var outcomes = new Dictionary<string, string?>();
        string[] guarded =
        [
            "initial_balance = initial_balance + 1", "init_date = init_date - 1", "init_date = NULL",
            "is_deleted = '20261229000000'"
        ];

        // Act
        foreach (var change in guarded)
            outcomes[change] = await RefusalAsync(() => UpdateAccountAsync(fixture, ledger.Account, change));
        // Without the trigger the foreign key of the rows would refuse this with another SQLSTATE.
        outcomes["hard delete"] = await RefusalAsync(() => DeleteAccountAsync(fixture, ledger.Account));
        var unchanged = await ScalarAsync(fixture, AccountsSnapshotSql);
        var allowed = await UpdateAccountAsync(fixture, ledger.Account,
            "name = 'Renamed', current_balance = current_balance + 1, initial_balance = initial_balance, " +
            "init_date = init_date, is_deleted = is_deleted");
        await UnlockAsync(fixture, ledger.Account, null);
        var afterUnlock = new List<int>();
        foreach (var change in guarded)
            afterUnlock.Add(await UpdateAccountAsync(fixture, ledger.Account, change));
        await fixture.ExecuteSqlAsync("DELETE FROM transactions");
        afterUnlock.Add(await DeleteAccountAsync(fixture, ledger.Account));

        // Assert
        outcomes.Should().BeEquivalentTo(outcomes.Keys.ToDictionary(key => key, _ => AccountRefused));
        unchanged.Should().Be(accounts);
        allowed.Should().Be(1);
        afterUnlock.Should().OnlyContain(affected => affected == 1);
    }

    /// <summary>
    ///     (EN) The message of both refusals is only the UTC+7 date the account is locked through, never the date of the
    ///     written row or an amount.<br />
    ///     (VI) Thông báo của cả hai lỗi chỉ gồm ngày UTC+7 đã khóa tới, không phải ngày của dòng đang ghi và không có số
    ///     tiền.
    /// </summary>
    [Fact]
    public async Task Refusal_Should_Report_Only_The_Business_Date_Locked_Through()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        Func<Task>[] writes =
        [
            () => UpdateRowAsync(fixture, ledger.First, "spent_amount = spent_amount + 1"),
            () => DeleteRowAsync(fixture, ledger.First),
            () => InsertTransactionAsync(fixture, ledger.Owner, ledger.Account, FirstDate),
            () => UpdateRowAsync(fixture, ledger.Later, "transaction_date = @date",
                Param("date", NpgsqlDbType.Timestamp, FirstDate)),
            () => UpdateAccountAsync(fixture, ledger.Account, "initial_balance = initial_balance + 1")
        ];
        var messages = new List<string>();

        // Act
        foreach (var write in writes)
            messages.Add((await write.Should().ThrowAsync<PostgresException>()).Which.MessageText);

        // Assert
        messages.Should().HaveCount(writes.Length).And.OnlyContain(message => message == LockedThrough);
    }

    // ------------------------------------------------------------------ account credit limit

    /// <summary>
    ///     (EN) While a marker exists, raising, lowering or clearing a stored credit limit, zero included, on a credit card
    ///     or a bank account, is refused with BL002 and only the locked date, with or without the lock mark, and changes
    ///     nothing; writing it back with a rename succeeds, and after unlocking everything it can change.<br />
    ///     (VI) Khi còn mốc, tăng, giảm hoặc xóa hạn mức tổng đang lưu, kể cả số 0, trên thẻ tín dụng hay account ngân hàng,
    ///     bị từ chối với BL002 và chỉ kèm ngày đã khóa, có hay không có dấu khóa, và không đổi gì; ghi lại đúng số cũ kèm
    ///     đổi tên thì được, và sau khi mở toàn bộ thì đổi được.
    /// </summary>
    [Theory]
    [InlineData(AccountType.CreditCard, 50_000_000)]
    [InlineData(AccountType.CreditCard, 0)]
    [InlineData(AccountType.Bank, 50_000_000)]
    public async Task Account_Should_Keep_A_Stored_Credit_Limit_While_A_Marker_Exists(AccountType type, int stored)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        await UpdateAccountAsync(fixture, ledger.Account, $"type = {(int)type}, credit_limit = {stored}");
        await LockAsync(fixture, ledger.Account, ledger.Marker);
        var accounts = await ScalarAsync(fixture, AccountsSnapshotSql);
        var outcomes = new Dictionary<string, string?>();

        // Act
        foreach (var change in new[]
                 {
                     "credit_limit = credit_limit + 1", "credit_limit = credit_limit - 1", "credit_limit = NULL",
                     "name = 'Renamed', credit_limit = 60000000"
                 })
            outcomes[change] = await RefusalWithMessageAsync(() =>
                UpdateAccountAsync(fixture, ledger.Account, change));
        outcomes["change with the lock mark"] = await RefusalWithMessageAsync(async () =>
        {
            await using var connection = await fixture.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await ExecuteAsync(connection, MarkSql);
            await ExecuteAsync(connection, "UPDATE accounts SET credit_limit = 60000000 WHERE id = @id",
                Param("id", NpgsqlDbType.Uuid, ledger.Account));
            await transaction.CommitAsync();
        });
        var unchanged = await ScalarAsync(fixture, AccountsSnapshotSql);
        var writtenBack = await UpdateAccountAsync(fixture, ledger.Account,
            "name = 'Renamed', credit_limit = credit_limit, type = type");
        await UnlockAsync(fixture, ledger.Account, null);
        var changedAfterUnlock = await UpdateAccountAsync(fixture, ledger.Account, "credit_limit = 60000000");
        var clearedAfterUnlock = await UpdateAccountAsync(fixture, ledger.Account, "credit_limit = NULL");

        // Assert
        outcomes.Should().BeEquivalentTo(
            outcomes.Keys.ToDictionary(key => key, _ => $"{AccountRefused}:{LockedThrough}"));
        unchanged.Should().Be(accounts);
        writtenBack.Should().Be(1);
        changedAfterUnlock.Should().Be(1);
        clearedAfterUnlock.Should().Be(1);
    }

    /// <summary>
    ///     (EN) While a marker exists, the first credit limit of an account, zero included, is accepted and writes no
    ///     transaction; together with another guarded change it is refused, and once stored it can no longer change.<br />
    ///     (VI) Khi còn mốc, nhập hạn mức tổng lần đầu, kể cả số 0, được nhận và không ghi giao dịch nào; kèm một thay đổi
    ///     bị chặn khác thì bị từ chối, và đã lưu rồi thì không đổi được nữa.
    /// </summary>
    [Theory]
    [InlineData(50_000_000, "50000000.00")]
    [InlineData(0, "0.00")]
    public async Task Account_Should_Accept_The_First_Credit_Limit_While_A_Marker_Exists(int first, string stored)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        await UpdateAccountAsync(fixture, ledger.Account, "type = 2");
        await LockAsync(fixture, ledger.Account, ledger.Marker);
        var accounts = await ScalarAsync(fixture, AccountsSnapshotSql);
        var rows = await ScalarAsync(fixture, RowsSnapshotSql);
        var outcomes = new Dictionary<string, string?>();

        // Act
        foreach (var change in new[]
                 {
                     $"credit_limit = {first}, initial_balance = initial_balance + 1",
                     $"credit_limit = {first}, type = 0"
                 })
            outcomes[change] = await RefusalAsync(() => UpdateAccountAsync(fixture, ledger.Account, change));
        var unchanged = await ScalarAsync(fixture, AccountsSnapshotSql);
        var accepted = await UpdateAccountAsync(fixture, ledger.Account, $"credit_limit = {first}");
        var second = await RefusalAsync(() =>
            UpdateAccountAsync(fixture, ledger.Account, "credit_limit = credit_limit + 1"));

        // Assert
        outcomes.Should().BeEquivalentTo(outcomes.Keys.ToDictionary(key => key, _ => AccountRefused));
        unchanged.Should().Be(accounts);
        accepted.Should().Be(1);
        second.Should().Be(AccountRefused);
        (await ScalarAsync(fixture, "SELECT credit_limit::text FROM accounts WHERE id = @id",
            Param("id", NpgsqlDbType.Uuid, ledger.Account))).Should().Be(stored);
        (await ScalarAsync(fixture, RowsSnapshotSql)).Should().Be(rows);
    }

    /// <summary>
    ///     (EN) While a marker exists, changing the type of every other account type to credit card, or of a credit card to
    ///     every other type, is refused with BL002 and only the locked date and changes nothing; the other types change
    ///     among themselves and a credit card can be renamed.<br />
    ///     (VI) Khi còn mốc, đổi mọi loại account khác sang thẻ tín dụng, hoặc đổi thẻ tín dụng sang mọi loại khác, bị từ
    ///     chối với BL002, chỉ kèm ngày đã khóa và không đổi gì; các loại còn lại đổi qua nhau được và thẻ đổi tên được.
    /// </summary>
    [Fact]
    public async Task Account_Should_Not_Cross_The_Credit_Card_Type_While_A_Marker_Exists()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var other = await SeedLockedLedgerAsync(fixture);
        var card = await SeedLedgerAsync(fixture);
        await UpdateAccountAsync(fixture, card.Account, $"type = {(int)AccountType.CreditCard}");
        await LockAsync(fixture, card.Account, card.Marker);
        // Starts from Bank, walks Wallet, DebitCard and Cash, and ends on Bank again.
        var otherTypes = Enum.GetValues<AccountType>().Where(type => type != AccountType.CreditCard).ToList();
        var outcomes = new Dictionary<string, string?>();
        var accepted = new List<int>();

        // Act
        foreach (var type in otherTypes.Skip(1).Append(otherTypes[0]))
        {
            accepted.Add(await UpdateAccountAsync(fixture, other.Account, $"type = {(int)type}"));
            outcomes[$"{type} to CreditCard"] = await RefusalWithMessageAsync(() =>
                UpdateAccountAsync(fixture, other.Account, $"type = {(int)AccountType.CreditCard}"));
            outcomes[$"CreditCard to {type}"] = await RefusalWithMessageAsync(() =>
                UpdateAccountAsync(fixture, card.Account, $"type = {(int)type}"));
        }

        accepted.Add(await UpdateAccountAsync(fixture, card.Account, "name = 'Renamed', type = type"));

        // Assert
        outcomes.Should().HaveCount(otherTypes.Count * 2).And.BeEquivalentTo(
            outcomes.Keys.ToDictionary(key => key, _ => $"{AccountRefused}:{LockedThrough}"));
        accepted.Should().HaveCount(otherTypes.Count + 1).And.OnlyContain(affected => affected == 1);
        (await ScalarAsync(fixture,
            "SELECT concat((SELECT type FROM accounts WHERE id = @other), ':', " +
            "(SELECT type FROM accounts WHERE id = @card))",
            Param("other", NpgsqlDbType.Uuid, other.Account), Param("card", NpgsqlDbType.Uuid, card.Account)))
            .Should().Be("0:2");
    }

    /// <summary>
    ///     (EN) An account without a marker changes and clears its credit limit and moves to and from credit card
    ///     freely.<br />
    ///     (VI) Account không có mốc đổi, xóa hạn mức tổng và đổi sang, khỏi thẻ tín dụng tự do.
    /// </summary>
    [Fact]
    public async Task Account_Should_Not_Restrict_The_Limit_Or_The_Type_Without_A_Marker()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        var writes = new List<int>();

        // Act
        foreach (var change in new[]
                 {
                     "type = 2", "credit_limit = 50000000", "credit_limit = 60000000", "credit_limit = NULL",
                     "credit_limit = 0", "type = 0", "type = 2, credit_limit = 1"
                 })
            writes.Add(await UpdateAccountAsync(fixture, ledger.Account, change));

        // Assert
        writes.Should().HaveCount(7).And.OnlyContain(affected => affected == 1);
    }

    // ------------------------------------------------------------------ translation

    /// <summary>
    ///     (EN) A locked row update, soft delete and hard delete, and an insert into the region, made through the repository,
    ///     throw BalanceLockException with transaction_balance_locked and a bilingual message naming the locked date, and
    ///     change nothing; a description edit that writes every column back succeeds.<br />
    ///     (VI) Sửa, xóa mềm, xóa cứng dòng khóa và thêm vào đoạn khóa qua repository ném BalanceLockException với
    ///     transaction_balance_locked và thông báo song ngữ có ngày đã khóa, không đổi gì; sửa mô tả ghi lại mọi cột vẫn
    ///     được.
    /// </summary>
    [Fact]
    public async Task Repository_Should_Translate_A_Refused_Transaction_Write()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        var rows = await ScalarAsync(fixture, RowsSnapshotSql);
        Func<IServiceProvider, Task>[] writes =
        [
            async services =>
            {
                var repository = services.GetRequiredService<IBaseRepository<Transaction, Guid>>();
                var row = (await repository.GetByIdAsync(ledger.First))!;
                row.SpentAmount += 1;
                await repository.UpdateAsync(row);
            },
            services => services.GetRequiredService<IBaseRepository<Transaction, Guid>>().CreateAsync(new Transaction
            {
                AccountId = ledger.Account, TransactionDate = FirstDate, SpentAmount = 1m,
                CategoryType = CategoryType.Expense
            }),
            services => services.GetRequiredService<IBaseRepository<Transaction, Guid>>().DeleteSoftAsync(ledger.First),
            services => services.GetRequiredService<IBaseRepository<Transaction, Guid>>().DeleteHardAsync(ledger.First)
        ];
        var refusals = new List<BalanceLockException>();

        // Act
        foreach (var write in writes) refusals.Add(await RefusedAsync(fixture, ledger.Owner, write));
        var unchanged = await ScalarAsync(fixture, RowsSnapshotSql);
        await fixture.WithOwnerAsync(ledger.Owner, async services =>
        {
            var repository = services.GetRequiredService<IBaseRepository<Transaction, Guid>>();
            var row = (await repository.GetByIdAsync(ledger.First))!;
            row.Description = "Reconciled";
            await repository.UpdateAsync(row);
        });

        // Assert
        refusals.Should().HaveCount(writes.Length).And.OnlyContain(refusal =>
            refusal.Code == TransactionLockedCode && refusal.Message.Contains(LockedThrough) &&
            refusal.Message.Contains(" / "));
        unchanged.Should().Be(rows);
        (await ScalarAsync(fixture, "SELECT description FROM transactions WHERE id = @id",
            Param("id", NpgsqlDbType.Uuid, ledger.First))).Should().Be("Reconciled");
    }

    /// <summary>
    ///     (EN) Changing InitialBalance, soft deleting and hard deleting a locked account through the repository throw
    ///     BalanceLockException with account_has_locked_transactions and change nothing; renaming it succeeds.<br />
    ///     (VI) Đổi InitialBalance, xóa mềm và xóa cứng account còn khóa qua repository ném BalanceLockException với
    ///     account_has_locked_transactions, không đổi gì; đổi tên vẫn được.
    /// </summary>
    [Fact]
    public async Task Repository_Should_Translate_A_Refused_Account_Write()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLockedLedgerAsync(fixture);
        var accounts = await ScalarAsync(fixture, AccountsSnapshotSql);
        Func<IServiceProvider, Task>[] writes =
        [
            async services =>
            {
                var repository = services.GetRequiredService<IBaseRepository<Account, Guid>>();
                var account = (await repository.GetByIdAsync(ledger.Account))!;
                account.InitialBalance += 1;
                await repository.UpdateAsync(account);
            },
            services => services.GetRequiredService<IBaseRepository<Account, Guid>>().DeleteSoftAsync(ledger.Account),
            services => services.GetRequiredService<IBaseRepository<Account, Guid>>().DeleteHardAsync(ledger.Account)
        ];
        var refusals = new List<BalanceLockException>();

        // Act
        foreach (var write in writes) refusals.Add(await RefusedAsync(fixture, ledger.Owner, write));
        var unchanged = await ScalarAsync(fixture, AccountsSnapshotSql);
        await fixture.WithOwnerAsync(ledger.Owner, async services =>
        {
            var repository = services.GetRequiredService<IBaseRepository<Account, Guid>>();
            var account = (await repository.GetByIdAsync(ledger.Account))!;
            account.Name = "Renamed";
            await repository.UpdateAsync(account);
        });

        // Assert
        refusals.Should().HaveCount(writes.Length).And.OnlyContain(refusal =>
            refusal.Code == AccountLockedCode && refusal.Message.Contains(" / "));
        unchanged.Should().Be(accounts);
        (await ScalarAsync(fixture, "SELECT name FROM accounts WHERE id = @id",
            Param("id", NpgsqlDbType.Uuid, ledger.Account))).Should().Be("Renamed");
    }

    // ------------------------------------------------------------------ version and order

    /// <summary>
    ///     (EN) Transaction.Version is the xmin of the row, and a save with a stale one is rejected as a concurrency
    ///     conflict.<br />
    ///     (VI) Transaction.Version là xmin của dòng, và lưu với giá trị cũ bị từ chối vì xung đột đồng thời.
    /// </summary>
    [Fact]
    public async Task Version_Should_Be_The_Row_Version_Of_The_Transaction()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        const string versionSql = "SELECT xmin::text FROM transactions WHERE id = @id";

        await fixture.ReadAsync(async database =>
        {
            var row = await database.Transactions.SingleAsync(transaction => transaction.Id == ledger.First);
            var loaded = await ScalarAsync(fixture, versionSql, Param("id", NpgsqlDbType.Uuid, ledger.First));
            await UpdateRowAsync(fixture, ledger.First, "description = 'Changed elsewhere'");

            // Act
            row.Description = "Stale";
            Func<Task> save = () => database.SaveChangesAsync();

            // Assert
            row.Version.ToString().Should().Be(loaded);
            await save.Should().ThrowAsync<DbUpdateConcurrencyException>();
            return true;
        });
    }

    /// <summary>
    ///     (EN) PostgreSQL orders uuid values as .NET orders Guid values, so both sides agree on the position of rows that tie
    ///     on date and No.<br />
    ///     (VI) PostgreSQL xếp uuid giống .NET xếp Guid, nên hai bên thống nhất vị trí của các dòng trùng ngày và No.
    /// </summary>
    [Fact]
    public async Task Uuid_Order_Should_Match_The_Guid_Order()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        Guid[] ids =
        [
            Guid.Parse("ffffffff-0000-0000-0000-000000000000"), Guid.Parse("80000000-0000-0000-0000-000000000000"),
            Guid.Parse("7fffffff-0000-0000-0000-000000000000"), Guid.Parse("01000000-0000-0000-0000-000000000000"),
            Guid.Parse("00000001-0000-0000-0000-000000000000"), Guid.Parse("00000000-8000-0000-0000-000000000000"),
            Guid.Parse("00000000-0001-0000-0000-000000000000"), Guid.Parse("00000000-0000-8000-0000-000000000000"),
            Guid.Parse("00000000-0000-0000-8000-000000000000"), Guid.Parse("00000000-0000-0000-0100-000000000000"),
            Guid.Parse("00000000-0000-0000-0000-800000000000"), Guid.Parse("00000000-0000-0000-0000-000000000001")
        ];
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT id FROM unnest(@ids) AS id ORDER BY id", connection);
        command.Parameters.Add(Param("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid, ids));

        // Act
        var ordered = new List<Guid>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                ordered.Add(reader.GetGuid(0));

        // Assert
        ordered.Should().Equal(ids.Order());
    }

    // ------------------------------------------------------------------ recalculation

    /// <summary>
    ///     (EN) The recalculation does not write locked rows, even when their balance differs, fills the rows after the
    ///     marker and sets the account balance from every row, whether it starts at the first row or inside the region.<br />
    ///     (VI) Việc tính lại không ghi dòng khóa dù số dư của chúng lệch, điền các dòng sau mốc và tính số dư account từ mọi
    ///     dòng, dù bắt đầu từ dòng đầu hay từ trong đoạn khóa.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Recalculate_Should_Skip_Locked_Rows_And_Count_Them(bool fromInsideRegion, bool everyRowLocked)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        await UpdateRowAsync(fixture, ledger.First, "balance = 111");
        await UpdateRowAsync(fixture, ledger.Marker, "balance = 222");
        await UpdateRowAsync(fixture, ledger.Later, "balance = 333");
        await LockAsync(fixture, ledger.Account, everyRowLocked ? ledger.Later : ledger.Marker);
        const string lockedSql =
            "SELECT string_agg(concat(id, ':', balance, ':', xmin::text), ',' ORDER BY id) FROM transactions " +
            "WHERE is_balance_locked";
        var locked = await ScalarAsync(fixture, lockedSql);

        // Act
        await fixture.WithOwnerAsync(ledger.Owner, services => services
            .GetRequiredService<IAccountBalanceRepository>()
            .RecalculateAsync(ledger.Account, fromInsideRegion ? FirstDate : null));

        // Assert
        (await ScalarAsync(fixture, lockedSql)).Should().Be(locked);
        // 1,000,000 + 987,654.32 - 123,456.78 + 7
        (await ScalarAsync(fixture, "SELECT balance::text FROM transactions WHERE id = @id",
                Param("id", NpgsqlDbType.Uuid, ledger.Later)))
            .Should().Be(everyRowLocked ? "333.00" : "1864204.54");
        (await ScalarAsync(fixture, "SELECT current_balance::text FROM accounts WHERE id = @id",
            Param("id", NpgsqlDbType.Uuid, ledger.Account))).Should().Be("1864204.54");
    }

    // ------------------------------------------------------------------ concurrency

    /// <summary>
    ///     (EN) A raw insert or move into the region that takes no account lock, sent while a lock is not yet committed, waits
    ///     for it and is refused.<br />
    ///     (VI) Thêm hoặc dời bằng SQL thẳng vào đoạn khóa, không giữ khóa account, gửi khi thao tác khóa chưa commit, phải
    ///     chờ rồi bị từ chối.
    /// </summary>
    [Theory]
    [InlineData("insert")]
    [InlineData("move")]
    public async Task Write_Should_Wait_For_A_Running_Lock_And_Be_Refused(string kind)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        await using var locking = await fixture.OpenConnectionAsync();
        await using var transaction = await locking.BeginTransactionAsync();
        await ApplyLockAsync(locking, ledger.Account, ledger.Marker);
        await using var writing = await fixture.OpenConnectionAsync();

        // Act
        var write = RefusalAsync(() => WriteIntoRegionAsync(writing, ledger, kind));
        await WaitForLockWaiterAsync(fixture, write);
        await transaction.CommitAsync();
        var outcome = await write;

        // Assert
        outcome.Should().Be(RegionRefused);
        (await UnlockedInRegionAsync(fixture, ledger)).Should().Be("0");
    }

    /// <summary>
    ///     (EN) A lock that starts while such a raw write is not yet committed waits for it and then locks the written row
    ///     too.<br />
    ///     (VI) Thao tác khóa bắt đầu khi lần ghi SQL thẳng đó chưa commit phải chờ, rồi khóa cả dòng vừa ghi.
    /// </summary>
    [Theory]
    [InlineData("insert")]
    [InlineData("move")]
    public async Task Lock_Should_Wait_For_A_Running_Write_And_Include_Its_Row(string kind)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        await using var writing = await fixture.OpenConnectionAsync();
        await using var transaction = await writing.BeginTransactionAsync();
        var written = await WriteIntoRegionAsync(writing, ledger, kind);

        // Act
        var locking = LockAsync(fixture, ledger.Account, ledger.Marker);
        await WaitForLockWaiterAsync(fixture, locking);
        await transaction.CommitAsync();
        await locking;

        // Assert
        (await IsLockedAsync(fixture, written)).Should().BeTrue();
        (await UnlockedInRegionAsync(fixture, ledger)).Should().Be("0");
    }

    /// <summary>
    ///     (EN) A lock whose target is deleted or moved to another account by a raw write that was not yet committed is
    ///     refused and locks nothing: a marker without its row would leave the region open.<br />
    ///     (VI) Thao tác khóa có dòng đích bị xóa hoặc chuyển sang account khác bởi lần ghi SQL thẳng chưa commit thì bị từ
    ///     chối và không khóa gì: mốc không còn dòng của nó sẽ bỏ ngỏ đoạn khóa.
    /// </summary>
    [Theory]
    [InlineData("DELETE FROM transactions WHERE id = @id")]
    [InlineData("UPDATE transactions SET is_deleted = '20261229000000' WHERE id = @id")]
    [InlineData("UPDATE transactions SET account_id = @other WHERE id = @id")]
    public async Task Lock_Should_Be_Refused_When_A_Running_Write_Removes_Its_Target(string removal)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var ledger = await SeedLedgerAsync(fixture);
        var other = await InsertAccountAsync(fixture, ledger.Owner);
        await using var writing = await fixture.OpenConnectionAsync();
        await using var transaction = await writing.BeginTransactionAsync();
        await ExecuteAsync(writing, removal, Param("id", NpgsqlDbType.Uuid, ledger.Marker),
            Param("other", NpgsqlDbType.Uuid, other));

        // Act
        var locking = RefusalAsync(() => LockAsync(fixture, ledger.Account, ledger.Marker));
        await WaitForLockWaiterAsync(fixture, locking);
        await transaction.CommitAsync();
        var outcome = await locking;

        // Assert
        outcome.Should().Be(RegionRefused);
        (await ScalarAsync(fixture,
            "SELECT concat((SELECT count(*) FROM transactions WHERE is_balance_locked), ':', " +
            "(SELECT count(*) FROM accounts WHERE last_locked_transaction_id IS NOT NULL))")).Should().Be("0:0");
    }

    // ------------------------------------------------------------------ lock operations

    // The flags and the marker of a lock to the target, as one marked transaction holding the account row.
    private static async Task ApplyLockAsync(NpgsqlConnection connection, Guid account, Guid marker)
    {
        await ExecuteAsync(connection, MarkSql);
        await ExecuteAsync(connection, "SELECT id FROM accounts WHERE id = @account FOR UPDATE",
            Param("account", NpgsqlDbType.Uuid, account));
        await ExecuteAsync(connection,
            "UPDATE transactions t SET is_balance_locked = true WHERE t.account_id = @account " +
            $"AND t.is_deleted IS NULL AND {PositionUpToMarker}",
            Param("account", NpgsqlDbType.Uuid, account), Param("marker", NpgsqlDbType.Uuid, marker));
        await ExecuteAsync(connection, "UPDATE accounts SET last_locked_transaction_id = @marker WHERE id = @account",
            Param("account", NpgsqlDbType.Uuid, account), Param("marker", NpgsqlDbType.Uuid, marker));
    }

    private static async Task LockAsync(Thm3PostgresFixture fixture, Guid account, Guid marker)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await ApplyLockAsync(connection, account, marker);
        await transaction.CommitAsync();
    }

    // A null marker unlocks every row of the account.
    private static async Task UnlockAsync(Thm3PostgresFixture fixture, Guid account, Guid? marker)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await ExecuteAsync(connection, MarkSql);
        await ExecuteAsync(connection, "SELECT id FROM accounts WHERE id = @account FOR UPDATE",
            Param("account", NpgsqlDbType.Uuid, account));
        await ExecuteAsync(connection,
            "UPDATE transactions t SET is_balance_locked = false WHERE t.account_id = @account " +
            $"AND t.is_balance_locked AND (@marker IS NULL OR NOT {PositionUpToMarker})",
            Param("account", NpgsqlDbType.Uuid, account), Param("marker", NpgsqlDbType.Uuid, marker));
        await ExecuteAsync(connection, "UPDATE accounts SET last_locked_transaction_id = @marker WHERE id = @account",
            Param("account", NpgsqlDbType.Uuid, account), Param("marker", NpgsqlDbType.Uuid, marker));
        await transaction.CommitAsync();
    }

    // A row dated before the marker, inserted or moved there from after it, with no account lock taken.
    private static async Task<Guid> WriteIntoRegionAsync(NpgsqlConnection connection, Ledger ledger, string kind)
    {
        var id = kind == "move" ? ledger.Later : Guid.NewGuid();
        var sql = kind == "move"
            ? "UPDATE transactions SET transaction_date = @date WHERE id = @id"
            : "INSERT INTO transactions (id, user_id, account_id, transaction_date, revenue_amount, spent_amount, " +
              "category_type, sync_misa, sync_sms, vn) VALUES (@id, @owner, @account, @date, 0, 10, 0, false, false, false)";
        await ExecuteAsync(connection, sql, Param("id", NpgsqlDbType.Uuid, id),
            Param("date", NpgsqlDbType.Timestamp, FirstDate.AddDays(1)),
            Param("owner", NpgsqlDbType.Uuid, ledger.Owner), Param("account", NpgsqlDbType.Uuid, ledger.Account));
        return id;
    }

    private static async Task WaitForLockWaiterAsync(Thm3PostgresFixture fixture, Task operation)
    {
        var waited = Stopwatch.StartNew();
        while (await ScalarAsync(fixture,
                   "SELECT count(*)::text FROM pg_stat_activity WHERE datname = current_database() " +
                   "AND wait_event_type = 'Lock'") == "0")
        {
            operation.IsCompleted.Should().BeFalse("the operation must wait for the open transaction");
            waited.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20), "a lock waiter is expected");
            await Task.Delay(10);
        }
    }

    private static Task<string> UnlockedInRegionAsync(Thm3PostgresFixture fixture, Ledger ledger) =>
        ScalarAsync(fixture,
            "SELECT count(*)::text FROM transactions t WHERE t.account_id = @account AND t.is_deleted IS NULL " +
            $"AND NOT t.is_balance_locked AND {PositionUpToMarker}",
            Param("account", NpgsqlDbType.Uuid, ledger.Account), Param("marker", NpgsqlDbType.Uuid, ledger.Marker));

    // ------------------------------------------------------------------ data

    // One account with a row before the marker, the marker itself and a row after it; nothing is locked yet.
    private static async Task<Ledger> SeedLedgerAsync(Thm3PostgresFixture fixture, double? markerNo = 2,
        Guid? markerId = null)
    {
        var owner = Guid.NewGuid();
        var account = await InsertAccountAsync(fixture, owner);
        var first = await InsertTransactionAsync(fixture, owner, account, FirstDate, revenue: 987_654.32m, spent: 0m);
        var marker = await InsertTransactionAsync(fixture, owner, account, MarkerDate, markerNo, markerId,
            spent: 123_456.78m);
        var later = await InsertTransactionAsync(fixture, owner, account, LaterDate, revenue: 7m, spent: 0m);
        return new Ledger(owner, account, first, marker, later);
    }

    private static async Task<Ledger> SeedLockedLedgerAsync(Thm3PostgresFixture fixture, double? markerNo = 2,
        Guid? markerId = null)
    {
        var ledger = await SeedLedgerAsync(fixture, markerNo, markerId);
        await LockAsync(fixture, ledger.Account, ledger.Marker);
        return ledger;
    }

    private static async Task<Guid> InsertAccountAsync(Thm3PostgresFixture fixture, Guid owner)
    {
        var id = Guid.NewGuid();
        await fixture.ExecuteSqlAsync(
            "INSERT INTO accounts (id, user_id, name, type, currency, initial_balance, current_balance, init_date, " +
            "is_active, created_at, updated_at) VALUES (@id, @owner, 'Locked account', 0, 'VND', 1000000, 1000000, " +
            "DATE '2000-01-01', true, now(), now())",
            Param("id", NpgsqlDbType.Uuid, id), Param("owner", NpgsqlDbType.Uuid, owner));
        return id;
    }

    private static async Task<Guid> InsertTransactionAsync(Thm3PostgresFixture fixture, Guid owner, Guid? account,
        DateTime date, double? no = null, Guid? id = null, decimal revenue = 0m, decimal spent = 10m,
        string? isDeleted = null)
    {
        var rowId = id ?? Guid.NewGuid();
        await fixture.ExecuteSqlAsync(
            "INSERT INTO transactions (id, user_id, account_id, transaction_date, no, is_deleted, revenue_amount, " +
            "spent_amount, category_type, sync_misa, sync_sms, vn, created_at, updated_at) VALUES (@id, @owner, " +
            "@account, @date, @no, @deleted, @revenue, @spent, 0, false, false, false, now(), now())",
            Param("id", NpgsqlDbType.Uuid, rowId), Param("owner", NpgsqlDbType.Uuid, owner),
            Param("account", NpgsqlDbType.Uuid, account), Param("date", NpgsqlDbType.Timestamp, date),
            Param("no", NpgsqlDbType.Double, no), Param("deleted", NpgsqlDbType.Text, isDeleted),
            Param("revenue", NpgsqlDbType.Numeric, revenue), Param("spent", NpgsqlDbType.Numeric, spent));
        return rowId;
    }

    private static Task<int> UpdateRowAsync(Thm3PostgresFixture fixture, Guid id, string set,
        params NpgsqlParameter[] parameters) =>
        fixture.ExecuteSqlAsync($"UPDATE transactions SET {set} WHERE id = @id",
            [Param("id", NpgsqlDbType.Uuid, id), ..parameters]);

    private static Task<int> DeleteRowAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ExecuteSqlAsync("DELETE FROM transactions WHERE id = @id", Param("id", NpgsqlDbType.Uuid, id));

    private static Task<int> UpdateAccountAsync(Thm3PostgresFixture fixture, Guid id, string set) =>
        fixture.ExecuteSqlAsync($"UPDATE accounts SET {set} WHERE id = @id", Param("id", NpgsqlDbType.Uuid, id));

    private static Task<int> DeleteAccountAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ExecuteSqlAsync("DELETE FROM accounts WHERE id = @id", Param("id", NpgsqlDbType.Uuid, id));

    private static Task<int> SetMarkerAsync(Thm3PostgresFixture fixture, Guid account, Guid? marker) =>
        fixture.ExecuteSqlAsync("UPDATE accounts SET last_locked_transaction_id = @marker WHERE id = @id",
            Param("marker", NpgsqlDbType.Uuid, marker), Param("id", NpgsqlDbType.Uuid, account));

    private static async Task<bool> IsLockedAsync(Thm3PostgresFixture fixture, Guid id) =>
        await ScalarAsync(fixture, "SELECT is_balance_locked::text FROM transactions WHERE id = @id",
            Param("id", NpgsqlDbType.Uuid, id)) == "true";

    // ------------------------------------------------------------------ outcomes

    // The SQLSTATE of a refused write, or null when it is accepted.
    private static async Task<string?> RefusalAsync(Func<Task> write)
    {
        try
        {
            await write();
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    // The SQLSTATE and the message of a refused write, or null when it is accepted.
    private static async Task<string?> RefusalWithMessageAsync(Func<Task> write)
    {
        try
        {
            await write();
            return null;
        }
        catch (PostgresException exception)
        {
            return $"{exception.SqlState}:{exception.MessageText}";
        }
    }

    private static async Task<BalanceLockException> RefusedAsync(Thm3PostgresFixture fixture, Guid owner,
        Func<IServiceProvider, Task> write)
    {
        Func<Task> operation = () => fixture.WithOwnerAsync(owner, write);
        return (await operation.Should().ThrowAsync<BalanceLockException>()).Which;
    }

    // ------------------------------------------------------------------ database

    private static async Task<List<ColumnInfo>> ReadColumnsAsync(Thm3PostgresFixture fixture, string table)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT column_name, data_type, is_nullable, column_default FROM information_schema.columns " +
            "WHERE table_schema = current_schema() AND table_name = @table ORDER BY column_name", connection);
        command.Parameters.Add(Param("table", NpgsqlDbType.Text, table));
        await using var reader = await command.ExecuteReaderAsync();
        var columns = new List<ColumnInfo>();
        while (await reader.ReadAsync())
            columns.Add(new ColumnInfo(reader.GetString(0), reader.GetString(1), reader.GetString(2) == "YES",
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        return columns;
    }

    private static string Quoted(ColumnInfo column) => $"\"{column.Name}\"";

    // A SQL value different from the stored one.
    private static string ChangedValue(ColumnInfo column) => column.Type switch
    {
        "uuid" => "gen_random_uuid()",
        "boolean" => $"NOT coalesce({Quoted(column)}, false)",
        "smallint" or "integer" or "bigint" or "numeric" or "real" or "double precision" =>
            $"coalesce({Quoted(column)}, 0) + 1",
        "text" or "character varying" => $"coalesce({Quoted(column)}, '') || 'x'",
        "timestamp without time zone" or "timestamp with time zone" =>
            $"coalesce({Quoted(column)}, {FilledValue(column)}) + interval '1 day'",
        "date" => $"coalesce({Quoted(column)}, {FilledValue(column)}) + 1",
        _ => throw UnknownType(column)
    };

    private static string FilledValue(ColumnInfo column) => column.Type switch
    {
        "uuid" => "gen_random_uuid()",
        "boolean" => "false",
        "smallint" or "integer" or "bigint" or "numeric" or "real" or "double precision" => "1",
        "text" or "character varying" => "'a'",
        "timestamp without time zone" or "timestamp with time zone" => "timestamp '2026-02-01'",
        "date" => "date '2026-02-01'",
        _ => throw UnknownType(column)
    };

    private static InvalidOperationException UnknownType(ColumnInfo column) =>
        new($"Add a test value for column {column.Name} of type {column.Type}.");

    private static string PreviousMigrationId(Thm3PostgresFixture fixture, string migrationId)
    {
        using var context = new CoreFinanceDbContext(
            DesignTimeDbContextFactory.CreateOptions(fixture.ConnectionString), new ConfigurationBuilder().Build());
        return context.Database.GetMigrations().TakeWhile(id => id != migrationId).Last();
    }

    private static async Task<string> ScalarAsync(Thm3PostgresFixture fixture, string sql,
        params NpgsqlParameter[] parameters)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, string sql,
        params NpgsqlParameter[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        return await command.ExecuteNonQueryAsync();
    }

    private static NpgsqlParameter Param(string name, NpgsqlDbType type, object? value) =>
        new(name, type) { Value = value ?? DBNull.Value };

    private sealed record Ledger(Guid Owner, Guid Account, Guid First, Guid Marker, Guid Later);

    private sealed record ColumnInfo(string Name, string Type, bool Nullable, string? Default);
}
