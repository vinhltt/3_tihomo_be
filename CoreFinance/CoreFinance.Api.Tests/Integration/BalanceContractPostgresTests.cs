using System.Globalization;
using System.Net;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the balance write contract (the client never writes `Balance`,
///     `BalanceManual` and `BalanceBank` are optional and kept when omitted, `BalanceCompare` is ignored and not
///     returned) and of the AddTransactionBalanceColumns migration, upgrade and downgrade.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho hợp đồng ghi số dư (client không bao giờ ghi được `Balance`,
///     `BalanceManual` và `BalanceBank` tùy chọn và được giữ khi không gửi, `BalanceCompare` bị bỏ qua và không được trả
///     về) và cho migration AddTransactionBalanceColumns, cả nâng cấp lẫn hạ cấp.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceContractPostgresTests
{
    private const string TransactionRoute = "/api/Transaction";
    private const string ProblemMediaType = "application/problem+json";
    private const string MigrationSuffix = "_AddTransactionBalanceColumns";
    private const string PreviousMigrationSuffix = "_AddAccountInitDate";
    private const string SoftDeletedMarker = "20261229000000";

    private static readonly string[] BalanceFields = ["balance", "balanceManual", "balanceBank"];

    private const string BalanceColumnsSql =
        "SELECT coalesce(string_agg(column_name || ':' || data_type || '(' || numeric_precision || ',' || " +
        "numeric_scale || '):' || is_nullable, ';' ORDER BY column_name), '') FROM information_schema.columns " +
        "WHERE table_name = 'transactions' AND column_name IN ('balance', 'balance_manual', 'balance_bank')";

    private const string UpgradedColumns =
        "balance:numeric(18,2):YES;balance_bank:numeric(18,2):YES;balance_manual:numeric(18,2):YES";

    private const string PreviousColumns = "balance:numeric(18,2):NO";

    private const string StateTableSql = "SELECT coalesce(to_regclass('account_balance_states')::text, '')";

    private const string StoredBalancesSql =
        "SELECT concat(count(*), '|', sum(balance), '|', string_agg(id::text || '=' || coalesce(balance::text, 'null'), " +
        "';' ORDER BY id)) FROM transactions";

    private const string NewBalancesSql =
        "SELECT string_agg(id::text || '=' || coalesce(balance_manual::text, 'null') || '/' || " +
        "coalesce(balance_bank::text, 'null'), ';' ORDER BY id) FROM transactions";

    private const string AccountBalancesSql =
        "SELECT string_agg(initial_balance::text || '/' || current_balance::text, ';' ORDER BY id) FROM accounts";

    /// <summary>
    ///     (EN) A new account starts with `CurrentBalance` equal to its `InitialBalance`, negative included.<br />
    ///     (VI) Account mới có `CurrentBalance` bằng `InitialBalance`, kể cả số âm.
    /// </summary>
    [Theory]
    [InlineData("1000000.25")]
    [InlineData("-250.50")]
    public async Task Account_Create_Should_Set_CurrentBalance_To_InitialBalance(string initialBalance)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("balance-account-create");
        var expected = decimal.Parse(initialBalance, CultureInfo.InvariantCulture);

        // Act
        using var response = await api.PostFormAsync("/api/Account", new Dictionary<string, string>
        {
            ["Name"] = "Opening balance account", ["Type"] = "Bank", ["Currency"] = "VND",
            ["InitialBalance"] = initialBalance, ["InitDate"] = BackendFinanceClient.PastInitDate
        });

        // Assert
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, content);
        using var json = JsonDocument.Parse(content);
        json.RootElement.GetProperty("currentBalance").GetDecimal().Should().Be(expected);
        var id = json.RootElement.GetProperty("id").GetGuid();
        var stored = await fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters().AsNoTracking()
            .Where(account => account.Id == id)
            .Select(account => new { account.InitialBalance, account.CurrentBalance })
            .SingleAsync());
        stored.InitialBalance.Should().Be(expected);
        stored.CurrentBalance.Should().Be(expected);
    }

    /// <summary>
    ///     (EN) A create that sends `Balance` succeeds and stores an empty balance, even for a value the column could not
    ///     hold, text that is not a number or an empty string.<br />
    ///     (VI) Tạo giao dịch có gửi `Balance` vẫn thành công và lưu số dư trống, kể cả giá trị cột không chứa nổi, chuỗi
    ///     không phải số hoặc chuỗi rỗng.
    /// </summary>
    [Theory]
    [InlineData("955000")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("100000000000000000000")]
    [InlineData("not-a-number")]
    [InlineData("")]
    public async Task Create_Should_Succeed_And_Leave_Balance_Empty_When_The_Client_Sends_Balance(string balance)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("balance-create-ignored");
        var form = TransactionForm(await api.CreateAccountAsync("Ignored balance account"), fixture.Today);
        form["Balance"] = balance;

        // Act
        using var response = await api.PostFormAsync(TransactionRoute, form);

        // Assert
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, content);
        using var json = JsonDocument.Parse(content);
        var id = json.RootElement.GetProperty("id").GetGuid();
        (await ReadBalancesAsync(fixture, id)).Balance.Should().BeNull();
        json.RootElement.TryGetProperty("balance", out _).Should().BeFalse("an empty balance is left out");
    }

    /// <summary>
    ///     (EN) The create response, the read by id and the paged list leave out all three balances while they are
    ///     empty.<br />
    ///     (VI) Phản hồi tạo, đọc theo id và danh sách phân trang đều không có ba số dư khi chúng còn trống.
    /// </summary>
    [Fact]
    public async Task Payloads_Should_Omit_Every_Balance_That_Is_Empty()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("balance-empty-payload");
        var form = TransactionForm(await api.CreateAccountAsync("Empty balance account"), fixture.Today);

        // Act
        var created = await ReadJsonAsync(api.PostFormAsync(TransactionRoute, form));
        var id = created.GetProperty("id").GetGuid();
        var byId = await ReadJsonAsync(api.GetAsync($"{TransactionRoute}/{id}"));
        var row = await ReadRowFromPageAsync(api, id);

        // Assert
        foreach (var (source, payload) in new[] { ("create", created), ("read by id", byId), ("paged list", row) })
            payload.EnumerateObject().Select(property => property.Name).Should()
                .NotContain(BalanceFields, source);
    }

    /// <summary>
    ///     (EN) An update keeps the stored `Balance` whether the form sends another value, zero, a value the column could
    ///     not hold, text that is not a number, an empty string or nothing, while the rest of the edit is applied.<br />
    ///     (VI) Sửa giao dịch giữ `Balance` đang lưu dù form gửi giá trị khác, số 0, giá trị cột không chứa nổi, chuỗi
    ///     không phải số, chuỗi rỗng hay không gửi, còn phần sửa khác vẫn được lưu.
    /// </summary>
    [Theory]
    [InlineData("123456")]
    [InlineData("0")]
    [InlineData(null)]
    [InlineData("100000000000000000000")]
    [InlineData("not-a-number")]
    [InlineData("")]
    public async Task Update_Should_Keep_The_Stored_Balance_Whatever_The_Client_Sends(string? balance)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("balance-update-kept");
        var form = TransactionForm(await api.CreateAccountAsync("Kept balance account"), fixture.Today);
        var id = await CreateAsync(api, form);
        // Only the system writes a balance, so the stored value is seeded straight into the row.
        await fixture.ExecuteSqlAsync("UPDATE transactions SET balance = 777.25 WHERE id = @id",
            new NpgsqlParameter("id", id));
        var update = UpdateForm(form, id, "Edited description");
        if (balance is not null) update["Balance"] = balance;

        // Act
        await PutAsync(api, id, update);

        // Assert
        var stored = await ReadBalancesAsync(fixture, id);
        stored.Description.Should().Be("Edited description");
        stored.Balance.Should().Be(777.25m);
        (await ReadJsonAsync(api.GetAsync($"{TransactionRoute}/{id}"))).GetProperty("balance").GetDecimal()
            .Should().Be(777.25m);
    }

    /// <summary>
    ///     (EN) An update that sends `Balance` for a row without one leaves it empty.<br />
    ///     (VI) Sửa có gửi `Balance` cho dòng chưa có số dư thì số dư vẫn trống.
    /// </summary>
    [Fact]
    public async Task Update_Should_Keep_An_Empty_Balance_When_The_Client_Sends_One()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("balance-update-empty");
        var form = TransactionForm(await api.CreateAccountAsync("Empty update account"), fixture.Today);
        var id = await CreateAsync(api, form);
        var update = UpdateForm(form, id, "Edited description");
        update["Balance"] = "123456";

        // Act
        await PutAsync(api, id, update);

        // Assert
        var stored = await ReadBalancesAsync(fixture, id);
        stored.Description.Should().Be("Edited description");
        stored.Balance.Should().BeNull();
    }

    /// <summary>
    ///     (EN) `BalanceManual` and `BalanceBank` sent on create are stored and returned, survive an update that omits
    ///     them, and each is replaced on its own when sent again.<br />
    ///     (VI) `BalanceManual` và `BalanceBank` gửi khi tạo được lưu và trả về, vẫn còn sau lần sửa không gửi lại, và
    ///     mỗi giá trị được thay riêng khi gửi lại.
    /// </summary>
    [Fact]
    public async Task BalanceManual_And_BalanceBank_Should_Be_Stored_And_Kept_When_An_Update_Omits_Them()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("balance-manual-bank");
        var form = TransactionForm(await api.CreateAccountAsync("Manual and bank account"), fixture.Today);
        var createForm = new Dictionary<string, string>(form)
        {
            ["BalanceManual"] = "1500000.25", ["BalanceBank"] = "1499000.75"
        };

        // Act + Assert: create
        var id = await CreateAsync(api, createForm);
        await AssertManualAndBankAsync(fixture, api, id, 1500000.25m, 1499000.75m);

        // Act + Assert: neither is sent again
        await PutAsync(api, id, UpdateForm(form, id, "Neither sent"));
        await AssertManualAndBankAsync(fixture, api, id, 1500000.25m, 1499000.75m);

        // Act + Assert: only the manual one is sent
        var manualOnly = UpdateForm(form, id, "Manual sent");
        manualOnly["BalanceManual"] = "200.5";
        await PutAsync(api, id, manualOnly);
        await AssertManualAndBankAsync(fixture, api, id, 200.5m, 1499000.75m);

        // Act + Assert: only the bank one is sent
        var bankOnly = UpdateForm(form, id, "Bank sent");
        bankOnly["BalanceBank"] = "300.75";
        await PutAsync(api, id, bankOnly);
        await AssertManualAndBankAsync(fixture, api, id, 200.5m, 300.75m);
    }

    /// <summary>
    ///     (EN) Negative values, zero and both ends of decimal(18,2) are accepted for `BalanceManual` and `BalanceBank`
    ///     on create and on update.<br />
    ///     (VI) Số âm, số 0 và hai đầu miền decimal(18,2) được nhận cho `BalanceManual` và `BalanceBank` khi tạo và sửa.
    /// </summary>
    [Theory]
    [InlineData("-150.50")]
    [InlineData("0")]
    [InlineData("9999999999999999.99")]
    [InlineData("-9999999999999999.99")]
    public async Task Create_And_Update_Should_Accept_Manual_And_Bank_Balances_Within_The_Column_Range(string value)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("balance-range-accepted");
        var form = TransactionForm(await api.CreateAccountAsync("Range account"), fixture.Today);
        var expected = decimal.Parse(value, CultureInfo.InvariantCulture);
        var withValue = new Dictionary<string, string>(form) { ["BalanceManual"] = value, ["BalanceBank"] = value };
        var seeded = new Dictionary<string, string>(form) { ["BalanceManual"] = "7", ["BalanceBank"] = "8" };

        // Act
        var createdWithValue = await CreateAsync(api, withValue);
        var updatedToValue = await CreateAsync(api, seeded);
        var update = UpdateForm(form, updatedToValue, "Range update");
        update["BalanceManual"] = value;
        update["BalanceBank"] = value;
        await PutAsync(api, updatedToValue, update);

        // Assert
        await AssertManualAndBankAsync(fixture, api, createdWithValue, expected, expected);
        await AssertManualAndBankAsync(fixture, api, updatedToValue, expected, expected);
    }

    /// <summary>
    ///     (EN) A `BalanceManual` or `BalanceBank` outside decimal(18,2), including one PostgreSQL would round out of it,
    ///     answers 400 keyed by that field on create and on update, and writes nothing.<br />
    ///     (VI) `BalanceManual` hoặc `BalanceBank` ngoài miền decimal(18,2), kể cả giá trị PostgreSQL làm tròn ra ngoài miền,
    ///     trả 400 theo đúng field khi tạo và sửa, và không ghi gì.
    /// </summary>
    [Theory]
    [InlineData("BalanceManual", "10000000000000000")]
    [InlineData("BalanceManual", "-10000000000000000")]
    [InlineData("BalanceManual", "9999999999999999.995")]
    [InlineData("BalanceBank", "10000000000000000")]
    [InlineData("BalanceBank", "-10000000000000000")]
    [InlineData("BalanceBank", "-9999999999999999.995")]
    public async Task Create_And_Update_Should_Return_400_And_Write_Nothing_When_A_Balance_Is_Out_Of_Range(
        string field, string value)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("balance-range-rejected");
        var form = TransactionForm(await api.CreateAccountAsync("Out of range account"), fixture.Today);
        var seeded = new Dictionary<string, string>(form) { ["BalanceManual"] = "7", ["BalanceBank"] = "8" };
        var id = await CreateAsync(api, seeded);
        var before = await ReadBalancesAsync(fixture, id);
        var createForm = new Dictionary<string, string>(form) { [field] = value };
        var update = UpdateForm(form, id, "Rejected edit");
        update[field] = value;

        // Act
        using var created = await api.PostFormAsync(TransactionRoute, createForm);
        using var updated = await api.PutFormAsync($"{TransactionRoute}/{id}", update);

        // Assert
        await AssertValidationProblemAsync(created, field);
        await AssertValidationProblemAsync(updated, field);
        (await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().CountAsync())).Should().Be(1);
        (await ReadBalancesAsync(fixture, id)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A create that sends `BalanceCompare` succeeds, even with a value the column could not hold or that is not a
    ///     number, leaves the column empty and returns no `balanceCompare`.<br />
    ///     (VI) Tạo giao dịch có gửi `BalanceCompare` vẫn thành công, kể cả giá trị cột không chứa nổi hoặc không phải số,
    ///     cột vẫn trống và phản hồi không có `balanceCompare`.
    /// </summary>
    [Theory]
    [InlineData("955000")]
    [InlineData("100000000000000000000")]
    [InlineData("not-a-number")]
    public async Task Create_Should_Ignore_BalanceCompare_And_Leave_Its_Column_Empty(string balanceCompare)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("balance-compare-create");
        var form = TransactionForm(await api.CreateAccountAsync("Ignored compare account"), fixture.Today);
        form["BalanceCompare"] = balanceCompare;

        // Act
        var created = await ReadJsonAsync(api.PostFormAsync(TransactionRoute, form));

        // Assert
        var id = created.GetProperty("id").GetGuid();
        (await ReadBalanceCompareAsync(fixture, id)).Should().BeNull();
        created.TryGetProperty("balanceCompare", out _).Should().BeFalse();
    }

    /// <summary>
    ///     (EN) An update keeps the stored `BalanceCompare` whether the form sends another value or nothing, and the update
    ///     response, the read by id and the paged list do not return it.<br />
    ///     (VI) Sửa giao dịch giữ `BalanceCompare` đang lưu dù form gửi giá trị khác hay không gửi, và phản hồi sửa, đọc
    ///     theo id, danh sách phân trang đều không trả giá trị này.
    /// </summary>
    [Theory]
    [InlineData("123456")]
    [InlineData("0")]
    [InlineData(null)]
    public async Task Update_Should_Keep_The_Stored_BalanceCompare_And_Never_Return_It(string? balanceCompare)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("balance-compare-update");
        var form = TransactionForm(await api.CreateAccountAsync("Kept compare account"), fixture.Today);
        var id = await CreateAsync(api, form);
        // The column outlives the field, so a value stored by an earlier release is seeded straight into the row.
        await fixture.ExecuteSqlAsync("UPDATE transactions SET balance_compare = 777.25 WHERE id = @id",
            new NpgsqlParameter("id", id));
        var update = UpdateForm(form, id, "Edited description");
        if (balanceCompare is not null) update["BalanceCompare"] = balanceCompare;

        // Act
        var updated = await ReadJsonAsync(api.PutFormAsync($"{TransactionRoute}/{id}", update));

        // Assert
        (await ReadBalancesAsync(fixture, id)).Description.Should().Be("Edited description");
        (await ReadBalanceCompareAsync(fixture, id)).Should().Be(777.25m);
        var byId = await ReadJsonAsync(api.GetAsync($"{TransactionRoute}/{id}"));
        var row = await ReadRowFromPageAsync(api, id);
        foreach (var (source, payload) in new[] { ("update", updated), ("read by id", byId), ("paged list", row) })
            payload.EnumerateObject().Select(property => property.Name).Should()
                .NotContain("balanceCompare", source);
    }

    /// <summary>
    ///     (EN) Up keeps the count, the sum and every stored balance, soft-deleted rows included, leaves the accounts alone,
    ///     adds the two balances empty, makes `balance` nullable, and creates the state table with one row per account at
    ///     most that follows the account delete.<br />
    ///     (VI) Up giữ nguyên số dòng, tổng và từng số dư đang lưu, kể cả dòng đã xóa mềm, không đụng account, thêm hai số dư
    ///     còn trống, cho `balance` được trống, và tạo bảng dấu mỗi account tối đa một dòng, bị xóa theo account.
    /// </summary>
    [Fact]
    public async Task Upgrade_Should_Keep_The_Stored_Balances_And_Add_The_Empty_Balance_Schema()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: PreviousMigrationSuffix);
        var target = fixture.MigrationId(MigrationSuffix);
        var owner = Guid.NewGuid();
        var account = await InsertAccountAsync(fixture, owner);
        await InsertTransactionAsync(fixture, RowId(1), owner, account, 955000.55m);
        await InsertTransactionAsync(fixture, RowId(2), owner, account, 0m);
        await InsertTransactionAsync(fixture, RowId(3), owner, account, -10.25m);
        await InsertTransactionAsync(fixture, RowId(4), owner, account, 42m, SoftDeletedMarker);
        (await ScalarAsync(fixture, BalanceColumnsSql)).Should().Be(PreviousColumns);
        var balancesBefore = await ScalarAsync(fixture, StoredBalancesSql);
        var accountsBefore = await ScalarAsync(fixture, AccountBalancesSql);

        // Act
        await fixture.MigrateAsync(target);

        // Assert
        (await ScalarAsync(fixture, StoredBalancesSql)).Should().Be(balancesBefore);
        (await ScalarAsync(fixture, AccountBalancesSql)).Should().Be(accountsBefore);
        (await ScalarAsync(fixture, BalanceColumnsSql)).Should().Be(UpgradedColumns);
        (await ScalarAsync(fixture, NewBalancesSql)).Should().Be(string.Join(';',
            Enumerable.Range(1, 4).Select(number => $"{RowId(number)}=null/null")));
        (await ScalarAsync(fixture,
            "SELECT count(*)::text FROM pg_indexes WHERE tablename = 'account_balance_states' " +
            "AND indexdef LIKE 'CREATE UNIQUE INDEX%(account_id)'")).Should().Be("1");
        (await ScalarAsync(fixture,
            "SELECT coalesce(string_agg(pg_get_constraintdef(oid), ';'), '') FROM pg_constraint " +
            "WHERE conrelid = 'account_balance_states'::regclass AND contype = 'f'"))
            .Should().Be("FOREIGN KEY (account_id) REFERENCES accounts(id) ON DELETE CASCADE");
    }

    /// <summary>
    ///     (EN) Without an empty balance, Down drops the state table and the two new columns, makes `balance` required
    ///     again and keeps every stored balance.<br />
    ///     (VI) Khi không có số dư trống, Down bỏ bảng dấu và hai cột mới, bắt buộc lại `balance` và giữ mọi số dư đang lưu.
    /// </summary>
    [Fact]
    public async Task Downgrade_Should_Restore_The_Required_Balance_When_No_Balance_Is_Empty()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: MigrationSuffix);
        var owner = Guid.NewGuid();
        var account = await InsertAccountAsync(fixture, owner);
        await InsertTransactionAsync(fixture, RowId(1), owner, account, 955000.55m);
        await InsertTransactionAsync(fixture, RowId(2), owner, account, -10.25m, SoftDeletedMarker);
        await fixture.ExecuteSqlAsync("UPDATE transactions SET balance_manual = 5.5, balance_bank = 6.5");
        var balancesBefore = await ScalarAsync(fixture, StoredBalancesSql);

        // Act
        var target = fixture.MigrationId(MigrationSuffix);
        await fixture.MigrateAsync(fixture.MigrationId(PreviousMigrationSuffix));

        // Assert
        (await fixture.ReadAsync(database => database.Database.GetAppliedMigrationsAsync())).Should().NotContain(target);
        (await ScalarAsync(fixture, BalanceColumnsSql)).Should().Be(PreviousColumns);
        (await ScalarAsync(fixture, StateTableSql)).Should().BeEmpty();
        (await ScalarAsync(fixture, StoredBalancesSql)).Should().Be(balancesBefore);
    }

    /// <summary>
    ///     (EN) With an empty balance, also on a soft-deleted row, Down is refused by PostgreSQL and changes nothing: the
    ///     migration stays applied, the schema stays upgraded and no value is filled in.<br />
    ///     (VI) Khi còn số dư trống, kể cả trên dòng đã xóa mềm, PostgreSQL từ chối Down và không đổi gì: migration vẫn được
    ///     ghi nhận, schema vẫn ở bản mới và không giá trị nào bị điền vào.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(SoftDeletedMarker)]
    public async Task Downgrade_Should_Be_Refused_And_Change_Nothing_When_A_Balance_Is_Empty(string? isDeleted)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(targetMigration: MigrationSuffix);
        var owner = Guid.NewGuid();
        var account = await InsertAccountAsync(fixture, owner);
        await InsertTransactionAsync(fixture, RowId(1), owner, account, 955000.55m);
        await InsertTransactionAsync(fixture, RowId(2), owner, account, null, isDeleted);
        await fixture.ExecuteSqlAsync("UPDATE transactions SET balance_manual = 5.5, balance_bank = 6.5");
        var balancesBefore = await ScalarAsync(fixture, StoredBalancesSql);
        var newBalancesBefore = await ScalarAsync(fixture, NewBalancesSql);
        var appliedBefore = (await fixture.ReadAsync(database => database.Database.GetAppliedMigrationsAsync())).ToList();

        // Act
        Func<Task> downgrade = () => fixture.MigrateAsync(fixture.MigrationId(PreviousMigrationSuffix));

        // Assert
        (await downgrade.Should().ThrowAsync<PostgresException>()).Which.SqlState
            .Should().Be(PostgresErrorCodes.NotNullViolation);
        (await fixture.ReadAsync(database => database.Database.GetAppliedMigrationsAsync())).Should()
            .Equal(appliedBefore);
        (await ScalarAsync(fixture, BalanceColumnsSql)).Should().Be(UpgradedColumns);
        (await ScalarAsync(fixture, StateTableSql)).Should().Be("account_balance_states");
        (await ScalarAsync(fixture, StoredBalancesSql)).Should().Be(balancesBefore);
        (await ScalarAsync(fixture, NewBalancesSql)).Should().Be(newBalancesBefore);
    }

    private static Dictionary<string, string> TransactionForm(Guid accountId, DateTime date) => new()
    {
        ["AccountId"] = accountId.ToString(),
        ["TransactionDate"] = date.ToString("O", CultureInfo.InvariantCulture),
        ["RevenueAmount"] = "0", ["SpentAmount"] = "10",
        ["CategoryType"] = "Expense", ["Description"] = "Balance contract transaction"
    };

    private static Dictionary<string, string> UpdateForm(Dictionary<string, string> form, Guid id, string description) =>
        new(form) { ["Id"] = id.ToString(), ["Description"] = description };

    private static async Task<Guid> CreateAsync(BackendFinanceClient api, Dictionary<string, string> form) =>
        (await ReadJsonAsync(api.PostFormAsync(TransactionRoute, form))).GetProperty("id").GetGuid();

    private static async Task PutAsync(BackendFinanceClient api, Guid id, Dictionary<string, string> form) =>
        await ReadJsonAsync(api.PutFormAsync($"{TransactionRoute}/{id}", form));

    private static async Task<JsonElement> ReadJsonAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, content);
        using var document = JsonDocument.Parse(content);
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> ReadRowFromPageAsync(BackendFinanceClient api, Guid id)
    {
        var page = await ReadJsonAsync(api.PostJsonAsync($"{TransactionRoute}/filter",
            new { pagination = new { pageIndex = 1, pageSize = 50 } }));
        return page.GetProperty("data").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == id);
    }

    private static async Task AssertManualAndBankAsync(Thm3PostgresFixture fixture, BackendFinanceClient api, Guid id,
        decimal manual, decimal bank)
    {
        var stored = await ReadBalancesAsync(fixture, id);
        stored.BalanceManual.Should().Be(manual);
        stored.BalanceBank.Should().Be(bank);
        stored.Balance.Should().BeNull("neither of them is the system balance");
        var byId = await ReadJsonAsync(api.GetAsync($"{TransactionRoute}/{id}"));
        var row = await ReadRowFromPageAsync(api, id);
        foreach (var payload in new[] { byId, row })
        {
            payload.GetProperty("balanceManual").GetDecimal().Should().Be(manual);
            payload.GetProperty("balanceBank").GetDecimal().Should().Be(bank);
        }
    }

    private static async Task AssertValidationProblemAsync(HttpResponseMessage response, string field)
    {
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, content);
        response.Content.Headers.ContentType?.MediaType.Should().Be(ProblemMediaType, content);
        using var json = JsonDocument.Parse(content);
        json.RootElement.GetProperty("errors").EnumerateObject().Select(error => error.Name)
            .Should().Equal(field);
    }

    private static Task<decimal?> ReadBalanceCompareAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters()
            .Where(transaction => transaction.Id == id)
            .Select(transaction => transaction.BalanceCompare)
            .SingleAsync());

    private static async Task<StoredBalances> ReadBalancesAsync(Thm3PostgresFixture fixture, Guid id)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT balance, balance_manual, balance_bank, description FROM transactions WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the transaction must be durable");
        return new StoredBalances(Amount(0), Amount(1), Amount(2), reader.IsDBNull(3) ? null : reader.GetString(3));

        decimal? Amount(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDecimal(ordinal);
    }

    private static async Task<Guid> InsertAccountAsync(Thm3PostgresFixture fixture, Guid owner)
    {
        var id = Guid.NewGuid();
        await fixture.ExecuteSqlAsync(
            "INSERT INTO accounts (id, user_id, name, type, currency, initial_balance, current_balance, is_active) " +
            "VALUES (@id, @owner, 'Balance account', 0, 'VND', 100, 250, true)",
            new NpgsqlParameter("id", id), new NpgsqlParameter("owner", owner));
        return id;
    }

    private static Task<int> InsertTransactionAsync(Thm3PostgresFixture fixture, Guid id, Guid owner, Guid accountId,
        decimal? balance, string? isDeleted = null) =>
        fixture.ExecuteSqlAsync(
            "INSERT INTO transactions (id, user_id, account_id, transaction_date, is_deleted, revenue_amount, " +
            "spent_amount, balance, category_type, sync_misa, sync_sms, vn) " +
            "VALUES (@id, @owner, @account, TIMESTAMP '2026-03-10 01:00:00', @deleted, 0, 10, @balance, 0, false, " +
            "false, false)",
            new NpgsqlParameter("id", id), new NpgsqlParameter("owner", owner),
            new NpgsqlParameter("account", accountId),
            new NpgsqlParameter("deleted", NpgsqlDbType.Text) { Value = (object?)isDeleted ?? DBNull.Value },
            new NpgsqlParameter("balance", NpgsqlDbType.Numeric) { Value = (object?)balance ?? DBNull.Value });

    private static async Task<string> ScalarAsync(Thm3PostgresFixture fixture, string sql)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static Guid RowId(int number) => new($"00000000-0000-0000-0000-{number:D12}");

    private sealed record StoredBalances(decimal? Balance, decimal? BalanceManual, decimal? BalanceBank,
        string? Description);
}
