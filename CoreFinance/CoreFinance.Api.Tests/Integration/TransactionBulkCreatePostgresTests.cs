using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CoreFinance.Api.BackgroundServices;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Tests.Shared.Helpers;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the bulk create of transactions: a batch is written as a whole with a No per
///     business day and one recalculation mark, and a rejected batch writes no transaction and no mark.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho tạo giao dịch theo lô: lô được ghi trọn gói với No theo từng ngày nghiệp
///     vụ và một dấu tính lại, còn lô bị từ chối không ghi giao dịch hay dấu nào.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class TransactionBulkCreatePostgresTests
{
    private const string TransactionRoute = "/api/Transaction";
    private const string BulkRoute = "/api/Transaction/bulk";
    private const string ValidDate = "2026-03-10T09:00:00";

    // ------------------------------------------------------------------ success

    /// <summary>
    ///     (EN) The ids follow the rows, No continues after the existing rows of each business day, identical rows are both
    ///     created, client userId, no, balance and unknown properties are ignored, and the one mark starts at the earliest
    ///     date of the batch.<br />
    ///     (VI) Id theo đúng thứ tự dòng, No nối sau các dòng đã có của từng ngày nghiệp vụ, hai dòng giống nhau đều được
    ///     tạo, userId, no, balance và trường lạ của client bị bỏ qua, và một dấu duy nhất bắt đầu từ ngày sớm nhất của lô.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Create_Every_Row_In_Order_With_A_No_Per_Business_Day_And_One_Mark()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-success");
        var accountId = await api.CreateAccountAsync("Bulk account");
        var otherId = await api.CreateAccountAsync("Other bulk account");
        await CreateSingleAsync(api, accountId, "2026-03-10T02:00:00", no: 7);
        await CreateSingleAsync(api, accountId, "2026-03-10T17:00:00", no: 1000);
        await CreateSingleAsync(api, otherId, ValidDate, no: 3000);
        var twin = Row(ValidDate, "twin");
        var withClientValues = Row("2026-03-08T09:00:00", "ignored values");
        withClientValues["userId"] = "not a guid";
        withClientValues["no"] = "not a number";
        withClientValues["balance"] = "not a number";
        withClientValues["unknown"] = new { nested = true };
        withClientValues["categoryType"] = 1;
        var full = Row("2026-03-09T17:00:00", "full");
        full["accountId"] = Guid.Empty;
        full["userId"] = Guid.NewGuid();
        full["no"] = 999;
        full["balance"] = 123456;
        full["importFrom"] = "statement.csv";
        full["balanceBank"] = 5.5m;
        full["balanceManual"] = 6.5m;
        var pascalCase = new Dictionary<string, object?>
        {
            ["AccountId"] = accountId, ["TransactionDate"] = "2026-03-08T01:00:00", ["SpentAmount"] = 3,
            ["CategoryType"] = "Expense", ["Description"] = "pascal case"
        };

        // Act
        var reply = await ReplyAsync(api.PostJsonAsync(BulkRoute,
            new { AccountId = accountId, Items = new object[] { twin, withClientValues, full, twin, pascalCase } }));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        reply.Json.EnumerateObject().Select(property => property.Name).Should().Equal("ids");
        var ids = Ids(reply);
        ids.Should().HaveCount(5).And.OnlyHaveUniqueItems();
        var rows = await ReadAsync(fixture, ids);
        rows.Select(row => (row.Description, row.No)).Should().Equal(
            ("twin", 8d), ("ignored values", 1d), ("full", 9d), ("twin", 10d), ("pascal case", 2d));
        rows.Should().OnlyContain(row => row.AccountId == accountId && row.UserId == api.UserId && row.Balance == null);
        (rows[2].ImportFrom, rows[2].BalanceBank, rows[2].BalanceManual).Should().Be(("statement.csv", 5.5m, 6.5m));
        (await CountAsync(fixture)).Should().Be(8);
        var mark = (await MarksAsync(fixture, accountId)).Should().ContainSingle().Subject;
        mark.Status.Should().Be(BalanceRecalculationStatus.Pending);
        mark.RecalculateFrom.Should().Be(new DateTime(2026, 3, 8, 1, 0, 0));
    }

    /// <summary>
    ///     (EN) A date with an offset or Z is stored as UTC and a date without offset as sent, and No follows the business
    ///     day of the stored value.<br />
    ///     (VI) Ngày có offset hoặc Z được lưu theo UTC, ngày không offset giữ nguyên, và No theo ngày nghiệp vụ của giá trị
    ///     đã lưu.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Store_Offset_Dates_As_Utc_And_Keep_Dates_Without_Offset()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-dates");
        var accountId = await api.CreateAccountAsync("Dated account");

        // Act
        var reply = await PostBulkAsync(api, accountId,
            Row("2026-03-10T05:00:00+07:00"), Row("2026-03-10T05:00:00Z"), Row("2026-03-10T05:00:00"),
            Row("2026-03-10T23:00:00-05:00"));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        var rows = await ReadAsync(fixture, Ids(reply));
        rows.Select(row => (row.Date, row.No)).Should().Equal(
            (new DateTime(2026, 3, 9, 22, 0, 0), 1d), (new DateTime(2026, 3, 10, 5, 0, 0), 2d),
            (new DateTime(2026, 3, 10, 5, 0, 0), 3d), (new DateTime(2026, 3, 11, 4, 0, 0), 1d));
    }

    /// <summary>
    ///     (EN) After the recalculation every balance equals the hand computed one: time first, then No, so rows of the
    ///     batch go after the existing row of the same instant and keep their row order.<br />
    ///     (VI) Sau khi tính lại, mọi số dư bằng số tính tay: theo thời điểm rồi tới No, nên dòng của lô đứng sau dòng đã có
    ///     cùng thời điểm và giữ thứ tự dòng.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Give_Every_Row_The_Hand_Computed_Balance_After_Recalculation()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("bulk-balance");
        // The account starts at 1,000,000.
        var accountId = await api.CreateAccountAsync("Balance account");
        var firstExisting = await CreateSingleAsync(api, accountId, "2026-03-01T09:00:00", spent: 0, revenue: 100);
        var lastExisting = await CreateSingleAsync(api, accountId, "2026-03-03T09:00:00", spent: 50);
        await RunRecalculationAsync(fixture, clock);

        // Act
        var reply = await PostBulkAsync(api, accountId,
            Row("2026-03-03T09:00:00", spent: 30), Row("2026-03-02T09:00:00", spent: 0, revenue: 500),
            Row("2026-03-02T09:00:00", spent: 200), Row("2026-03-01T08:00:00", spent: 10));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        await RunRecalculationAsync(fixture, clock);

        // Assert
        var rows = await ReadAsync(fixture, [.. Ids(reply), firstExisting, lastExisting]);
        rows.Select(row => row.Balance).Should()
            .Equal(1_000_310m, 1_000_590m, 1_000_390m, 999_990m, 1_000_090m, 1_000_340m);
        (await fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters()
                .Where(account => account.Id == accountId).Select(account => account.CurrentBalance).SingleAsync()))
            .Should().Be(1_000_310m);
    }

    // ------------------------------------------------------------------ rejections

    /// <summary>
    ///     (EN) A batch of no usable size, or with an unreadable account id, answers 400 and writes nothing.<br />
    ///     (VI) Lô sai kích thước, hoặc có account id không đọc được, trả 400 và không ghi gì.
    /// </summary>
    [Theory]
    [InlineData("empty", "items")]
    [InlineData("omitted", "items")]
    [InlineData("501 rows", "items")]
    [InlineData("null items", null)]
    [InlineData("unreadable accountId", null)]
    public async Task Bulk_Should_Answer_400_And_Write_Nothing_When_The_Envelope_Is_Wrong(string name, string? key)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-envelope");
        var accountId = await api.CreateAccountAsync("Envelope account");
        object body = name switch
        {
            "empty" => new { accountId, items = Array.Empty<object>() },
            "omitted" => new { accountId },
            "501 rows" => new { accountId, items = Enumerable.Range(0, 501).Select(_ => Row(ValidDate)).ToArray() },
            "null items" => new { accountId, items = (object?)null },
            _ => new { accountId = "not a guid", items = new[] { Row(ValidDate) } }
        };

        // Act
        var reply = await ReplyAsync(api.PostJsonAsync(BulkRoute, body));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.BadRequest, $"{name}: {reply.Raw}");
        if (key != null) ErrorKeys(reply).Should().Equal(key);
        await AssertNothingWrittenAsync(fixture);
    }

    /// <summary>
    ///     (EN) Invalid, unreadable and missing values of many rows come back in one 400 keyed by row and JSON name, one
    ///     message each and without the value sent, also when a row is before InitDate.<br />
    ///     (VI) Giá trị sai, không đọc được và thiếu của nhiều dòng trả về trong một lỗi 400 theo dòng và tên JSON, mỗi key
    ///     một thông báo và không lặp lại giá trị đã gửi, kể cả khi có dòng trước InitDate.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Report_Every_Bad_Row_And_Field_In_One_400()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-rows");
        var accountId = await api.CreateAccountAsync("Row error account");
        var otherId = await api.CreateAccountAsync("Other row account");
        await SetInitDateAsync(fixture, accountId, new DateOnly(2026, 3, 1));
        var rows = new object?[]
        {
            Row(ValidDate),
            With(Row(ValidDate), "spentAmount", -1),
            null,
            With(Row(ValidDate), "accountId", otherId),
            With(Row("31/12/2026-zzsent"), "revenueAmount", "zzsent-amount"),
            With(Row(ValidDate), "categoryType", "zzsent-type"),
            5,
            new { spentAmount = 1 },
            Row("2026-02-01T09:00:00"),
            With(Row(ValidDate), "accountId", "zzsent-account"),
            With(With(Row(ValidDate), "spentAmount", null), "categoryType", 99)
        };

        // Act
        var reply = await PostBulkAsync(api, accountId, rows);

        // Assert
        reply.Status.Should().Be(HttpStatusCode.BadRequest, reply.Raw);
        ErrorKeys(reply).Should().BeEquivalentTo("items[1].spentAmount", "items[2]", "items[3].accountId",
            "items[4].revenueAmount", "items[4].transactionDate", "items[5].categoryType", "items[6]",
            "items[7].transactionDate", "items[9].accountId", "items[10].spentAmount", "items[10].categoryType");
        foreach (var error in reply.Json.GetProperty("errors").EnumerateObject())
            error.Value.GetArrayLength().Should().Be(1, error.Name);
        reply.Raw.Should().NotContain("zzsent");
        await AssertNothingWrittenAsync(fixture);
    }

    /// <summary>
    ///     (EN) Values the columns cannot store come back in one 400 by row and field and nothing is written, while a row at
    ///     those limits is stored.<br />
    ///     (VI) Giá trị mà cột không lưu được trả về trong một lỗi 400 theo dòng và trường, không ghi gì, còn dòng đúng bằng
    ///     giới hạn thì được lưu.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Refuse_Values_The_Columns_Cannot_Store_And_Keep_Values_At_The_Limit()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-limits");
        var accountId = await api.CreateAccountAsync("Limit account");
        var description = new string('x', 500);
        var atLimit = With(Row(ValidDate, description, spent: 9999999999999999.99m), "usedPercent", 999.99m);

        // Act
        var rejected = await PostBulkAsync(api, accountId, atLimit, Row(ValidDate, description + "x"),
            Row(ValidDate, spent: 10000000000000000m), With(Row(ValidDate), "usedPercent", 1000m),
            Row(ValidDate, "a\0b"));

        // Assert
        rejected.Status.Should().Be(HttpStatusCode.BadRequest, rejected.Raw);
        ErrorKeys(rejected).Should()
            .BeEquivalentTo("items[1].description", "items[2].spentAmount", "items[3].usedPercent",
                "items[4].description");
        await AssertNothingWrittenAsync(fixture);

        // Act
        var accepted = await PostBulkAsync(api, accountId, atLimit);

        // Assert
        accepted.Status.Should().Be(HttpStatusCode.OK, accepted.Raw);
        var id = Ids(accepted).Should().ContainSingle().Subject;
        var stored = await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.Id == id)
            .Select(row => new { row.Description, row.SpentAmount, row.UsedPercent })
            .SingleAsync());
        stored.Should().Be(new
            { Description = (string?)description, SpentAmount = 9999999999999999.99m, UsedPercent = (decimal?)999.99m });
    }

    /// <summary>
    ///     (EN) Errors are not cut off at the framework limit of 200 model errors.<br />
    ///     (VI) Lỗi không bị cắt ở giới hạn 200 model error của framework.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Report_Every_Bad_Row_Of_A_Large_Batch()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-many-errors");
        var accountId = await api.CreateAccountAsync("Many errors account");

        // Act
        var reply = await PostBulkAsync(api, accountId,
            Enumerable.Range(0, 250).Select(_ => (object?)Row(ValidDate, spent: -1)).ToArray());

        // Assert
        reply.Status.Should().Be(HttpStatusCode.BadRequest, reply.Raw);
        ErrorKeys(reply).Should()
            .BeEquivalentTo(Enumerable.Range(0, 250).Select(index => $"items[{index}].spentAmount"));
        await AssertNothingWrittenAsync(fixture);
    }

    /// <summary>
    ///     (EN) A missing, a foreign and a deleted account give the same single error on accountId, without row errors and
    ///     without the InitDate of the foreign account.<br />
    ///     (VI) Account không tồn tại, của người khác và đã xóa cho cùng một lỗi duy nhất trên accountId, không kèm lỗi dòng
    ///     và không lộ InitDate của account người khác.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_The_Same_400_For_Every_Unreachable_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-owner");
        using var other = await fixture.LoginAsync("bulk-foreign");
        var foreignId = await other.CreateAccountAsync("Foreign account");
        await SetInitDateAsync(fixture, foreignId, new DateOnly(2026, 6, 1));
        var deletedId = await api.CreateAccountAsync("Deleted account");
        using (var deleted = await api.DeleteAsync($"/api/Account/{deletedId}"))
            deleted.StatusCode.Should().Be(HttpStatusCode.OK);
        var errors = new List<string>();

        foreach (var (name, accountId) in new[]
                     { ("missing", Guid.NewGuid()), ("foreign", foreignId), ("deleted", deletedId) })
        {
            // Act
            var reply = await PostBulkAsync(api, accountId, Row(ValidDate), Row(ValidDate, spent: -1), null);

            // Assert
            reply.Status.Should().Be(HttpStatusCode.BadRequest, $"{name}: {reply.Raw}");
            ErrorKeys(reply).Should().Equal(["accountId"], name);
            reply.Raw.Should().NotContain("2026-06-01", name);
            errors.Add(reply.Json.GetProperty("errors").GetRawText());
        }

        errors.Distinct().Should().ContainSingle("a foreign account must not be told from a missing one");
        var omitted = await ReplyAsync(api.PostJsonAsync(BulkRoute, new { items = new[] { Row(ValidDate) } }));
        omitted.Status.Should().Be(HttpStatusCode.BadRequest, omitted.Raw);
        await AssertNothingWrittenAsync(fixture);
    }

    /// <summary>
    ///     (EN) Rows before InitDate answer 409 with the code, the message and the indexes of all of them; the boundary is
    ///     the UTC+7 business day of the value converted to UTC.<br />
    ///     (VI) Dòng trước InitDate trả 409 kèm mã, thông báo và chỉ số của tất cả; ranh giới là ngày nghiệp vụ UTC+7 của giá
    ///     trị đã đổi về UTC.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_409_With_Every_Row_Before_InitDate()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-init-date");
        var accountId = await api.CreateAccountAsync("Init date account");
        await SetInitDateAsync(fixture, accountId, new DateOnly(2026, 5, 10));

        // Act
        var reply = await PostBulkAsync(api, accountId,
            Row("2026-05-09T17:00:00"), Row("2026-05-09T16:59:59"), Row("2026-05-12T09:00:00"),
            Row("2026-05-09T23:59:59+07:00"), Row("2026-05-10T00:00:00+07:00"));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.Conflict, reply.Raw);
        reply.Json.EnumerateObject().Select(property => property.Name).Should()
            .BeEquivalentTo("code", "message", "rowIndexes");
        reply.Json.GetProperty("code").GetString().Should().Be("transaction_before_init_date");
        reply.Json.GetProperty("message").GetString().Should().Contain("2026-05-10");
        reply.Json.GetProperty("rowIndexes").EnumerateArray().Select(index => index.GetInt32()).Should().Equal(1, 3);
        await AssertNothingWrittenAsync(fixture);
    }

    /// <summary>
    ///     (EN) While another writer holds the account lock, a batch answers 409 account_busy, but a batch of wrong size is
    ///     refused without waiting for the lock.<br />
    ///     (VI) Khi bên ghi khác đang giữ khóa account, lô trả 409 account_busy, còn lô sai kích thước bị từ chối mà không
    ///     chờ khóa.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_409_Account_Busy_When_The_Account_Lock_Is_Held()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-busy");
        var accountId = await api.CreateAccountAsync("Busy bulk account");
        await using var connection = await fixture.OpenConnectionAsync();
        // The lock every write of the account takes; it is released when this transaction ends.
        await using var holder = await connection.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))",
                         connection, holder))
        {
            hold.Parameters.AddWithValue("key", $"account:{api.UserId:N}:{accountId:N}");
            await hold.ExecuteNonQueryAsync();
        }

        // Act
        var oversized = await PostBulkAsync(api, accountId);
        var busy = await PostBulkAsync(api, accountId, Row(ValidDate));

        // Assert
        oversized.Status.Should().Be(HttpStatusCode.BadRequest, oversized.Raw);
        busy.Status.Should().Be(HttpStatusCode.Conflict, busy.Raw);
        busy.Json.GetProperty("code").GetString().Should().Be("account_busy");
        await AssertNothingWrittenAsync(fixture);
    }

    /// <summary>
    ///     (EN) Without a token the batch answers 401, and with a signed token without a usable owner claim 403.<br />
    ///     (VI) Không có token thì lô trả 401, token đã ký nhưng không có claim owner dùng được thì trả 403.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_401_Or_403_And_Write_Nothing_Without_An_Owner()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-sign-in");
        var accountId = await api.CreateAccountAsync("Signed account");
        using var anonymous = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        foreach (var (name, token, expected) in new (string, string?, HttpStatusCode)[]
                 {
                     ("no token", null, HttpStatusCode.Unauthorized),
                     ("no owner claim", SignToken(null), HttpStatusCode.Forbidden),
                     ("malformed owner", SignToken("not-a-guid"), HttpStatusCode.Forbidden),
                     ("empty owner", SignToken(Guid.Empty.ToString()), HttpStatusCode.Forbidden)
                 })
        {
            anonymous.DefaultRequestHeaders.Authorization = token == null ? null : ExternalBackend.Bearer(token);

            // Act
            using var response = await anonymous.PostAsJsonAsync(BulkRoute,
                new { accountId, items = new[] { Row(ValidDate) } });

            // Assert
            response.StatusCode.Should().Be(expected, name);
        }

        await AssertNothingWrittenAsync(fixture);
    }

    /// <summary>
    ///     (EN) When the recalculation mark cannot be written, no row of the batch stays.<br />
    ///     (VI) Khi không ghi được dấu tính lại thì không dòng nào của lô được giữ lại.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Keep_No_Row_When_The_Mark_Cannot_Be_Written()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("bulk-atomic");
        var accountId = await api.CreateAccountAsync("Atomic account");
        await fixture.ExecuteSqlAsync("""
            CREATE FUNCTION reject_mark() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'mark rejected'; END $$;
            CREATE TRIGGER reject_mark BEFORE INSERT ON account_balance_states
            FOR EACH ROW EXECUTE FUNCTION reject_mark();
            """);

        // Act
        HttpStatusCode? status = null;
        try
        {
            status = (await PostBulkAsync(api, accountId, Row(ValidDate), Row(ValidDate))).Status;
        }
        catch (DbUpdateException)
        {
            // The test server hands an unhandled exception to the client instead of answering 500.
        }

        // Assert
        status.Should().NotBe(HttpStatusCode.OK);
        await AssertNothingWrittenAsync(fixture);
    }

    // ------------------------------------------------------------------ requests

    private static Dictionary<string, object?> Row(string date, string description = "bulk row", decimal spent = 10m,
        decimal revenue = 0m) => new()
    {
        ["transactionDate"] = date,
        ["spentAmount"] = spent,
        ["revenueAmount"] = revenue,
        ["categoryType"] = spent != 0m ? "Expense" : "Income",
        ["description"] = description
    };

    private static Dictionary<string, object?> With(Dictionary<string, object?> row, string name, object? value)
    {
        row[name] = value;
        return row;
    }

    private static Task<Reply> PostBulkAsync(BackendFinanceClient api, Guid accountId, params object?[] items) =>
        ReplyAsync(api.PostJsonAsync(BulkRoute, new { accountId, items }));

    private static async Task<Guid> CreateSingleAsync(BackendFinanceClient api, Guid accountId, string date,
        double? no = null, decimal spent = 10m, decimal revenue = 0m)
    {
        var form = new Dictionary<string, string>
        {
            ["AccountId"] = accountId.ToString(),
            ["TransactionDate"] = date,
            ["SpentAmount"] = spent.ToString(CultureInfo.InvariantCulture),
            ["RevenueAmount"] = revenue.ToString(CultureInfo.InvariantCulture),
            ["CategoryType"] = spent != 0m ? "Expense" : "Income"
        };
        // Form values are parsed with the current culture of the in-process host.
        if (no is { } number) form["No"] = number.ToString(CultureInfo.CurrentCulture);
        using var response = await api.PostFormAsync(TransactionRoute, form);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await BackendFinanceClient.IdOf(response);
    }

    private static string SignToken(string? ownerClaim)
    {
        var claims = new List<Claim> { new("name", "Unusable owner") };
        if (ownerClaim != null) claims.Add(new Claim("nameid", ownerClaim));
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ExternalBackend.Require("TIHOMO_TEST_JWT_SECRET")));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            ExternalBackend.Require("TIHOMO_TEST_JWT_ISSUER"), ExternalBackend.Require("TIHOMO_TEST_JWT_AUDIENCE"),
            claims, now.AddMinutes(-1), now.AddMinutes(10),
            new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
    }

    // ------------------------------------------------------------------ replies

    private sealed record Reply(HttpStatusCode Status, string Raw, JsonElement Json);

    private static async Task<Reply> ReplyAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var raw = await response.Content.ReadAsStringAsync();
        JsonElement json = default;
        if (response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.Ordinal) == true)
        {
            using var document = JsonDocument.Parse(raw);
            json = document.RootElement.Clone();
        }

        return new Reply(response.StatusCode, raw, json);
    }

    private static Guid[] Ids(Reply reply) =>
        reply.Json.GetProperty("ids").EnumerateArray().Select(id => id.GetGuid()).ToArray();

    private static string[] ErrorKeys(Reply reply) =>
        reply.Json.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToArray();

    // ------------------------------------------------------------------ database

    private sealed record StoredRow(Guid Id, Guid AccountId, Guid UserId, DateTime Date, double No, string? Description,
        decimal? Balance, string? ImportFrom, decimal? BalanceBank, decimal? BalanceManual);

    // The rows in the order of the ids.
    private static async Task<StoredRow[]> ReadAsync(Thm3PostgresFixture fixture, Guid[] ids)
    {
        var rows = await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => ids.Contains(row.Id))
            .Select(row => new StoredRow(row.Id, row.AccountId!.Value, row.UserId!.Value, row.TransactionDate,
                row.No!.Value, row.Description, row.Balance, row.ImportFrom, row.BalanceBank, row.BalanceManual))
            .ToDictionaryAsync(row => row.Id));
        return ids.Select(id => rows[id]).ToArray();
    }

    private static Task<int> CountAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().CountAsync());

    private static Task<List<AccountBalanceState>> MarksAsync(Thm3PostgresFixture fixture, Guid accountId) =>
        fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters().AsNoTracking()
            .Where(mark => mark.AccountId == accountId).ToListAsync());

    // For databases that held no transaction before the rejected request.
    private static async Task AssertNothingWrittenAsync(Thm3PostgresFixture fixture)
    {
        (await CountAsync(fixture)).Should().Be(0);
        (await fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters().CountAsync()))
            .Should().Be(0);
    }

    private static Task<int> SetInitDateAsync(Thm3PostgresFixture fixture, Guid accountId, DateOnly initDate) =>
        fixture.ExecuteSqlAsync("UPDATE accounts SET init_date = @initDate WHERE id = @id",
            new NpgsqlParameter("initDate", initDate), new NpgsqlParameter("id", accountId));

    // ------------------------------------------------------------------ recalculation

    // Past the quiet time of the marks, then one pass of the real worker, without its polling loop.
    private static Task RunRecalculationAsync(Thm3PostgresFixture fixture, TestClock clock)
    {
        clock.Advance(TimeSpan.FromSeconds(11));
        return ActivatorUtilities.CreateInstance<BalanceRecalculationWorker>(fixture.Factory.Services)
            .RunOnceAsync(CancellationToken.None);
    }

    // Only the current time is controlled: timers stay real.
    private sealed class TestClock : TimeProvider
    {
        private long _utcTicks = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
    }
}
