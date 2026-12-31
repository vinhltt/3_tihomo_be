using System.Globalization;
using System.Net;
using System.Text.Json;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Constants;
using Npgsql;
using NpgsqlTypes;
using static CoreFinance.Api.Tests.Integration.BalanceLockWritePathPostgresTests;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the credit limit contract: the limit inputs the API takes and returns, the
///     AvailableLimit of a client that a credit card never stores, the recalculation marks of a changed input and the
///     refusals of a locked account. The computed values themselves are not asserted here.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho contract hạn mức tín dụng: các đầu vào hạn mức API nhận và trả,
///     AvailableLimit của client mà thẻ tín dụng không bao giờ lưu, dấu tính lại khi đổi đầu vào và các lần từ chối của
///     account đang khóa. Giá trị được tính không được khẳng định ở đây.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class CreditLimitContractPostgresTests
{
    private const string AccountRoute = "/api/Account";
    private const string TransactionRoute = "/api/Transaction";
    private const string BulkRoute = "/api/Transaction/bulk";
    private const string AccountLocked = "account_has_locked_transactions";

    // The largest value of decimal(18,2), one step over it, and a value far past every numeric column.
    private const string StorageLimit = "9999999999999999.99";
    private const string OverStorageLimit = "10000000000000000";
    private const string FarOverStorageLimit = "100000000000000000000";

    private const string RowDay = "2026-03-09T20:00:00";
    private static readonly DateTime RowDate = new(2026, 3, 9, 20, 0, 0);

    // ------------------------------------------------------------------ account create

    /// <summary>
    ///     (EN) A new credit card stores CreditLimit and takes CreditLimit plus InitialBalance as AvailableLimit, empty
    ///     without CreditLimit, whatever the request sends; the answer and the read carry both.<br />
    ///     (VI) Thẻ tín dụng mới lưu CreditLimit và lấy CreditLimit cộng InitialBalance làm AvailableLimit, để trống khi
    ///     không có CreditLimit, request gửi gì cũng vậy; phản hồi và lần đọc đều trả cả hai.
    /// </summary>
    [Theory]
    [InlineData("50000000", "-2000000", "123", "48000000")]
    [InlineData("0", "1000000", null, "1000000")]
    [InlineData(null, "1000000", "123", null)]
    [InlineData("50000000", "0", FarOverStorageLimit, "50000000")]
    [InlineData(StorageLimit, "0", null, StorageLimit)]
    public async Task Create_Card_Should_Compute_AvailableLimit_From_CreditLimit_And_InitialBalance(
        string? creditLimit, string initialBalance, string? sentAvailable, string? expected)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-card-create");

        // Act
        var reply = await SendAsync(api.PostFormAsync(AccountRoute,
            AccountForm("CreditCard", initialBalance, ("CreditLimit", creditLimit),
                ("AvailableLimit", sentAvailable))));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        var answer = Json(reply.Body);
        var id = answer.GetProperty("id").GetGuid();
        var stored = await AccountAsync(fixture, id);
        stored.CreditLimit.Should().Be(Number(creditLimit));
        stored.AvailableLimit.Should().Be(Number(expected));
        NumberOf(answer, "creditLimit").Should().Be(Number(creditLimit));
        NumberOf(answer, "availableLimit").Should().Be(Number(expected));
    }

    /// <summary>
    ///     (EN) A new account of another type stores CreditLimit and keeps the AvailableLimit as sent.<br />
    ///     (VI) Account loại khác mới tạo lưu CreditLimit và giữ AvailableLimit đúng như được gửi.
    /// </summary>
    [Theory]
    [InlineData("Wallet", "123")]
    [InlineData("Bank", null)]
    [InlineData("DebitCard", "123")]
    [InlineData("Cash", "123")]
    public async Task Create_Other_Account_Should_Store_The_Sent_AvailableLimit(string type, string? sentAvailable)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-other-create");

        // Act
        var id = await CreateAccountAsync(api, type, ("CreditLimit", "5000000"), ("AvailableLimit", sentAvailable));

        // Assert
        var stored = await AccountAsync(fixture, id);
        stored.CreditLimit.Should().Be(5000000m);
        stored.AvailableLimit.Should().Be(Number(sentAvailable));
    }

    /// <summary>
    ///     (EN) The account read by id and the account list return CreditLimit.<br />
    ///     (VI) Đọc account theo id và danh sách account đều trả CreditLimit.
    /// </summary>
    [Fact]
    public async Task Account_Reads_Should_Return_CreditLimit()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-account-read");
        var id = await CreateAccountAsync(api, "CreditCard", ("CreditLimit", "1234567.89"));

        // Act
        var single = await GetAsync(api, $"{AccountRoute}/{id}");
        var page = await SendAsync(api.PostJsonAsync($"{AccountRoute}/filter",
            new { pagination = new { pageIndex = 1, pageSize = 10 } }));

        // Assert
        NumberOf(single, "creditLimit").Should().Be(1234567.89m);
        page.Status.Should().Be(HttpStatusCode.OK, page.Body);
        NumberOf(Json(page.Body).GetProperty("data").EnumerateArray().Single(), "creditLimit").Should()
            .Be(1234567.89m);
    }

    // ------------------------------------------------------------------ account range and sum

    /// <summary>
    ///     (EN) A negative CreditLimit, one above decimal(18,2), or a sum with InitialBalance above it answers 400 on
    ///     create and stores nothing.<br />
    ///     (VI) CreditLimit âm, vượt decimal(18,2), hoặc tổng với InitialBalance vượt mức đó trả 400 khi tạo và không lưu
    ///     gì.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", "-0.01", "0")]
    [InlineData("CreditCard", OverStorageLimit, "-1")]
    [InlineData("Wallet", "-1", "0")]
    [InlineData("CreditCard", StorageLimit, "0.01")]
    [InlineData("Wallet", "0.01", StorageLimit)]
    public async Task Create_Should_Answer_400_For_A_CreditLimit_That_Cannot_Be_Stored(string type, string creditLimit,
        string initialBalance)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-create-range");

        // Act
        var reply = await SendAsync(api.PostFormAsync(AccountRoute,
            AccountForm(type, initialBalance, ("CreditLimit", creditLimit))));

        // Assert
        AssertLimitRejected(reply);
        (await fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters().CountAsync())).Should().Be(0);
    }

    /// <summary>
    ///     (EN) A PUT with a CreditLimit that cannot be stored, or whose InitialBalance makes a sum above decimal(18,2)
    ///     with the sent or with the stored CreditLimit, answers 400 and changes nothing.<br />
    ///     (VI) PUT có CreditLimit không lưu được, hoặc InitialBalance làm tổng với CreditLimit được gửi hay đang lưu vượt
    ///     decimal(18,2), trả 400 và không đổi gì.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", "-0.01", "0")]
    [InlineData("CreditCard", OverStorageLimit, "-1")]
    [InlineData("CreditCard", StorageLimit, "0.01")]
    [InlineData("CreditCard", null, "100.01")]
    [InlineData("CreditCard", "", "100.01")]
    [InlineData("Wallet", null, "100.01")]
    public async Task Put_Account_Should_Answer_400_And_Change_Nothing_For_A_CreditLimit_That_Cannot_Be_Stored(
        string type, string? creditLimit, string initialBalance)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-put-range");
        var id = await CreateAccountAsync(api, type, "0", ("CreditLimit", "9999999999999899.99"));
        await ClearMarksAsync(fixture);
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await SendAsync(PutAccountAsync(api, id, type, initialBalance, ("CreditLimit", creditLimit)));

        // Assert
        AssertLimitRejected(reply);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) The sum is checked on the values a PUT stores: a smaller sent CreditLimit replaces a stored one that would
    ///     overflow, and the stored one is accepted when the sum is exactly the storage limit.<br />
    ///     (VI) Tổng được kiểm trên giá trị PUT sẽ lưu: CreditLimit nhỏ hơn được gửi thay cho số đang lưu vốn sẽ làm
    ///     tràn, và số đang lưu được nhận khi tổng vừa đúng giới hạn lưu.
    /// </summary>
    [Theory]
    [InlineData(StorageLimit, "100", "500")]
    [InlineData("9999999999999899.99", null, "100")]
    public async Task Put_Account_Should_Check_The_Sum_On_The_Values_To_Be_Stored(string storedLimit,
        string? sentLimit, string initialBalance)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-put-sum");
        var id = await CreateAccountAsync(api, "CreditCard", "0", ("CreditLimit", storedLimit));

        // Act
        var reply = await SendAsync(PutAccountAsync(api, id, "CreditCard", initialBalance, ("CreditLimit", sentLimit)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        var stored = await AccountAsync(fixture, id);
        stored.CreditLimit.Should().Be(Number(sentLimit ?? storedLimit));
        stored.InitialBalance.Should().Be(Number(initialBalance)!.Value);
    }

    // ------------------------------------------------------------------ CreditLimit on PUT

    /// <summary>
    ///     (EN) A PUT without CreditLimit, or with an empty one, keeps the stored value and marks nothing.<br />
    ///     (VI) PUT không gửi CreditLimit, hoặc gửi trống, giữ số đang lưu và không đánh dấu gì.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", null)]
    [InlineData("CreditCard", "")]
    [InlineData("Wallet", null)]
    public async Task Put_Account_Should_Keep_The_Stored_CreditLimit_When_It_Is_Not_Sent(string type, string? sent)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-put-keep");
        var id = await CreateAccountAsync(api, type, ("CreditLimit", "5000000"));
        await ClearMarksAsync(fixture);

        // Act
        var reply = await SendAsync(PutAccountAsync(api, id, type, "1000000", ("CreditLimit", sent)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        (await AccountAsync(fixture, id)).CreditLimit.Should().Be(5000000m);
        NumberOf(Json(reply.Body), "creditLimit").Should().Be(5000000m);
        (await MarksAsync(fixture)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) A changed CreditLimit, zero and a first entry included, is stored and marks the account from its first
    ///     transaction; a card keeps its stored AvailableLimit until the recalculation.<br />
    ///     (VI) CreditLimit đã đổi, kể cả 0 và lần nhập đầu, được lưu và đánh dấu account từ giao dịch đầu; thẻ giữ
    ///     AvailableLimit đang lưu cho tới lần tính lại.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", "1000", "2000")]
    [InlineData("CreditCard", "1000", "0")]
    [InlineData("CreditCard", null, "500")]
    [InlineData("Wallet", "1000", "2000")]
    public async Task Put_Account_Should_Store_A_Changed_CreditLimit_And_Mark_From_The_Start(string type,
        string? storedLimit, string sent)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-put-change");
        var id = await CreateAccountAsync(api, type, ("CreditLimit", storedLimit));
        await StoreAccountAvailableLimitAsync(fixture, id, 777m);
        await ClearMarksAsync(fixture);

        // Act
        var reply = await SendAsync(PutAccountAsync(api, id, type, "1000000", ("CreditLimit", sent),
            ("AvailableLimit", type == "CreditCard" ? "999" : "777")));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        var stored = await AccountAsync(fixture, id);
        stored.CreditLimit.Should().Be(Number(sent));
        stored.AvailableLimit.Should().Be(777m);
        await AssertMarkedFromTheStartAsync(fixture, id);
    }

    /// <summary>
    ///     (EN) Sending back the stored CreditLimit marks nothing.<br />
    ///     (VI) Gửi lại đúng CreditLimit đang lưu thì không đánh dấu gì.
    /// </summary>
    [Fact]
    public async Task Put_Account_Should_Not_Mark_When_The_Stored_CreditLimit_Is_Sent_Back()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-put-same");
        var id = await CreateAccountAsync(api, "CreditCard", ("CreditLimit", "1000"));
        await ClearMarksAsync(fixture);

        // Act
        var reply = await SendAsync(PutAccountAsync(api, id, "CreditCard", "1000000", ("CreditLimit", "1000.00")));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        (await MarksAsync(fixture)).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ account type

    /// <summary>
    ///     (EN) The AvailableLimit of a PUT: a card that stays a card keeps the stored value, a change into or out of a
    ///     credit card leaves it empty and marks from the first transaction, another account takes the sent value and
    ///     marks nothing. CreditLimit is kept.<br />
    ///     (VI) AvailableLimit khi PUT: thẻ vẫn là thẻ thì giữ số đang lưu, đổi sang hoặc khỏi thẻ tín dụng thì để trống
    ///     và đánh dấu từ giao dịch đầu, account khác nhận số được gửi và không đánh dấu gì. CreditLimit được giữ.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", "CreditCard", "999", "777", false)]
    [InlineData("CreditCard", "CreditCard", null, "777", false)]
    [InlineData("CreditCard", "CreditCard", FarOverStorageLimit, "777", false)]
    [InlineData("Wallet", "CreditCard", "999", null, true)]
    [InlineData("Wallet", "CreditCard", "777", null, true)]
    [InlineData("CreditCard", "Wallet", "777", null, true)]
    [InlineData("CreditCard", "DebitCard", "999", null, true)]
    [InlineData("Wallet", "Wallet", "999", "999", false)]
    [InlineData("Wallet", "Bank", null, null, false)]
    [InlineData("Bank", "DebitCard", "999", "999", false)]
    public async Task Put_Account_Should_Set_AvailableLimit_By_The_Old_And_New_Type(string storedType,
        string sentType, string? sent, string? expected, bool marked)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-put-type");
        var id = await CreateAccountAsync(api, storedType, ("CreditLimit", "5000000"));
        await StoreAccountAvailableLimitAsync(fixture, id, 777m);
        await ClearMarksAsync(fixture);

        // Act
        var reply = await SendAsync(PutAccountAsync(api, id, sentType, "1000000", ("AvailableLimit", sent)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        var stored = await AccountAsync(fixture, id);
        stored.Type.ToString().Should().Be(sentType);
        stored.AvailableLimit.Should().Be(Number(expected));
        stored.CreditLimit.Should().Be(5000000m);
        NumberOf(Json(reply.Body), "availableLimit").Should().Be(Number(expected));
        if (marked) await AssertMarkedFromTheStartAsync(fixture, id);
        else (await MarksAsync(fixture)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) A change into or out of a credit card, with or without a CreditLimit, empties AvailableLimit of all the
    ///     account's own transactions before any recalculation runs, soft-deleted ones included, and keeps their manual
    ///     and bank values; rows of another owner and of another account stay.<br />
    ///     (VI) Đổi sang hoặc khỏi thẻ tín dụng, có hay không có CreditLimit, để trống AvailableLimit của mọi giao dịch
    ///     của chính account trước khi có lượt tính lại nào, kể cả dòng đã xóa mềm, và giữ số tạm, số ngân hàng; dòng
    ///     của owner khác và của account khác giữ nguyên.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", "Wallet", null)]
    [InlineData("CreditCard", "DebitCard", null)]
    [InlineData("Wallet", "CreditCard", "5000000")]
    [InlineData("Wallet", "CreditCard", null)]
    public async Task Put_Account_Should_Empty_The_Limits_Of_Its_Transactions_When_It_Goes_Into_Or_Out_Of_Card(
        string storedType, string sentType, string? sentCreditLimit)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-card-change");
        var storedCreditLimit = storedType == "CreditCard" ? "5000000" : null;
        var account = await CreateAccountAsync(api, storedType, ("CreditLimit", storedCreditLimit));
        var otherAccount = await CreateAccountAsync(api, storedType, ("CreditLimit", storedCreditLimit));
        var first = await CreateRowAsync(api, account);
        var second = await CreateRowAsync(api, account);
        var deleted = await CreateRowAsync(api, account);
        var foreign = await CreateRowAsync(api, account);
        var other = await CreateRowAsync(api, otherAccount);
        (await SendAsync(api.DeleteAsync($"{TransactionRoute}/{deleted}"))).Status.Should().Be(HttpStatusCode.OK);
        foreach (var row in new[] { first, second, deleted, foreign, other })
            await StoreRowLimitsAsync(fixture, row, 700m, 11m, 22m);
        await GiveToAnotherOwnerAsync(fixture, foreign);
        await ClearMarksAsync(fixture);

        // Act
        var reply = await SendAsync(PutAccountAsync(api, account, sentType, "1000000",
            ("CreditLimit", sentCreditLimit)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        foreach (var row in new[] { first, second, deleted })
        {
            var stored = await RowAsync(fixture, row);
            stored.AvailableLimit.Should().BeNull();
            stored.AvailableLimitManual.Should().Be(11m);
            stored.AvailableLimitBank.Should().Be(22m);
        }

        (await RowAsync(fixture, foreign)).AvailableLimit.Should().Be(700m);
        (await RowAsync(fixture, other)).AvailableLimit.Should().Be(700m);
        (await AccountAsync(fixture, account)).AvailableLimit.Should().BeNull();
        await AssertMarkedFromTheStartAsync(fixture, account);
    }

    /// <summary>
    ///     (EN) The statement that empties the limits filters the owner on the account and on the transactions: run for
    ///     another owner it writes nothing, even to a row of that owner on the account.<br />
    ///     (VI) Câu lệnh để trống hạn mức lọc owner trên cả account và giao dịch: chạy cho owner khác thì không ghi gì,
    ///     kể cả vào dòng của owner đó trên account này.
    /// </summary>
    [Fact]
    public async Task Clearing_The_Limits_Should_Filter_The_Owner_Of_The_Account_And_Of_The_Transactions()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-clear-owner");
        var card = await CreateAccountAsync(api, "CreditCard", ("CreditLimit", "5000000"));
        var own = await CreateRowAsync(api, card);
        var foreign = await CreateRowAsync(api, card);
        await StoreRowLimitsAsync(fixture, own, 700m, 11m, 22m);
        await StoreRowLimitsAsync(fixture, foreign, 600m, 11m, 22m);
        var stranger = await GiveToAnotherOwnerAsync(fixture, foreign);
        Task ClearAsync(Guid owner) => fixture.WithOwnerAsync(owner, services =>
            services.GetRequiredService<IAccountBalanceRepository>().ClearAvailableLimitsAsync(card));

        // Act
        await ClearAsync(stranger);
        var afterStranger = ((await RowAsync(fixture, own)).AvailableLimit,
            (await RowAsync(fixture, foreign)).AvailableLimit);
        await ClearAsync(api.UserId);

        // Assert
        afterStranger.Should().Be((700m, 600m));
        (await RowAsync(fixture, own)).AvailableLimit.Should().BeNull();
        (await RowAsync(fixture, foreign)).AvailableLimit.Should().Be(600m);
    }

    /// <summary>
    ///     (EN) A failure while a card becomes another type, on the emptied rows, on the mark or at commit, or while
    ///     another account becomes a card, on the emptied rows, leaves the account, its rows and the marks as they were;
    ///     the same request succeeds without the failure.<br />
    ///     (VI) Lỗi khi thẻ đổi sang loại khác, ở các dòng được để trống, ở dấu hay lúc commit, hoặc khi account khác đổi
    ///     thành thẻ, ở các dòng được để trống, giữ nguyên account, các dòng và dấu; cùng request đó thành công khi không
    ///     còn lỗi.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", "Wallet", "clear", "BEFORE UPDATE", "transactions")]
    [InlineData("CreditCard", "Wallet", "mark", "BEFORE INSERT OR UPDATE", "account_balance_states")]
    [InlineData("CreditCard", "Wallet", "commit", "AFTER UPDATE", "accounts")]
    [InlineData("Wallet", "CreditCard", "clear", "BEFORE UPDATE", "transactions")]
    public async Task Put_Account_Should_Change_Nothing_When_A_Card_Type_Change_Fails_Halfway(string storedType,
        string sentType, string failurePoint, string timing, string table)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-card-change-fail");
        var account = await CreateAccountAsync(api, storedType, ("CreditLimit", "5000000"));
        var row = await CreateRowAsync(api, account);
        await StoreRowLimitsAsync(fixture, row, 700m, 11m, 22m);
        await ClearMarksAsync(fixture);
        // A sequence keeps its value through a rollback, so it shows that the failure was reached.
        var trigger = failurePoint == "commit" ? "CONSTRAINT TRIGGER" : "TRIGGER";
        var deferred = failurePoint == "commit" ? "DEFERRABLE INITIALLY DEFERRED" : string.Empty;
        await fixture.ExecuteSqlAsync($"""
            CREATE SEQUENCE limit_test_hits;
            CREATE FUNCTION limit_test_fail() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM nextval('limit_test_hits');
                RAISE EXCEPTION 'Fixture-owned failure' USING ERRCODE = '23514';
            END;
            $$;
            CREATE {trigger} limit_test_fail {timing} ON {table} {deferred}
                FOR EACH ROW EXECUTE FUNCTION limit_test_fail();
            """);
        var before = await SnapshotAsync(fixture);

        // Act
        var failed = await SucceedsAsync(() => PutAccountAsync(api, account, sentType, "1000000"));
        var after = await SnapshotAsync(fixture);
        var hit = await fixture.ReadAsync(database => database.Database
            .SqlQueryRaw<bool>("SELECT is_called AS \"Value\" FROM limit_test_hits").SingleAsync());
        await fixture.ExecuteSqlAsync($"DROP TRIGGER limit_test_fail ON {table}");
        var retried = await SendAsync(PutAccountAsync(api, account, sentType, "1000000"));

        // Assert
        hit.Should().BeTrue("the request must reach the failure");
        failed.Should().BeFalse();
        after.Should().Be(before);
        retried.Status.Should().Be(HttpStatusCode.OK, retried.Body);
        (await RowAsync(fixture, row)).AvailableLimit.Should().BeNull();
    }

    // ------------------------------------------------------------------ locked account

    /// <summary>
    ///     (EN) An account with locked transactions refuses with 409 a new value of a stored CreditLimit and a change into
    ///     or out of a credit card, with and without the lock triggers, and changes nothing.<br />
    ///     (VI) Account còn giao dịch khóa từ chối bằng 409 giá trị mới cho CreditLimit đang lưu và việc đổi loại sang
    ///     hoặc khỏi thẻ tín dụng, dù bật hay tắt trigger khóa, và không đổi gì.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", "1000", "CreditCard", "2000", true)]
    [InlineData("CreditCard", "1000", "CreditCard", "2000", false)]
    [InlineData("CreditCard", "1000", "CreditCard", "0", false)]
    [InlineData("Wallet", "1000", "Wallet", "2000", false)]
    [InlineData("CreditCard", "1000", "Wallet", null, true)]
    [InlineData("CreditCard", "1000", "Wallet", null, false)]
    [InlineData("Wallet", null, "CreditCard", null, true)]
    [InlineData("Wallet", null, "CreditCard", null, false)]
    [InlineData("Wallet", null, "CreditCard", "500", false)]
    public async Task Put_Account_Should_Refuse_A_Limit_Input_Of_A_Locked_Account(string storedType,
        string? storedLimit, string sentType, string? sentLimit, bool triggers)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-locked-refuse");
        var id = await CreateAccountAsync(api, storedType, ("CreditLimit", storedLimit));
        var marker = await CreateRowAsync(api, id);
        await StoreRowLimitsAsync(fixture, marker, 700m, 11m, 22m);
        await LockThroughAsync(fixture, marker);
        await ClearMarksAsync(fixture);
        if (!triggers) await DisableLockTriggersAsync(fixture);
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await SendAsync(PutLockedAccountAsync(api, id, sentType, ("CreditLimit", sentLimit)));

        // Assert
        AssertError(reply, HttpStatusCode.Conflict, AccountLocked, "a locked limit input").Should().Be(string.Format(
            CultureInfo.InvariantCulture, CoreFinanceMessages.AccountHasLockedTransactionsFormat, LockedThrough));
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A locked account still takes a new name, its stored CreditLimit sent back and a change between types that
    ///     are not credit cards, and marks nothing.<br />
    ///     (VI) Account đang khóa vẫn đổi được tên, nhận lại CreditLimit đang lưu và đổi giữa các loại không phải thẻ tín
    ///     dụng, và không đánh dấu gì.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", "CreditCard", null)]
    [InlineData("CreditCard", "CreditCard", "1000")]
    [InlineData("Wallet", "Bank", null)]
    public async Task Put_Account_Should_Save_A_Locked_Account_When_No_Limit_Input_Changes(string storedType,
        string sentType, string? sentLimit)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-locked-save");
        var id = await CreateAccountAsync(api, storedType, ("CreditLimit", "1000"));
        await LockThroughAsync(fixture, await CreateRowAsync(api, id));
        await ClearMarksAsync(fixture);

        // Act
        var reply = await SendAsync(PutLockedAccountAsync(api, id, sentType, ("Name", "Renamed"),
            ("CreditLimit", sentLimit)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        var stored = await AccountAsync(fixture, id);
        stored.Name.Should().Be("Renamed");
        stored.CreditLimit.Should().Be(1000m);
        (await MarksAsync(fixture)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) The first entry of CreditLimit, zero included, is accepted on a locked card, marks it from the first
    ///     transaction and leaves the locked row untouched.<br />
    ///     (VI) Lần nhập CreditLimit đầu tiên, kể cả 0, được nhận trên thẻ đang khóa, đánh dấu từ giao dịch đầu và không
    ///     đụng dòng khóa.
    /// </summary>
    [Theory]
    [InlineData("500")]
    [InlineData("0")]
    public async Task Put_Account_Should_Accept_The_First_CreditLimit_Of_A_Locked_Card(string creditLimit)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-locked-first");
        var id = await CreateAccountAsync(api, "CreditCard");
        var marker = await CreateRowAsync(api, id);
        await LockThroughAsync(fixture, marker);
        await ClearMarksAsync(fixture);
        var rowBefore = await RowVersionAsync(fixture, marker);

        // Act
        var reply = await SendAsync(PutLockedAccountAsync(api, id, "CreditCard", ("CreditLimit", creditLimit)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        (await AccountAsync(fixture, id)).CreditLimit.Should().Be(Number(creditLimit));
        await AssertMarkedFromTheStartAsync(fixture, id);
        (await RowVersionAsync(fixture, marker)).Should().Be(rowBefore);
    }

    // ------------------------------------------------------------------ transaction create

    /// <summary>
    ///     (EN) A new transaction of a card stores no AvailableLimit of the client, also one too large to store, and stores
    ///     the manual and bank values.<br />
    ///     (VI) Giao dịch mới của thẻ không lưu AvailableLimit của client, kể cả số quá lớn để lưu, và lưu số tạm, số ngân
    ///     hàng.
    /// </summary>
    [Theory]
    [InlineData("999")]
    [InlineData(FarOverStorageLimit)]
    [InlineData("-10000000000000000")]
    public async Task Create_Should_Ignore_The_AvailableLimit_Sent_For_A_Card(string sent)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-row-create");
        var card = await CreateAccountAsync(api, "CreditCard", ("CreditLimit", "5000000"));

        // Act
        var reply = await SendAsync(api.PostFormAsync(TransactionRoute, TransactionForm(card,
            ("AvailableLimit", sent), ("AvailableLimitManual", "-11.5"), ("AvailableLimitBank", "22.25"))));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        var answer = Json(reply.Body);
        var stored = await RowAsync(fixture, answer.GetProperty("id").GetGuid());
        stored.AvailableLimit.Should().BeNull();
        stored.AvailableLimitManual.Should().Be(-11.5m);
        stored.AvailableLimitBank.Should().Be(22.25m);
        NumberOf(answer, "availableLimit").Should().BeNull();
        NumberOf(answer, "availableLimitManual").Should().Be(-11.5m);
        NumberOf(answer, "availableLimitBank").Should().Be(22.25m);
    }

    /// <summary>
    ///     (EN) A new transaction of another account keeps the sent AvailableLimit, and one too large to store is still
    ///     400 on AvailableLimit.<br />
    ///     (VI) Giao dịch mới của account khác giữ AvailableLimit được gửi, và số quá lớn để lưu vẫn là 400 trên
    ///     AvailableLimit.
    /// </summary>
    [Fact]
    public async Task Create_Should_Keep_Todays_AvailableLimit_Rules_For_Another_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-row-create-wallet");
        var wallet = await CreateAccountAsync(api, "Wallet");

        // Act
        var stored = await CreateRowAsync(api, wallet, ("AvailableLimit", "999"));
        var refused = await SendAsync(api.PostFormAsync(TransactionRoute,
            TransactionForm(wallet, ("AvailableLimit", OverStorageLimit))));

        // Assert
        (await RowAsync(fixture, stored)).AvailableLimit.Should().Be(999m);
        AssertErrorKeys(refused, "AvailableLimit");
    }

    /// <summary>
    ///     (EN) A transaction read by id and the transaction list return the manual and bank limits.<br />
    ///     (VI) Đọc giao dịch theo id và danh sách giao dịch đều trả số tạm và số ngân hàng của hạn mức.
    /// </summary>
    [Fact]
    public async Task Transaction_Reads_Should_Return_The_Manual_And_Bank_Limits()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-row-read");
        var card = await CreateAccountAsync(api, "CreditCard");
        var row = await CreateRowAsync(api, card);
        await StoreRowLimitsAsync(fixture, row, 700m, 11m, 22m);

        // Act
        var single = await GetAsync(api, $"{TransactionRoute}/{row}");
        var page = await SendAsync(api.PostJsonAsync($"{TransactionRoute}/filter",
            new { pagination = new { pageIndex = 1, pageSize = 10 } }));

        // Assert
        page.Status.Should().Be(HttpStatusCode.OK, page.Body);
        foreach (var answer in new[] { single, Json(page.Body).GetProperty("data").EnumerateArray().Single() })
        {
            NumberOf(answer, "availableLimitManual").Should().Be(11m);
            NumberOf(answer, "availableLimitBank").Should().Be(22m);
        }
    }

    /// <summary>
    ///     (EN) A manual or bank limit outside decimal(18,2) is 400 on that field for create and for PUT, and nothing
    ///     changes.<br />
    ///     (VI) Số tạm hoặc số ngân hàng ngoài decimal(18,2) là 400 trên field đó khi tạo và khi PUT, và không đổi gì.
    /// </summary>
    [Theory]
    [InlineData("AvailableLimitManual", OverStorageLimit)]
    [InlineData("AvailableLimitManual", "-10000000000000000")]
    [InlineData("AvailableLimitBank", OverStorageLimit)]
    [InlineData("AvailableLimitBank", "-10000000000000000")]
    public async Task Writes_Should_Answer_400_For_A_Manual_Or_Bank_Limit_Out_Of_Range(string field, string value)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-row-range");
        var card = await CreateAccountAsync(api, "CreditCard");
        var row = await CreateRowAsync(api, card);
        var before = await SnapshotAsync(fixture);

        // Act
        var created = await SendAsync(api.PostFormAsync(TransactionRoute, TransactionForm(card, (field, value))));
        var updated = await SendAsync(PutRowAsync(api, row, card, (field, value)));

        // Assert
        AssertErrorKeys(created, field);
        AssertErrorKeys(updated, field);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    // ------------------------------------------------------------------ foreign account

    /// <summary>
    ///     (EN) A write naming an account of another owner or a missing one, with an AvailableLimit too large to store,
    ///     answers 400 on the account only and changes nothing.<br />
    ///     (VI) Thao tác ghi nêu account của owner khác hoặc không tồn tại, kèm AvailableLimit quá lớn để lưu, trả 400 chỉ
    ///     trên account và không đổi gì.
    /// </summary>
    [Theory]
    [InlineData("create", true)]
    [InlineData("put", true)]
    [InlineData("bulk", true)]
    [InlineData("create", false)]
    [InlineData("put", false)]
    [InlineData("bulk", false)]
    public async Task Writes_Should_Name_Only_The_Account_When_It_Is_Not_The_Owners(string write, bool foreign)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "limit-foreign");
        using var stranger = await fixture.LoginAsync("limit-stranger");
        var own = await CreateAccountAsync(caller.Api, "CreditCard");
        var row = await CreateRowAsync(caller.Api, own);
        var target = foreign ? await CreateAccountAsync(stranger, "CreditCard") : Guid.CreateVersion7();
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = write switch
        {
            "create" => await SendAsync(caller.Api.PostFormAsync(TransactionRoute,
                TransactionForm(target, ("AvailableLimit", OverStorageLimit)))),
            "put" => await SendAsync(PutRowAsync(caller.Api, row, target, ("AvailableLimit", OverStorageLimit))),
            _ => await BulkAsync(caller, target, null, Row(("availableLimit", 10000000000000000m)))
        };

        // Assert
        AssertErrorKeys(reply, "AccountId");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A PUT of an account of another owner answers 404 and changes nothing.<br />
    ///     (VI) PUT account của owner khác trả 404 và không đổi gì.
    /// </summary>
    [Fact]
    public async Task Put_Account_Should_Answer_404_For_Another_Owners_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-account-owner");
        using var stranger = await fixture.LoginAsync("limit-account-stranger");
        var card = await CreateAccountAsync(api, "CreditCard", ("CreditLimit", "1000"));
        var row = await CreateRowAsync(api, card);
        await StoreRowLimitsAsync(fixture, row, 700m, 11m, 22m);
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await SendAsync(PutAccountAsync(stranger, card, "Wallet", "1000000", ("CreditLimit", "2000")));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.NotFound, reply.Body);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    // ------------------------------------------------------------------ transaction PUT

    /// <summary>
    ///     (EN) The AvailableLimit of a PUT: a row that stays on a card keeps the stored value, a move from or to a card
    ///     empties it and marks both accounts, without a card the sent value is stored.<br />
    ///     (VI) AvailableLimit khi PUT: dòng ở lại thẻ giữ số đang lưu, chuyển từ hoặc vào thẻ thì để trống và đánh dấu cả
    ///     hai account, không dính thẻ thì lưu số được gửi.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", null, "999", "700")]
    [InlineData("CreditCard", null, null, "700")]
    [InlineData("CreditCard", null, FarOverStorageLimit, "700")]
    [InlineData("CreditCard", "Wallet", "700", null)]
    [InlineData("Wallet", "CreditCard", "999", null)]
    [InlineData("CreditCard", "CreditCard", "999", null)]
    [InlineData("Wallet", null, "999", "999")]
    [InlineData("Wallet", null, null, null)]
    [InlineData("Bank", "Wallet", "999", "999")]
    public async Task Put_Should_Set_AvailableLimit_By_The_Old_And_New_Account(string storedType, string? targetType,
        string? sent, string? expected)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-row-move");
        var account = await CreateAccountAsync(api, storedType);
        var target = targetType == null ? account : await CreateAccountAsync(api, targetType);
        var row = await CreateRowAsync(api, account);
        await StoreRowLimitsAsync(fixture, row, 700m, 11m, 22m);
        await ClearMarksAsync(fixture);

        // Act
        var reply = await SendAsync(PutRowAsync(api, row, target, ("AvailableLimit", sent)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        var stored = await RowAsync(fixture, row);
        stored.AccountId.Should().Be(target);
        stored.AvailableLimit.Should().Be(Number(expected));
        stored.AvailableLimitManual.Should().Be(11m);
        stored.AvailableLimitBank.Should().Be(22m);
        NumberOf(Json(reply.Body), "availableLimit").Should().Be(Number(expected));
        (Guid, DateTime?)[] marks = targetType == null ? [] : [(account, RowDate), (target, RowDate)];
        (await MarksAsync(fixture)).Select(mark => (mark.AccountId, mark.RecalculateFrom)).Should()
            .BeEquivalentTo(marks);
    }

    /// <summary>
    ///     (EN) A row of a soft-deleted card stays editable and keeps its AvailableLimit; moved to a wallet, it loses
    ///     it.<br />
    ///     (VI) Dòng của thẻ đã xóa mềm vẫn sửa được và giữ AvailableLimit; chuyển sang ví thì bị để trống.
    /// </summary>
    [Theory]
    [InlineData(false, "700")]
    [InlineData(true, null)]
    public async Task Put_Should_Apply_The_Card_Rules_To_A_Soft_Deleted_Card(bool move, string? expected)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-row-deleted-card");
        var card = await CreateAccountAsync(api, "CreditCard");
        var wallet = await CreateAccountAsync(api, "Wallet");
        var row = await CreateRowAsync(api, card);
        await StoreRowLimitsAsync(fixture, row, 700m, 11m, 22m);
        (await SendAsync(api.DeleteAsync($"{AccountRoute}/{card}"))).Status.Should().Be(HttpStatusCode.OK);

        // Act
        var reply = await SendAsync(PutRowAsync(api, row, move ? wallet : card, ("AvailableLimit", "999")));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        (await RowAsync(fixture, row)).AvailableLimit.Should().Be(Number(expected));
    }

    /// <summary>
    ///     (EN) A PUT keeps the manual and bank limits it leaves out or sends empty, and stores the ones it sends, zero
    ///     included.<br />
    ///     (VI) PUT giữ số tạm và số ngân hàng không gửi hoặc gửi trống, và lưu số được gửi, kể cả 0.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", null, null, "11", "22")]
    [InlineData("CreditCard", "", "", "11", "22")]
    [InlineData("Wallet", null, null, "11", "22")]
    [InlineData("CreditCard", "0", "-5", "0", "-5")]
    [InlineData("Wallet", "33", "44", "33", "44")]
    public async Task Put_Should_Keep_Or_Store_The_Manual_And_Bank_Limits(string type, string? manual, string? bank,
        string expectedManual, string expectedBank)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-row-inputs");
        var account = await CreateAccountAsync(api, type);
        var row = await CreateRowAsync(api, account);
        await StoreRowLimitsAsync(fixture, row, 700m, 11m, 22m);

        // Act
        var reply = await SendAsync(PutRowAsync(api, row, account, ("AvailableLimitManual", manual),
            ("AvailableLimitBank", bank)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        var stored = await RowAsync(fixture, row);
        stored.AvailableLimitManual.Should().Be(Number(expectedManual));
        stored.AvailableLimitBank.Should().Be(Number(expectedBank));
    }

    /// <summary>
    ///     (EN) A PUT that changes only IncreaseCreditLimit, leaving it out included, marks the account from the row; an
    ///     unchanged one marks nothing.<br />
    ///     (VI) PUT chỉ đổi IncreaseCreditLimit, kể cả bỏ không gửi, đánh dấu account từ dòng đó; không đổi thì không đánh
    ///     dấu.
    /// </summary>
    [Theory]
    [InlineData("CreditCard", "600", true)]
    [InlineData("CreditCard", "0", true)]
    [InlineData("CreditCard", null, true)]
    [InlineData("CreditCard", "500.00", false)]
    [InlineData("Wallet", "600", true)]
    public async Task Put_Should_Mark_From_The_Row_When_IncreaseCreditLimit_Changes(string type, string? sent,
        bool marked)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-row-increase");
        var account = await CreateAccountAsync(api, type);
        var row = await CreateRowAsync(api, account, ("IncreaseCreditLimit", "500"));
        await ClearMarksAsync(fixture);

        // Act
        var reply = await SendAsync(PutRowAsync(api, row, account, ("IncreaseCreditLimit", sent)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        (await RowAsync(fixture, row)).IncreaseCreditLimit.Should().Be(Number(sent));
        (Guid, DateTime?)[] marks = marked ? [(account, RowDate)] : [];
        (await MarksAsync(fixture)).Select(mark => (mark.AccountId, mark.RecalculateFrom)).Should()
            .BeEquivalentTo(marks);
    }

    /// <summary>
    ///     (EN) A PUT with a number its column cannot hold is a 400 that names the field, and changes neither the row nor
    ///     the marks.<br />
    ///     (VI) PUT với số mà cột không lưu được trả 400 nêu tên field, và không đổi dòng lẫn dấu.
    /// </summary>
    [Theory]
    [InlineData("IncreaseCreditLimit", OverStorageLimit)]
    [InlineData("AvailableLimitCompare", "-" + OverStorageLimit)]
    [InlineData("UsedPercent", "1000")]
    [InlineData("RevenueAmount", OverStorageLimit)]
    [InlineData("SpentAmount", OverStorageLimit)]
    public async Task Put_Should_Answer_400_And_Change_Nothing_For_A_Number_Out_Of_Range(string field, string value)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-row-range");
        var card = await CreateAccountAsync(api, "CreditCard", ("CreditLimit", "5000000"));
        var row = await CreateRowAsync(api, card);
        await ClearMarksAsync(fixture);
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await SendAsync(PutRowAsync(api, row, card, (field, value)));

        // Assert
        AssertErrorKeys(reply, field);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    // ------------------------------------------------------------------ the forms of the web

    /// <summary>
    ///     (EN) Changing only the description of a card transaction with the payload of the web detail panel changes no
    ///     limit of the row or of the card and marks nothing, also when the row was recalculated after the form was opened,
    ///     and on a locked row.<br />
    ///     (VI) Chỉ sửa mô tả giao dịch của thẻ bằng đúng payload của panel chi tiết trên web không đổi hạn mức nào của
    ///     dòng hay của thẻ và không đánh dấu, cả khi dòng được tính lại sau khi mở form, lẫn trên dòng khóa.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Web_Description_Edit_Of_A_Card_Transaction_Should_Change_No_Limit(bool locked)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-web-row");
        var card = await CreateAccountAsync(api, "CreditCard", ("CreditLimit", "50000000"));
        var row = await CreateRowAsync(api, card, ("IncreaseCreditLimit", "10000000"));
        await StoreRowLimitsAsync(fixture, row, 57500000m, 1000m, 57500000m);
        if (locked) await LockThroughAsync(fixture, row);
        var form = DetailPanelForm(await GetAsync(api, $"{TransactionRoute}/{row}"), "Edited description");
        form["availableLimit"].Should().Be("57500000.00", "the panel sends back the number it shows");
        // The recalculation moved the number while the form was open; a locked row is never recalculated.
        if (!locked) await StoreRowLimitsAsync(fixture, row, 56000000m, 1000m, 57500000m);
        await ClearMarksAsync(fixture);
        var expectedRow = await LimitsOfRowAsync(fixture, row);
        var expectedCard = await LimitsOfAccountAsync(fixture, card);

        // Act
        var reply = await SendAsync(api.PutFormAsync($"{TransactionRoute}/{row}", form));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        (await RowAsync(fixture, row)).Description.Should().Be("Edited description");
        (await LimitsOfRowAsync(fixture, row)).Should().Be(expectedRow);
        (await LimitsOfAccountAsync(fixture, card)).Should().Be(expectedCard);
        (await MarksAsync(fixture)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) Renaming a card with the payload of the web account form, which sends back the AvailableLimit it shows and
    ///     no CreditLimit, changes no limit and marks nothing.<br />
    ///     (VI) Đổi tên thẻ bằng đúng payload của form account trên web, vốn gửi lại AvailableLimit đang hiện và không gửi
    ///     CreditLimit, không đổi hạn mức nào và không đánh dấu.
    /// </summary>
    [Fact]
    public async Task Web_Rename_Of_A_Card_Should_Change_No_Limit()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("limit-web-account");
        var card = await CreateAccountAsync(api, "CreditCard", ("CreditLimit", "50000000"));
        await StoreAccountAvailableLimitAsync(fixture, card, 48000000m);
        var shown = await GetAsync(api, $"{AccountRoute}/{card}");
        // What AccountModal of the web (origin/feature/epic-26) sends; the form data leaves out an empty field.
        var form = new Dictionary<string, string>
        {
            ["id"] = card.ToString(), ["name"] = "Renamed card", ["type"] = shown.GetProperty("type").GetString()!,
            ["currency"] = shown.GetProperty("currency").GetString()!,
            ["availableLimit"] = shown.GetProperty("availableLimit").GetRawText(),
            ["initDate"] = shown.GetProperty("initDate").GetString()!,
            ["initialBalance"] = shown.GetProperty("initialBalance").GetRawText()
        };
        await StoreAccountAvailableLimitAsync(fixture, card, 47000000m);
        await ClearMarksAsync(fixture);

        // Act
        var reply = await SendAsync(api.PutFormAsync($"{AccountRoute}/{card}", form));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        (await AccountAsync(fixture, card)).Name.Should().Be("Renamed card");
        (await LimitsOfAccountAsync(fixture, card)).Should().Be((50000000m, 47000000m));
        (await MarksAsync(fixture)).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ bulk

    /// <summary>
    ///     (EN) A batch of a card stores no AvailableLimit of the client, also one too large to store, stores the manual
    ///     and bank values and marks from its earliest row.<br />
    ///     (VI) Lô của thẻ không lưu AvailableLimit của client, kể cả số quá lớn để lưu, lưu số tạm, số ngân hàng và đánh
    ///     dấu từ dòng sớm nhất.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Ignore_The_AvailableLimit_Sent_For_A_Card()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "limit-bulk-card");
        var card = await CreateAccountAsync(caller.Api, "CreditCard", ("CreditLimit", "5000000"));
        await ClearMarksAsync(fixture);

        // Act
        var reply = await BulkAsync(caller, card, null,
            Row(("availableLimit", 999m), ("availableLimitManual", 11m), ("availableLimitBank", 22m)),
            Row(("availableLimit", 100000000000000000000m)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        var ids = Ids(reply);
        var first = await RowAsync(fixture, ids[0]);
        first.AvailableLimit.Should().BeNull();
        first.AvailableLimitManual.Should().Be(11m);
        first.AvailableLimitBank.Should().Be(22m);
        (await RowAsync(fixture, ids[1])).AvailableLimit.Should().BeNull();
        (await MarksAsync(fixture)).Select(mark => (mark.AccountId, mark.RecalculateFrom)).Should()
            .Equal((card, (DateTime?)RowDate));
    }

    /// <summary>
    ///     (EN) A batch of a wallet stores the sent AvailableLimit, and one too large to store is still an error of its
    ///     row.<br />
    ///     (VI) Lô của ví lưu AvailableLimit được gửi, và số quá lớn để lưu vẫn là lỗi của dòng đó.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Keep_Todays_AvailableLimit_Rules_For_Another_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "limit-bulk-wallet");
        var wallet = await CreateAccountAsync(caller.Api, "Wallet");

        // Act
        var stored = await BulkAsync(caller, wallet, null, Row(("availableLimit", 999m)));
        var refused = await BulkAsync(caller, wallet, null, Row(("availableLimit", 10000000000000000m)));

        // Assert
        stored.Status.Should().Be(HttpStatusCode.OK, stored.Body);
        (await RowAsync(fixture, Ids(stored)[0])).AvailableLimit.Should().Be(999m);
        AssertErrorKeys(refused, "Items[0].AvailableLimit");
    }

    /// <summary>
    ///     (EN) A manual or bank limit outside decimal(18,2) is an error of its row and field, and the batch writes
    ///     nothing.<br />
    ///     (VI) Số tạm hoặc số ngân hàng ngoài decimal(18,2) là lỗi của đúng dòng và field, và cả lô không ghi gì.
    /// </summary>
    [Theory]
    [InlineData("availableLimitManual", "Items[1].AvailableLimitManual")]
    [InlineData("availableLimitBank", "Items[1].AvailableLimitBank")]
    public async Task Bulk_Should_Answer_400_For_A_Manual_Or_Bank_Limit_Out_Of_Range(string field, string error)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "limit-bulk-range");
        var card = await CreateAccountAsync(caller.Api, "CreditCard");
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await BulkAsync(caller, card, null, Row(), Row((field, 10000000000000000m)));

        // Assert
        AssertErrorKeys(reply, error);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) The hash of a batch of a card covers what was sent, the ignored AvailableLimit included: the same content
    ///     answers the same ids, another AvailableLimit or manual value under the same key is 409.<br />
    ///     (VI) Hash của lô thẻ tính trên nội dung được gửi, kể cả AvailableLimit bị bỏ qua: cùng nội dung trả đúng các id,
    ///     cùng key mà khác AvailableLimit hoặc số tạm là 409.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Hash_The_Content_As_It_Was_Sent()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "limit-bulk-hash");
        var card = await CreateAccountAsync(caller.Api, "CreditCard");
        var key = Guid.CreateVersion7().ToString();
        var first = await BulkAsync(caller, card, key, Row(("availableLimit", 999m), ("availableLimitManual", 11m)));
        first.Status.Should().Be(HttpStatusCode.OK, first.Body);

        // Act
        var again = await BulkAsync(caller, card, key, Row(("availableLimit", 999m), ("availableLimitManual", 11m)));
        var otherLimit = await BulkAsync(caller, card, key,
            Row(("availableLimit", 998m), ("availableLimitManual", 11m)));
        var otherManual = await BulkAsync(caller, card, key,
            Row(("availableLimit", 999m), ("availableLimitManual", 12m)));

        // Assert
        again.Status.Should().Be(HttpStatusCode.OK, again.Body);
        Ids(again).Should().Equal(Ids(first));
        AssertError(otherLimit, HttpStatusCode.Conflict, "idempotency_key_reused", "another AvailableLimit");
        AssertError(otherManual, HttpStatusCode.Conflict, "idempotency_key_reused", "another manual limit");
        (await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().CountAsync())).Should().Be(1);
    }

    /// <summary>
    ///     (EN) A batch stored before the new row fields existed is still answered with its ids when it is sent again, on a
    ///     card too.<br />
    ///     (VI) Lô đã lưu trước khi có các field mới của dòng vẫn trả đúng id khi gửi lại, kể cả trên thẻ.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_The_Ids_Of_A_Batch_Stored_Before_This_Change()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "limit-bulk-old");
        var card = OldBatchAccount;
        var ids = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        await fixture.ReadAsync(database =>
        {
            database.Accounts.Add(new Account
            {
                Id = card, UserId = caller.Api.UserId, Name = "Old batch card", Type = AccountType.CreditCard,
                Currency = "VND", InitDate = new DateOnly(2000, 1, 1)
            });
            database.IdempotencyRecords.Add(new IdempotencyRecord
            {
                Id = Guid.CreateVersion7(), UserId = caller.Api.UserId, Source = IdempotencySource.Api,
                IdempotencyKey = "old-batch", AccountId = card, RequestHash = OldBatchHash, TransactionIds = ids
            });
            return database.SaveChangesAsync();
        });

        // Act
        var reply = await BulkAsync(caller, card, "old-batch",
            Row(("availableLimit", 999m), ("balanceBank", 5m)), Row(("increaseCreditLimit", 10m)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        Ids(reply).Should().Equal(ids);
        (await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().CountAsync())).Should().Be(0);
    }

    // The account and the hash of the batch of the test above, as the code stored it before this change.
    private static readonly Guid OldBatchAccount = Guid.Parse("0199a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b");
    private const string OldBatchHash = "942c5374ec15929886ace1e1ddb9dedaf4fe54d05e3d484e25b9ae370a0f050d";

    // ------------------------------------------------------------------ requests

    private static Dictionary<string, string> AccountForm(string type, string initialBalance,
        params (string Name, string? Value)[] fields)
    {
        var form = new Dictionary<string, string>
        {
            ["Name"] = "Limit account", ["Type"] = type, ["Currency"] = "VND", ["InitialBalance"] = initialBalance,
            ["InitDate"] = BackendFinanceClient.PastInitDate
        };
        return With(form, fields);
    }

    // A null value leaves the field out of the form; an empty text is sent as an empty field.
    private static Dictionary<string, string> With(Dictionary<string, string> form,
        (string Name, string? Value)[] fields)
    {
        foreach (var (name, value) in fields)
            if (value != null)
                form[name] = value;
        return form;
    }

    private static async Task<Guid> CreateAccountAsync(BackendFinanceClient api, string type, string initialBalance,
        params (string Name, string? Value)[] fields)
    {
        using var response = await api.PostFormAsync(AccountRoute, AccountForm(type, initialBalance, fields));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BackendFinanceClient.IdOf(response);
    }

    private static Task<Guid> CreateAccountAsync(BackendFinanceClient api, string type,
        params (string Name, string? Value)[] fields) => CreateAccountAsync(api, type, "1000000", fields);

    private static Task<HttpResponseMessage> PutAccountAsync(BackendFinanceClient api, Guid id, string type,
        string initialBalance, params (string Name, string? Value)[] fields)
    {
        var form = AccountForm(type, initialBalance, fields);
        form["Id"] = id.ToString();
        return api.PutFormAsync($"{AccountRoute}/{id}", form);
    }

    // The lock of LockThroughAsync moves InitDate, so a PUT of that account sends the new day back.
    private static Task<HttpResponseMessage> PutLockedAccountAsync(BackendFinanceClient api, Guid id, string type,
        params (string Name, string? Value)[] fields) =>
        PutAccountAsync(api, id, type, "1000000", [("InitDate", AccountInitDate), .. fields]);

    private static Dictionary<string, string> TransactionForm(Guid accountId,
        params (string Name, string? Value)[] fields) => With(new Dictionary<string, string>
    {
        ["AccountId"] = accountId.ToString(), ["TransactionDate"] = RowDay, ["SpentAmount"] = "10",
        ["RevenueAmount"] = "0", ["CategoryType"] = "Expense", ["Description"] = "Limit row"
    }, fields);

    private static async Task<Guid> CreateRowAsync(BackendFinanceClient api, Guid accountId,
        params (string Name, string? Value)[] fields)
    {
        using var response = await api.PostFormAsync(TransactionRoute, TransactionForm(accountId, fields));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BackendFinanceClient.IdOf(response);
    }

    private static Task<HttpResponseMessage> PutRowAsync(BackendFinanceClient api, Guid id, Guid accountId,
        params (string Name, string? Value)[] fields)
    {
        var form = TransactionForm(accountId, fields);
        form["Id"] = id.ToString();
        return api.PutFormAsync($"{TransactionRoute}/{id}", form);
    }

    // What TransactionDetailPanel of the web (origin/feature/epic-26) sends when only the description changed: the fields
    // of its form filled from the API answer; ConvertObjectToFormData then leaves out every falsy value but 0.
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

    private sealed record Caller(HttpClient Http, BackendFinanceClient Api) : IDisposable
    {
        public void Dispose() => Api.Dispose();
    }

    // The bulk route takes JSON and a header, which BackendFinanceClient does not send.
    private static async Task<Caller> LoginAsync(Thm3PostgresFixture fixture, string prefix)
    {
        var token = await fixture.LoginTokenAsync(prefix);
        var http = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        http.Timeout = TimeSpan.FromSeconds(90);
        return new Caller(http, BackendFinanceClient.Authenticate(http, token));
    }

    private static Dictionary<string, object> Row(params (string Name, object Value)[] fields)
    {
        var row = new Dictionary<string, object>
        {
            ["transactionDate"] = RowDay, ["spentAmount"] = 10m, ["revenueAmount"] = 0m, ["categoryType"] = "Expense",
            ["description"] = "Limit row"
        };
        foreach (var (name, value) in fields) row[name] = value;
        return row;
    }

    private static async Task<Reply> BulkAsync(Caller caller, Guid accountId, string? key,
        params Dictionary<string, object>[] items)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BulkRoute)
        {
            Content = JsonContent.Create(new { accountId, items })
        };
        if (key != null) request.Headers.Add("Idempotency-Key", key);
        return await SendAsync(caller.Http.SendAsync(request));
    }

    private static async Task<bool> SucceedsAsync(Func<Task<HttpResponseMessage>> request)
    {
        try
        {
            using var response = await request();
            return response.IsSuccessStatusCode;
        }
        catch (Exception)
        {
            // The in-process host hands an unhandled exception to the client instead of answering 500.
            return false;
        }
    }

    // ------------------------------------------------------------------ replies

    private static JsonElement Json(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> GetAsync(BackendFinanceClient api, string route)
    {
        var reply = await SendAsync(api.GetAsync(route));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
        return Json(reply.Body);
    }

    private static Guid[] Ids(Reply reply) =>
        Json(reply.Body).GetProperty("ids").EnumerateArray().Select(id => id.GetGuid()).ToArray();

    // A null number may be left out of an answer.
    private static decimal? NumberOf(JsonElement answer, string name) =>
        answer.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetDecimal()
            : null;

    private static decimal? Number(string? text) =>
        string.IsNullOrEmpty(text) ? null : decimal.Parse(text, CultureInfo.InvariantCulture);

    private static string[] ErrorKeys(Reply reply)
    {
        reply.Status.Should().Be(HttpStatusCode.BadRequest, reply.Body);
        return Json(reply.Body).GetProperty("errors").EnumerateObject().Select(property => property.Name).ToArray();
    }

    // The JSON routes write a key in camel case, the form routes keep the property name.
    private static void AssertErrorKeys(Reply reply, params string[] keys) =>
        ErrorKeys(reply).Select(key => key.ToLowerInvariant()).Should()
            .BeEquivalentTo(keys.Select(key => key.ToLowerInvariant()), reply.Body);

    // The range and the sum of CreditLimit are reported on one of the two fields that make the sum.
    private static void AssertLimitRejected(Reply reply) =>
        ErrorKeys(reply).Select(key => key.ToLowerInvariant()).Should().NotBeEmpty().And
            .BeSubsetOf(["creditlimit", "initialbalance"], reply.Body);

    // ------------------------------------------------------------------ database

    private static Task<Account> AccountAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(account => account.Id == id));

    private static Task<Transaction> RowAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(row => row.Id == id));

    private static async Task<uint> RowVersionAsync(Thm3PostgresFixture fixture, Guid id) =>
        (await RowAsync(fixture, id)).Version;

    private static async Task<(decimal?, decimal?, decimal?, decimal?, decimal?)> LimitsOfRowAsync(
        Thm3PostgresFixture fixture, Guid id)
    {
        var row = await RowAsync(fixture, id);
        return (row.AvailableLimit, row.AvailableLimitManual, row.AvailableLimitBank, row.IncreaseCreditLimit,
            row.AvailableLimitCompare);
    }

    private static async Task<(decimal?, decimal?)> LimitsOfAccountAsync(Thm3PostgresFixture fixture, Guid id)
    {
        var account = await AccountAsync(fixture, id);
        return (account.CreditLimit, account.AvailableLimit);
    }

    // Writes known limit numbers straight into a row, so these contract tests do not depend on the recalculation job.
    private static async Task StoreRowLimitsAsync(Thm3PostgresFixture fixture, Guid id, decimal available,
        decimal manual, decimal bank) =>
        (await fixture.ExecuteSqlAsync(
            "UPDATE transactions SET available_limit = @available, available_limit_manual = @manual, " +
            "available_limit_bank = @bank WHERE id = @id",
            new NpgsqlParameter("available", available), new NpgsqlParameter("manual", manual),
            new NpgsqlParameter("bank", bank), IdParameter(id))).Should().Be(1);

    private static async Task StoreAccountAvailableLimitAsync(Thm3PostgresFixture fixture, Guid id,
        decimal available) =>
        (await fixture.ExecuteSqlAsync("UPDATE accounts SET available_limit = @available WHERE id = @id",
            new NpgsqlParameter("available", available), IdParameter(id))).Should().Be(1);

    // A row no write path can create: another owner's row on the account, which every owner filter must leave alone.
    private static async Task<Guid> GiveToAnotherOwnerAsync(Thm3PostgresFixture fixture, Guid rowId)
    {
        var stranger = Guid.CreateVersion7();
        (await fixture.ExecuteSqlAsync("UPDATE transactions SET user_id = @owner WHERE id = @id",
            new NpgsqlParameter("owner", stranger), IdParameter(rowId))).Should().Be(1);
        return stranger;
    }

    private static NpgsqlParameter IdParameter(Guid id) => new("id", NpgsqlDbType.Uuid) { Value = id };

    private static Task<List<AccountBalanceState>> MarksAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters().AsNoTracking().ToListAsync());

    private static Task<int> ClearMarksAsync(Thm3PostgresFixture fixture) =>
        fixture.ExecuteSqlAsync("DELETE FROM account_balance_states");

    private static async Task AssertMarkedFromTheStartAsync(Thm3PostgresFixture fixture, Guid accountId)
    {
        var mark = (await MarksAsync(fixture)).Should().ContainSingle().Subject;
        mark.AccountId.Should().Be(accountId);
        mark.RecalculateFrom.Should().BeNull();
        mark.Status.Should().Be(BalanceRecalculationStatus.Pending);
    }
}
