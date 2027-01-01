using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using CoreFinance.Api.BackgroundServices;
using CoreFinance.Application.Configuration;
using CoreFinance.Application.Interfaces;
using Npgsql;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real PostgreSQL proof of the balance recalculation: what one run writes, when a marked account is run, what
///     concurrent writes and runs end with, and how failures are retried and stopped. Time is a controllable clock;
///     failures and pauses come from temporary triggers of the test database.<br />
///     (VI) Bằng chứng PostgreSQL thật cho việc tính lại số dư: một lượt tính ghi gì, khi nào account được đánh dấu được
///     chạy, ghi và tính đồng thời cho kết quả gì, lỗi được thử lại và dừng thế nào. Thời gian là đồng hồ điều khiển được;
///     lỗi và điểm dừng do trigger tạm của database test gây ra.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceRecalculationPostgresTests(ITestOutputHelper output)
{
    private const string TransactionRoute = "/api/Transaction";
    private const string AccountRoute = "/api/Account";

    // The triggers below wait on this advisory key, so a test that holds it pauses a run inside its transaction.
    private const string GateKey = "recalculation-test-gate";

    // The message of the database error the failure trigger raises.
    private const string FailureMarker = "recalculation-test-failure-7f3a9c";

    // One second more than the quiet time of a mark.
    private static readonly TimeSpan PastQuietTime = TimeSpan.FromSeconds(11);

    private static readonly DateTime Day1 = new(2026, 3, 1, 9, 0, 0);
    private static readonly DateTime Day2 = new(2026, 3, 10, 9, 0, 0);
    private static readonly DateTime Day3 = new(2026, 3, 20, 9, 0, 0);

    // ------------------------------------------------------------------ calculation

    /// <summary>
    ///     (EN) An income of 500,000 and then an expense of 200,000 on an initial balance of 1,000,000 give 1,500,000 and
    ///     1,300,000, the account balance is 1,300,000 and the mark is up to date.<br />
    ///     (VI) Thu 500.000 rồi chi 200.000 trên số dư đầu 1.000.000 cho 1.500.000 và 1.300.000, số dư tài khoản 1.300.000
    ///     và dấu ở trạng thái đã cập nhật.
    /// </summary>
    [Fact]
    public async Task Run_Should_Write_Every_Row_Balance_And_The_Account_Balance()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-basic");
        var accountId = await api.CreateAccountAsync("Calculated account");
        var income = await CreateTransactionAsync(api, accountId, Day1, 500_000m);
        var expense = await CreateTransactionAsync(api, accountId, Day2, -200_000m);

        // Act
        await RunDueAsync(fixture, clock);

        // Assert
        (await BalancesAsync(fixture, income, expense)).Should().Equal(1_500_000m, 1_300_000m);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(1_300_000m);
        var state = await StateAsync(fixture, accountId);
        state.Status.Should().Be(BalanceRecalculationStatus.UpToDate);
        state.FailureCount.Should().Be(0);
    }

    /// <summary>
    ///     (EN) After an insert in the middle, an amount edit, a date edit, a No edit or a delete, the next run leaves the
    ///     hand calculated balance on every row and on the account; the deleted row keeps its old balance.<br />
    ///     (VI) Sau khi chèn vào giữa, sửa số tiền, sửa ngày, sửa No hoặc xóa, lượt sau để lại số dư tính tay trên mọi dòng
    ///     và tài khoản; dòng đã xóa giữ số dư cũ.
    /// </summary>
    [Theory]
    [InlineData("insert", 1_000_100, 1_000_065, 1_000_072, 1_000_072)]
    [InlineData("amount", 1_000_100, 1_000_050, 1_000_057, 1_000_057)]
    [InlineData("date", 1_000_107, 1_000_077, 1_000_007, 1_000_077)]
    [InlineData("no", 1_000_100, 1_000_077, 1_000_107, 1_000_077)]
    [InlineData("delete", 1_000_100, 1_000_070, 1_000_107, 1_000_107)]
    public async Task Run_Should_Recalculate_After_A_Change_In_The_Middle(string change, int first, int second,
        int third, int current)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-change");
        var accountId = await api.CreateAccountAsync("Changed account");
        var a = await CreateTransactionAsync(api, accountId, Day1, 100m);
        var b = await CreateTransactionAsync(api, accountId, Day2, -30m, no: 1);
        var c = await CreateTransactionAsync(api, accountId, Day2, 7m, no: 2);
        await RunDueAsync(fixture, clock);
        (await BalancesAsync(fixture, a, b, c)).Should().Equal(1_000_100m, 1_000_070m, 1_000_077m);
        Guid? inserted = null;

        // Act
        switch (change)
        {
            case "insert":
                inserted = await CreateTransactionAsync(api, accountId, Day1.AddHours(1), -5m);
                break;
            case "amount":
                await PutTransactionAsync(api, b, TransactionForm(accountId, Day2, b, -50m));
                break;
            case "date":
                await PutTransactionAsync(api, c, TransactionForm(accountId, Day1.AddDays(-1), c, 7m));
                break;
            case "no":
                await PutTransactionAsync(api, b, TransactionForm(accountId, Day2, b, -30m, no: 3));
                break;
            case "delete":
                await OkAsync(api.DeleteAsync($"{TransactionRoute}/{b}"));
                break;
        }

        await RunDueAsync(fixture, clock);

        // Assert
        (await BalancesAsync(fixture, a, b, c)).Should().Equal(first, second, third);
        if (inserted is { } d) (await BalancesAsync(fixture, d)).Should().Equal(1_000_095m);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(current);
    }

    /// <summary>
    ///     (EN) A move recalculates the rows and the balance of both the old and the new account.<br />
    ///     (VI) Chuyển account thì tính lại các dòng và số dư của cả account cũ và account mới.
    /// </summary>
    [Fact]
    public async Task Run_Should_Recalculate_Both_Accounts_After_A_Move()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-move");
        var source = await api.CreateAccountAsync("Source account");
        var target = await api.CreateAccountAsync("Target account");
        var moved = await CreateTransactionAsync(api, source, Day1, 100m);
        var stays = await CreateTransactionAsync(api, source, Day2, -30m);
        var other = await CreateTransactionAsync(api, target, Day3, 7m);
        await RunDueAsync(fixture, clock);

        // Act
        await PutTransactionAsync(api, moved, TransactionForm(target, Day1, moved, 100m));
        await RunDueAsync(fixture, clock);

        // Assert
        (await BalancesAsync(fixture, stays, moved, other)).Should().Equal(999_970m, 1_000_100m, 1_000_107m);
        (await CurrentBalanceAsync(fixture, source)).Should().Be(999_970m);
        (await CurrentBalanceAsync(fixture, target)).Should().Be(1_000_107m);
    }

    /// <summary>
    ///     (EN) An edit of InitialBalance or InitDate recalculates the account from its first row, so a wrong balance stored
    ///     on that row is replaced too.<br />
    ///     (VI) Sửa InitialBalance hoặc InitDate thì tính lại account từ dòng đầu, nên số dư sai đang lưu ở dòng đó cũng
    ///     được thay.
    /// </summary>
    [Theory]
    [InlineData("1000000", "1999-01-01", 1_000_100, 1_000_070)]
    [InlineData("2000000", BackendFinanceClient.PastInitDate, 2_000_100, 2_000_070)]
    public async Task Run_Should_Recalculate_From_The_First_Row_After_An_Opening_Edit(string initialBalance,
        string initDate, int first, int second)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-opening");
        var accountId = await api.CreateAccountAsync("Opening account");
        var a = await CreateTransactionAsync(api, accountId, Day1, 100m);
        var b = await CreateTransactionAsync(api, accountId, Day2, -30m);
        await RunDueAsync(fixture, clock);
        await fixture.ExecuteSqlAsync("UPDATE transactions SET balance = 5 WHERE id = @id",
            new NpgsqlParameter("id", a));

        // Act
        await OkAsync(api.PutFormAsync($"{AccountRoute}/{accountId}", new Dictionary<string, string>
        {
            ["Id"] = accountId.ToString(), ["Name"] = "Opening account", ["Type"] = "Bank", ["Currency"] = "VND",
            ["InitialBalance"] = initialBalance, ["InitDate"] = initDate
        }));
        await RunDueAsync(fixture, clock);

        // Assert
        (await BalancesAsync(fixture, a, b)).Should().Equal(first, second);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(second);
    }

    /// <summary>
    ///     (EN) The actual transaction created by a record payment or by a debt payment is calculated into the account.<br />
    ///     (VI) Giao dịch thực do ghi nhận thanh toán kỳ hoặc thanh toán nợ tạo ra được tính vào tài khoản.
    /// </summary>
    [Theory]
    [InlineData("record payment", 999_900)]
    [InlineData("debt payment", 999_150)]
    public async Task Run_Should_Include_The_Actual_Transaction_Of_A_Payment(string kind, int expected)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-payment");
        var accountId = await api.CreateAccountAsync("Paying account");

        // Act
        if (kind == "record payment")
            await OkAsync(api.RecordPaymentAsync(await api.CreateExpectedAsync(Day2, 100m, accountId: accountId)));
        else
            await OkAsync(api.PostJsonAsync($"/internal/debt/{Guid.NewGuid()}/payments/{Guid.NewGuid()}/record", new
            {
                mode = "create", direction = "borrow", principal = 800m, interest = 50m, accountId,
                paymentDate = "2026-03-10", debtName = "Car loan"
            }));
        await RunDueAsync(fixture, clock);

        // Assert
        var balances = await fixture.ReadAsync(database => database.Transactions.AsNoTracking()
            .Where(row => row.AccountId == accountId).Select(row => row.Balance).ToListAsync());
        balances.Should().Equal(expected);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(expected);
    }

    /// <summary>
    ///     (EN) The date orders first; rows of the same time are ordered by No, then by Id, and rows without a No go last,
    ///     whatever order they were stored in.<br />
    ///     (VI) Ngày xếp trước; dòng cùng thời điểm xếp theo No rồi Id, dòng không có No xếp cuối, bất kể thứ tự lưu.
    /// </summary>
    [Fact]
    public async Task Run_Should_Order_Rows_Of_The_Same_Time_By_No_Then_Id_With_A_Missing_No_Last()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-ties");
        var accountId = await api.CreateAccountAsync("Tie account");

        Transaction Tie(DateTime date, decimal amount, double? no, string id) =>
            Row(api.UserId, accountId, date, amount, no, Guid.Parse(id));

        var earlier = Tie(Day1, 1m, 99, "99999999-0000-0000-0000-000000000000");
        var firstId = Tie(Day2, 4_000m, 1, "00000000-0000-0000-0000-000000000009");
        var lastId = Tie(Day2, 300m, 1, "ffffffff-0000-0000-0000-000000000001");
        var secondNo = Tie(Day2, 50_000m, 2, "00000000-0000-0000-0000-000000000001");
        var noNoFirstId = Tie(Day2, 20m, null, "00000000-0000-0000-0000-000000000002");
        var noNoLastId = Tie(Day2, 600_000m, null, "eeeeeeee-0000-0000-0000-000000000000");
        // One save per row, last position first: the stored order must not decide the result.
        foreach (var row in new[] { noNoLastId, noNoFirstId, secondNo, lastId, firstId, earlier })
            await SaveAsync(fixture, row);
        await MarkDueAsync(fixture, clock, api.UserId, accountId);

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await BalancesAsync(fixture, earlier.Id, firstId.Id, lastId.Id, secondNo.Id, noNoFirstId.Id, noNoLastId.Id))
            .Should().Equal(1_000_001m, 1_004_001m, 1_004_301m, 1_054_301m, 1_054_321m, 1_654_321m);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(1_654_321m);
    }

    /// <summary>
    ///     (EN) Balances below zero are stored on the rows and on the account.<br />
    ///     (VI) Số dư âm được lưu ở dòng và tài khoản.
    /// </summary>
    [Fact]
    public async Task Run_Should_Store_Negative_Balances()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-negative");
        var accountId = await api.CreateAccountAsync("Overdrawn account");
        var spend = await CreateTransactionAsync(api, accountId, Day1, -1_500_000m);
        var income = await CreateTransactionAsync(api, accountId, Day2, 200_000m);

        // Act
        await RunDueAsync(fixture, clock);

        // Assert
        (await BalancesAsync(fixture, spend, income)).Should().Equal(-500_000m, -300_000m);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(-300_000m);
    }

    /// <summary>
    ///     (EN) When the last transaction of an account is deleted, the account balance returns to its initial balance.<br />
    ///     (VI) Khi xóa giao dịch cuối cùng của account, số dư tài khoản trở về số dư ban đầu.
    /// </summary>
    [Fact]
    public async Task Run_Should_Reset_The_Account_To_The_Initial_Balance_When_No_Transaction_Is_Left()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-empty");
        var accountId = await api.CreateAccountAsync("Emptied account");
        var id = await CreateTransactionAsync(api, accountId, Day1, 500m);
        await RunDueAsync(fixture, clock);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(1_000_500m);

        // Act
        await OkAsync(api.DeleteAsync($"{TransactionRoute}/{id}"));
        await RunDueAsync(fixture, clock);

        // Assert
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(1_000_000m);
        (await StateAsync(fixture, accountId)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);
    }

    /// <summary>
    ///     (EN) A soft deleted account whose transaction was edited is still calculated.<br />
    ///     (VI) Account đã xóa mềm có giao dịch vừa sửa vẫn được tính.
    /// </summary>
    [Fact]
    public async Task Run_Should_Calculate_A_Soft_Deleted_Account()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-deleted-account");
        var accountId = await api.CreateAccountAsync("Deleted account");
        var id = await CreateTransactionAsync(api, accountId, Day2);
        await OkAsync(api.DeleteAsync($"{AccountRoute}/{accountId}"));
        await PutTransactionAsync(api, id, TransactionForm(accountId, Day2, id, -25m));

        // Act
        await RunDueAsync(fixture, clock);

        // Assert
        (await BalancesAsync(fixture, id)).Should().Equal(999_975m);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(999_975m);
    }

    /// <summary>
    ///     (EN) A soft deleted row and a row of another owner on the same account are neither counted nor written.<br />
    ///     (VI) Dòng đã xóa mềm và dòng của owner khác trên cùng account không được tính cũng không bị ghi.
    /// </summary>
    [Fact]
    public async Task Run_Should_Neither_Count_Nor_Write_Deleted_Rows_And_Rows_Of_Another_Owner()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-excluded");
        var accountId = await api.CreateAccountAsync("Excluding account");
        var first = Row(api.UserId, accountId, Day1, 100m);
        var deleted = Row(api.UserId, accountId, Day2, -30m);
        deleted.IsDeleted = "20260310090000";
        deleted.Balance = 777m;
        var foreign = Row(Guid.NewGuid(), accountId, Day2, 5_000m);
        foreign.Balance = 888m;
        var last = Row(api.UserId, accountId, Day3, 7m);
        await SaveAsync(fixture, first, deleted, foreign, last);
        await MarkDueAsync(fixture, clock, api.UserId, accountId);

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await BalancesAsync(fixture, first.Id, deleted.Id, foreign.Id, last.Id))
            .Should().Equal(1_000_100m, 777m, 888m, 1_000_107m);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(1_000_107m);
    }

    /// <summary>
    ///     (EN) Only rows from the marked date on are written, the marked instant included, and only those whose balance
    ///     differs; the sum still starts at the first row, so a wrong balance stored before the position does not spread.
    ///     The session time zone of the database is not UTC.<br />
    ///     (VI) Chỉ ghi các dòng từ ngày được đánh dấu, kể cả đúng thời điểm đó, và chỉ dòng có số dư khác; tổng vẫn cộng
    ///     từ dòng đầu nên số dư sai lưu trước vị trí không lan sang. Múi giờ phiên của database không phải UTC.
    /// </summary>
    [Fact]
    public async Task Run_Should_Write_Only_From_The_Marked_Position_While_Summing_From_The_First_Row()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-position");
        var accountId = await api.CreateAccountAsync("Positioned account");
        var before = Row(api.UserId, accountId, Day1, 100m);
        before.Balance = 1m;
        var atPosition = Row(api.UserId, accountId, Day2, -30m);
        atPosition.Balance = 2m;
        var alreadyRight = Row(api.UserId, accountId, Day3, 7m);
        alreadyRight.Balance = 1_000_077m;
        await SaveAsync(fixture, before, atPosition, alreadyRight);
        await MarkDueAsync(fixture, clock, api.UserId, accountId, from: Day2);
        var version = await RowVersionAsync(fixture, alreadyRight.Id);
        // A position read as a time with zone would move by seven hours in this database.
        var database = new NpgsqlConnectionStringBuilder(fixture.ConnectionString).Database;
        await fixture.ExecuteSqlAsync($"ALTER DATABASE \"{database}\" SET timezone TO 'Asia/Ho_Chi_Minh'");
        await using (var pooled = new NpgsqlConnection(fixture.ConnectionString))
            NpgsqlConnection.ClearPool(pooled);

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await BalancesAsync(fixture, before.Id, atPosition.Id, alreadyRight.Id))
            .Should().Equal(1m, 1_000_070m, 1_000_077m);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(1_000_077m);
        (await RowVersionAsync(fixture, alreadyRight.Id)).Should().Be(version, "an equal balance is not rewritten");
    }

    /// <summary>
    ///     (EN) The service runs a mark only in the scope of its owner and only with the due time the mark still has.<br />
    ///     (VI) Service chỉ chạy dấu trong scope của đúng owner và chỉ với thời điểm đến hạn mà dấu còn giữ.
    /// </summary>
    [Fact]
    public async Task RecalculateAsync_Should_Do_Nothing_For_Another_Owner_Or_Another_Due_Time()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-service");
        var accountId = await api.CreateAccountAsync("Service account");
        var id = await CreateTransactionAsync(api, accountId, Day2);
        clock.Advance(PastQuietTime);
        var dueAt = (await StateAsync(fixture, accountId)).DueAt;

        Task RecalculateAsync(Guid owner, DateTime due) => fixture.WithOwnerAsync(owner, services =>
            services.GetRequiredService<IBalanceRecalculationService>().RecalculateAsync(accountId, due));

        // Act
        await RecalculateAsync(Guid.NewGuid(), dueAt);
        await RecalculateAsync(api.UserId, dueAt.AddSeconds(-1));

        // Assert
        (await BalancesAsync(fixture, id)).Should().Equal((decimal?)null);
        (await StateAsync(fixture, accountId)).Status.Should().Be(BalanceRecalculationStatus.Pending);

        // Act
        await RecalculateAsync(api.UserId, dueAt);

        // Assert
        (await BalancesAsync(fixture, id)).Should().Equal(999_990m);
        (await StateAsync(fixture, accountId)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);
    }

    // ------------------------------------------------------------------ available limit of a credit card

    /// <summary>
    ///     (EN) With CreditLimit 50,000,000 and InitialBalance -2,000,000, an expense of 500,000, a row that raises the
    ///     limit by 10,000,000 and a payment of 2,500,000 give 47,500,000, 57,500,000 and 60,000,000, the last one also on
    ///     the account. With the expense changed to 700,000 the next run lowers all of them by 200,000.<br />
    ///     (VI) Với CreditLimit 50.000.000 và InitialBalance -2.000.000, khoản chi 500.000, dòng tăng hạn mức 10.000.000 và
    ///     khoản trả 2.500.000 cho 47.500.000, 57.500.000 và 60.000.000, số cuối cũng nằm ở account. Sửa khoản chi thành
    ///     700.000 thì lượt sau giảm tất cả 200.000.
    /// </summary>
    [Fact]
    public async Task Run_Should_Write_The_Available_Limit_Of_Every_Row_And_Of_The_Card()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card");
        var card = await CreateCardAsync(api, "50000000", "-2000000");
        var expense = await CreateTransactionAsync(api, card, Day1, -500_000m);
        var raise = await CreateTransactionAsync(api, card, Day2, 0m, increase: 10_000_000m);
        var payment = await CreateTransactionAsync(api, card, Day3, 2_500_000m);

        // Act
        await RunDueAsync(fixture, clock);

        // Assert
        (await LimitsAsync(fixture, expense, raise, payment)).Should().Equal(47_500_000m, 57_500_000m, 60_000_000m);
        (await BalancesAsync(fixture, expense, raise, payment)).Should().Equal(-2_500_000m, -2_500_000m, 0m);
        (await AccountLimitAsync(fixture, card)).Should().Be(60_000_000m);
        (await CurrentBalanceAsync(fixture, card)).Should().Be(0m);

        // Act
        await PutTransactionAsync(api, expense, TransactionForm(card, Day1, expense, -700_000m));
        await RunDueAsync(fixture, clock);

        // Assert
        (await LimitsAsync(fixture, expense, raise, payment)).Should().Equal(47_300_000m, 57_300_000m, 59_800_000m);
        (await AccountLimitAsync(fixture, card)).Should().Be(59_800_000m);
    }

    /// <summary>
    ///     (EN) An increase of the credit limit counts from its row on, on a row without income or expense too, and a
    ///     negative one lowers the limit, below zero included.<br />
    ///     (VI) Tăng hạn mức được tính từ dòng của nó trở đi, kể cả dòng không có thu chi, và số âm làm giảm hạn mức, kể cả
    ///     xuống dưới 0.
    /// </summary>
    [Fact]
    public async Task Run_Should_Apply_Every_Increase_Of_The_Credit_Limit_From_Its_Row_On()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-increase");
        var card = await CreateCardAsync(api, "1000000", "0");
        var spend = await CreateTransactionAsync(api, card, Day1, -100_000m);
        var raise = await CreateTransactionAsync(api, card, Day2, 0m, increase: 500_000m);
        var lower = await CreateTransactionAsync(api, card, Day2.AddHours(1), -50_000m, increase: -300_000m);
        var cut = await CreateTransactionAsync(api, card, Day3, 0m, increase: -2_000_000m);

        // Act
        await RunDueAsync(fixture, clock);

        // Assert
        (await LimitsAsync(fixture, spend, raise, lower, cut))
            .Should().Equal(900_000m, 1_400_000m, 1_050_000m, -950_000m);
        (await BalancesAsync(fixture, spend, raise, lower, cut))
            .Should().Equal(-100_000m, -100_000m, -150_000m, -150_000m);
        (await AccountLimitAsync(fixture, card)).Should().Be(-950_000m);
    }

    /// <summary>
    ///     (EN) Spending over the limit gives a negative available limit, and paying more than the debt gives one above the
    ///     credit limit.<br />
    ///     (VI) Chi vượt hạn mức cho số khả dụng âm, trả dư nợ cho số khả dụng lớn hơn hạn mức.
    /// </summary>
    [Fact]
    public async Task Run_Should_Store_A_Limit_Below_Zero_And_One_Above_The_Credit_Limit()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-over");
        var card = await CreateCardAsync(api, "1000000", "0");
        var overspend = await CreateTransactionAsync(api, card, Day1, -1_500_000m);
        var overpay = await CreateTransactionAsync(api, card, Day2, 2_000_000m);

        // Act
        await RunDueAsync(fixture, clock);

        // Assert
        (await LimitsAsync(fixture, overspend, overpay)).Should().Equal(-500_000m, 1_500_000m);
        (await AccountLimitAsync(fixture, card)).Should().Be(1_500_000m);
    }

    /// <summary>
    ///     (EN) A card without transactions, one that never had any or whose last one was deleted, gets CreditLimit plus
    ///     InitialBalance.<br />
    ///     (VI) Thẻ không có giao dịch, chưa từng có hoặc vừa xóa dòng cuối, nhận CreditLimit cộng InitialBalance.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_Give_A_Card_Without_Transactions_CreditLimit_Plus_InitialBalance(bool hadRow)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-empty");
        var card = await CreateCardAsync(api, "5000000", "-1000000");
        Guid? row = null;
        if (hadRow)
        {
            row = await CreateTransactionAsync(api, card, Day1, -10m, increase: 100_000m);
            await RunDueAsync(fixture, clock);
            (await AccountLimitAsync(fixture, card)).Should().Be(4_099_990m);
        }

        // Act
        if (row is { } id) await OkAsync(api.DeleteAsync($"{TransactionRoute}/{id}"));
        else await PutCardAsync(api, card, "8000000", "-1000000");
        await RunDueAsync(fixture, clock);

        // Assert
        (await AccountLimitAsync(fixture, card)).Should().Be(hadRow ? 4_000_000m : 7_000_000m);
        (await StateAsync(fixture, card)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);
    }

    /// <summary>
    ///     (EN) A card without CreditLimit keeps its balances calculated, and an available limit stored before is emptied
    ///     on the account and on every row, also on a row whose balance is already right.<br />
    ///     (VI) Thẻ chưa có CreditLimit vẫn được tính số dư, và số khả dụng lưu trước đó bị để trống ở account và mọi dòng,
    ///     kể cả dòng đã đúng số dư.
    /// </summary>
    [Fact]
    public async Task Run_Should_Empty_The_Limits_Of_A_Card_Without_CreditLimit()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-no-limit");
        var card = await CreateCardAsync(api, null, "-2000000");
        var balanced = await CreateTransactionAsync(api, card, Day1, -10m, increase: 1_000_000m);
        var open = await CreateTransactionAsync(api, card, Day2, -20m);
        await StoreLimitsAsync(fixture, card, 777m);
        await fixture.ExecuteSqlAsync("UPDATE transactions SET balance = -2000010 WHERE id = @id",
            new NpgsqlParameter("id", balanced));

        // Act
        await RunDueAsync(fixture, clock);

        // Assert
        (await LimitsAsync(fixture, balanced, open)).Should().Equal((decimal?)null, null);
        (await AccountLimitAsync(fixture, card)).Should().BeNull();
        (await BalancesAsync(fixture, balanced, open)).Should().Equal(-2_000_010m, -2_000_030m);
    }

    /// <summary>
    ///     (EN) A row is written when its available limit is wrong or empty although its balance is right, and when its
    ///     balance is wrong although its limit is right; a row with both right is not rewritten.<br />
    ///     (VI) Dòng được ghi khi số khả dụng sai hoặc trống dù số dư đúng, và khi số dư sai dù số khả dụng đúng; dòng đúng
    ///     cả hai không bị ghi lại.
    /// </summary>
    [Fact]
    public async Task Run_Should_Write_A_Row_Whose_Balance_Or_Available_Limit_Differs()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-differs");
        var card = await CreateCardAsync(api, "1000000", "0");

        Transaction Stored(DateTime date, decimal amount, decimal balance, decimal? limit)
        {
            var row = Row(api.UserId, card, date, amount);
            row.Balance = balance;
            row.AvailableLimit = limit;
            return row;
        }

        var wrongLimit = Stored(Day1, -100m, -100m, 1m);
        var emptyLimit = Stored(Day2, -200m, -300m, null);
        var wrongBalance = Stored(Day2.AddHours(1), -300m, 1m, 999_400m);
        var right = Stored(Day3, -400m, -1_000m, 999_000m);
        await SaveAsync(fixture, wrongLimit, emptyLimit, wrongBalance, right);
        await MarkDueAsync(fixture, clock, api.UserId, card);
        var version = await RowVersionAsync(fixture, right.Id);

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await LimitsAsync(fixture, wrongLimit.Id, emptyLimit.Id, wrongBalance.Id, right.Id))
            .Should().Equal(999_900m, 999_700m, 999_400m, 999_000m);
        (await BalancesAsync(fixture, wrongLimit.Id, emptyLimit.Id, wrongBalance.Id, right.Id))
            .Should().Equal(-100m, -300m, -600m, -1_000m);
        (await RowVersionAsync(fixture, right.Id)).Should().Be(version, "equal numbers are not rewritten");
    }

    /// <summary>
    ///     (EN) On a bank, wallet, debit card or cash account with a CreditLimit and increases, a run writes the balances
    ///     only: the available limits of the account and of its rows stay, and a row with a right balance is not
    ///     rewritten.<br />
    ///     (VI) Với tài khoản ngân hàng, ví, thẻ ghi nợ hoặc tiền mặt có CreditLimit và tăng hạn mức, lượt tính chỉ ghi số
    ///     dư: số khả dụng của account và các dòng giữ nguyên, dòng đã đúng số dư không bị ghi lại.
    /// </summary>
    [Theory]
    [InlineData("Bank")]
    [InlineData("Wallet")]
    [InlineData("DebitCard")]
    [InlineData("Cash")]
    public async Task Run_Should_Never_Write_The_Available_Limit_Of_Another_Account_Type(string type)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-other-type");
        var form = AccountForm(type, "5000000", "1000000");
        form["AvailableLimit"] = "777";
        var accountId = (await OkAsync(api.PostFormAsync(AccountRoute, form))).GetProperty("id").GetGuid();
        var sentForm = TransactionForm(accountId, Day1, amount: -10m, increase: 1_000m);
        sentForm["AvailableLimit"] = "123";
        var sent = (await OkAsync(api.PostFormAsync(TransactionRoute, sentForm))).GetProperty("id").GetGuid();
        var empty = await CreateTransactionAsync(api, accountId, Day2, -20m);
        await fixture.ExecuteSqlAsync("UPDATE transactions SET balance = 999990 WHERE id = @id",
            new NpgsqlParameter("id", sent));
        var version = await RowVersionAsync(fixture, sent);

        // Act
        await RunDueAsync(fixture, clock);

        // Assert
        (await BalancesAsync(fixture, sent, empty)).Should().Equal(999_990m, 999_970m);
        (await LimitsAsync(fixture, sent, empty)).Should().Equal(123m, null);
        (await AccountLimitAsync(fixture, accountId)).Should().Be(777m);
        (await RowVersionAsync(fixture, sent)).Should().Be(version);
    }

    /// <summary>
    ///     (EN) The increases of a soft deleted row and of a row of another owner on the card are not counted, and their
    ///     available limits are not written.<br />
    ///     (VI) Tăng hạn mức của dòng đã xóa mềm và của dòng owner khác trên thẻ không được tính, và số khả dụng của chúng
    ///     không bị ghi.
    /// </summary>
    [Fact]
    public async Task Run_Should_Neither_Count_Nor_Write_The_Limits_Of_Deleted_And_Foreign_Rows()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-excluded");
        var card = await CreateCardAsync(api, "10000000", "0");
        var first = Row(api.UserId, card, Day1, -100m);
        var deleted = Row(api.UserId, card, Day2, -30m);
        deleted.IsDeleted = "20260310090000";
        deleted.IncreaseCreditLimit = 700_000m;
        deleted.AvailableLimit = 777m;
        var foreign = Row(Guid.NewGuid(), card, Day2, 5_000m);
        foreign.IncreaseCreditLimit = 5_000_000m;
        foreign.AvailableLimit = 888m;
        var last = Row(api.UserId, card, Day3, -7m);
        await SaveAsync(fixture, first, deleted, foreign, last);
        await MarkDueAsync(fixture, clock, api.UserId, card);

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await LimitsAsync(fixture, first.Id, deleted.Id, foreign.Id, last.Id))
            .Should().Equal(9_999_900m, 777m, 888m, 9_999_893m);
        (await AccountLimitAsync(fixture, card)).Should().Be(9_999_893m);
    }

    /// <summary>
    ///     (EN) From a marked date on the limits are written and add every increase from the first row; a row before the
    ///     position keeps its wrong numbers, and the account counts every increase.<br />
    ///     (VI) Từ ngày được đánh dấu, số khả dụng được ghi và cộng mọi tăng hạn mức từ dòng đầu; dòng trước vị trí giữ số
    ///     sai, còn account tính đủ mọi tăng hạn mức.
    /// </summary>
    [Fact]
    public async Task Run_Should_Write_Limits_From_The_Marked_Position_While_Adding_Every_Increase()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-position");
        var card = await CreateCardAsync(api, "1000000", "0");
        var before = Row(api.UserId, card, Day1, -100m);
        before.IncreaseCreditLimit = 50_000m;
        before.Balance = 1m;
        before.AvailableLimit = 1m;
        var atPosition = Row(api.UserId, card, Day2, -30m);
        atPosition.Balance = -130m;
        atPosition.AvailableLimit = 2m;
        var after = Row(api.UserId, card, Day3, -7m);
        after.IncreaseCreditLimit = 3_000m;
        await SaveAsync(fixture, before, atPosition, after);
        await MarkDueAsync(fixture, clock, api.UserId, card, from: Day2);

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await LimitsAsync(fixture, before.Id, atPosition.Id, after.Id)).Should().Equal(1m, 1_049_870m, 1_052_863m);
        (await BalancesAsync(fixture, before.Id, atPosition.Id, after.Id)).Should().Equal(1m, -130m, -137m);
        (await AccountLimitAsync(fixture, card)).Should().Be(1_052_863m);
    }

    /// <summary>
    ///     (EN) Increases of rows of the same time are added by No, then by Id, and rows without a No go last, as the
    ///     balances are.<br />
    ///     (VI) Tăng hạn mức của các dòng cùng thời điểm được cộng theo No rồi Id, dòng không có No xếp cuối, như số dư.
    /// </summary>
    [Fact]
    public async Task Run_Should_Add_Increases_Of_The_Same_Time_By_No_Then_Id_With_A_Missing_No_Last()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-ties");
        var card = await CreateCardAsync(api, "10000000", "0");

        Transaction Tie(decimal amount, decimal? increase, double? no, string id)
        {
            var row = Row(api.UserId, card, Day2, amount, no, Guid.Parse(id));
            row.IncreaseCreditLimit = increase;
            return row;
        }

        var firstId = Tie(-200m, 3_000m, 1, "00000000-0000-0000-0000-000000000009");
        var lastId = Tie(0m, 40_000m, 1, "ffffffff-0000-0000-0000-000000000001");
        var secondNo = Tie(-500_000m, null, 2, "00000000-0000-0000-0000-000000000001");
        var noNoFirstId = Tie(0m, -6_000_000m, null, "00000000-0000-0000-0000-000000000002");
        var noNoLastId = Tie(7m, 70m, null, "eeeeeeee-0000-0000-0000-000000000000");
        // One save per row, last position first: the stored order must not decide the result.
        foreach (var row in new[] { noNoLastId, noNoFirstId, secondNo, lastId, firstId })
            await SaveAsync(fixture, row);
        await MarkDueAsync(fixture, clock, api.UserId, card);

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await LimitsAsync(fixture, firstId.Id, lastId.Id, secondNo.Id, noNoFirstId.Id, noNoLastId.Id))
            .Should().Equal(10_002_800m, 10_042_800m, 9_542_800m, 3_542_800m, 3_542_877m);
        (await AccountLimitAsync(fixture, card)).Should().Be(3_542_877m);
    }

    // ------------------------------------------------------------------ available limit and the lock

    /// <summary>
    ///     (EN) A run writes no locked row of a card, whatever numbers the row holds and with the lock triggers off, while
    ///     the rows after the marker and the account count the locked rows.<br />
    ///     (VI) Lượt tính không ghi dòng khóa nào của thẻ, dù dòng giữ số gì và đã tắt trigger khóa, còn dòng sau mốc và
    ///     account vẫn tính cả dòng khóa.
    /// </summary>
    [Fact]
    public async Task Run_Should_Not_Write_Locked_Rows_Of_A_Card()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-locked");
        var card = await CreateCardAsync(api, "10000000", "0");
        var first = await CreateTransactionAsync(api, card, Day1, -100m, increase: 1_000m);
        var marker = await CreateTransactionAsync(api, card, Day2, -200m);
        var after = await CreateTransactionAsync(api, card, Day3, -300m);
        await RunDueAsync(fixture, clock);
        await LockToAsync(api, card, marker);
        await BalanceLockWritePathPostgresTests.DisableLockTriggersAsync(fixture);
        await StoreLimitsAsync(fixture, card, 5m);
        await fixture.ExecuteSqlAsync("UPDATE transactions SET available_limit = NULL WHERE id = @id",
            new NpgsqlParameter("id", marker));
        await MarkAgainAsync(fixture, clock, card);
        var versions = (await RowVersionAsync(fixture, first), await RowVersionAsync(fixture, marker));

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await LimitsAsync(fixture, first, marker, after)).Should().Equal(5m, null, 10_000_400m);
        (await RowVersionAsync(fixture, first), await RowVersionAsync(fixture, marker)).Should().Be(versions);
        (await AccountLimitAsync(fixture, card)).Should().Be(10_000_400m);
        (await StateAsync(fixture, card)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);
    }

    /// <summary>
    ///     (EN) The first CreditLimit entered while rows are locked leaves the locked rows without a limit; the rows after
    ///     the marker and the account get it, with the increases of the locked rows.<br />
    ///     (VI) Nhập CreditLimit lần đầu khi còn dòng khóa thì dòng khóa vẫn không có số khả dụng; dòng sau mốc và account
    ///     nhận số đúng, gồm cả tăng hạn mức của dòng khóa.
    /// </summary>
    [Fact]
    public async Task Run_Should_Compute_Unlocked_Rows_After_The_First_CreditLimit_Of_A_Locked_Card()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-card-first-limit");
        var card = await CreateCardAsync(api, null, "-2000000");
        var first = await CreateTransactionAsync(api, card, Day1, -100_000m, increase: 1_000_000m);
        var marker = await CreateTransactionAsync(api, card, Day2, -200_000m);
        var after = await CreateTransactionAsync(api, card, Day3, -300_000m);
        await RunDueAsync(fixture, clock);
        await LockToAsync(api, card, marker);
        var versions = (await RowVersionAsync(fixture, first), await RowVersionAsync(fixture, marker));

        // Act
        await PutCardAsync(api, card, "10000000", "-2000000");
        await RunDueAsync(fixture, clock);

        // Assert
        (await LimitsAsync(fixture, first, marker, after)).Should().Equal(null, null, 8_400_000m);
        (await RowVersionAsync(fixture, first), await RowVersionAsync(fixture, marker)).Should().Be(versions);
        (await AccountLimitAsync(fixture, card)).Should().Be(8_400_000m);
        (await StateAsync(fixture, card)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);
    }

    /// <summary>
    ///     (EN) Rows locked before the first CreditLimit keep no limit after unlock, also when the job runs, until the user
    ///     requests a recalculation from the first row; then they get 8,900,000 and 8,700,000, and the row after them and
    ///     the account 8,400,000. A statement limit that differs on the first row then refuses the lock with 409
    ///     available_limit_lock_mismatch and locks no row; the equal number locks.<br />
    ///     (VI) Dòng bị khóa trước khi có CreditLimit lần đầu vẫn không có số khả dụng sau khi mở khóa, kể cả khi job chạy,
    ///     cho tới khi user yêu cầu tính lại từ dòng đầu; khi đó chúng nhận 8.900.000 và 8.700.000, dòng sau và account nhận
    ///     8.400.000. Sau đó số ngân hàng báo lệch ở dòng đầu làm việc khóa bị từ chối 409 available_limit_lock_mismatch và
    ///     không dòng nào bị khóa; số khớp thì khóa được.
    /// </summary>
    [Fact]
    public async Task Run_Should_Compute_Formerly_Locked_Rows_Only_After_Unlock_And_A_Recalculation_Request()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        // The host of the fixture has recalculation off and refuses the request. This one has it on and no job, so only
        // RunDueAsync calculates.
        var host = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.PostConfigure<BalanceRecalculationSettings>(settings => settings.Enabled = true);
            services.Remove(services.Single(service =>
                service.ImplementationType == typeof(BalanceRecalculationWorker)));
        }));
        using var api = BackendFinanceClient.Authenticate(host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        }), await fixture.LoginTokenAsync("recalc-card-unlocked"));
        var card = await CreateCardAsync(api, null, "-2000000");
        var first = await CreateTransactionAsync(api, card, Day1, -100_000m, increase: 1_000_000m);
        var marker = await CreateTransactionAsync(api, card, Day2, -200_000m);
        var after = await CreateTransactionAsync(api, card, Day3, -300_000m);
        await RunDueAsync(fixture, clock);
        await LockToAsync(api, card, marker);
        await PutCardAsync(api, card, "10000000", "-2000000");
        await RunDueAsync(fixture, clock);
        (await LimitsAsync(fixture, first, marker, after)).Should().Equal(null, null, 8_400_000m);

        // Act: unlock all rows, then let the job run without a request
        await OkAsync(api.PostFormAsync($"{AccountRoute}/{card}/unlock-balance", new Dictionary<string, string>()));
        await RunDueAsync(fixture, clock);

        // Assert
        (await LockedRowsAsync(fixture, card)).Should().BeEmpty();
        (await LimitsAsync(fixture, first, marker, after)).Should().Equal(null, null, 8_400_000m);

        // Act: the user requests the recalculation from the first row
        using (var requested = await api.PostFormAsync($"{AccountRoute}/{card}/recalculate-balance/{first}",
                   new Dictionary<string, string>()))
            requested.StatusCode.Should().Be(HttpStatusCode.Accepted, await requested.Content.ReadAsStringAsync());
        await RunDueAsync(fixture, clock);

        // Assert
        (await LimitsAsync(fixture, first, marker, after)).Should().Equal(8_900_000m, 8_700_000m, 8_400_000m);
        (await BalancesAsync(fixture, first, marker, after)).Should().Equal(-2_100_000m, -2_300_000m, -2_600_000m);
        (await AccountLimitAsync(fixture, card)).Should().Be(8_400_000m);
        (await CurrentBalanceAsync(fixture, card)).Should().Be(-2_600_000m);
        (await StateAsync(fixture, card)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);

        // Arrange: a PUT without IncreaseCreditLimit would clear it, so the form sends it again
        var form = TransactionForm(card, Day1, first, -100_000m, increase: 1_000_000m);
        form["AvailableLimitBank"] = "8950000";
        await PutTransactionAsync(api, first, form);
        await RunDueAsync(fixture, clock);
        var version = (await OkAsync(api.GetAsync($"{TransactionRoute}/{marker}"))).GetProperty("version").GetString()!;

        // Act
        using var refused = await api.PostFormAsync($"{AccountRoute}/{card}/lock-balance/{marker}",
            new Dictionary<string, string> { ["version"] = version });

        // Assert
        var body = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, body);
        using var error = JsonDocument.Parse(body);
        error.RootElement.GetProperty("code").GetString().Should().Be("available_limit_lock_mismatch");
        (await LockedRowsAsync(fixture, card)).Should().BeEmpty();

        // Act
        form["AvailableLimitBank"] = "8900000";
        await PutTransactionAsync(api, first, form);
        await RunDueAsync(fixture, clock);
        await LockToAsync(api, card, marker);

        // Assert
        (await LockedRowsAsync(fixture, card)).Should().BeEquivalentTo([first, marker]);
    }

    // ------------------------------------------------------------------ when a mark is run

    /// <summary>
    ///     (EN) Writes less than ten seconds apart give one calculation, ten seconds after the last one.<br />
    ///     (VI) Các lần ghi cách nhau dưới mười giây cho một lượt tính, mười giây sau lần ghi cuối.
    /// </summary>
    [Fact]
    public async Task Consecutive_Writes_Should_Give_One_Run_After_The_Quiet_Time()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-quiet");
        var accountId = await api.CreateAccountAsync("Quiet account");
        await CountRunsAsync(fixture);
        List<Guid> ids = [];

        // Act
        foreach (var date in new[] { Day1, Day2, Day3 })
        {
            ids.Add(await CreateTransactionAsync(api, accountId, date));
            clock.Advance(TimeSpan.FromSeconds(9));
            await RunWorkerOnceAsync(fixture);
        }

        var whileWriting = await RunCountAsync(fixture);
        clock.Advance(TimeSpan.FromSeconds(2));
        await RunWorkerOnceAsync(fixture);
        await RunWorkerOnceAsync(fixture);

        // Assert
        whileWriting.Should().Be(0);
        (await RunCountAsync(fixture)).Should().Be(1);
        (await BalancesAsync(fixture, [.. ids])).Should().Equal(999_990m, 999_980m, 999_970m);
    }

    /// <summary>
    ///     (EN) A mark whose due time changed after the worker listed it is left for a later pass.<br />
    ///     (VI) Dấu bị đổi thời điểm đến hạn sau khi worker đã liệt kê được để lại cho lượt sau.
    /// </summary>
    [Fact]
    public async Task Run_Should_Leave_A_Mark_Written_Again_After_It_Was_Listed()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-relisted");
        var accountId = await api.CreateAccountAsync("Relisted account");
        var id = await CreateTransactionAsync(api, accountId, Day2);
        clock.Advance(PastQuietTime);
        await using var held = await HeldLock.HoldAsync(fixture, AccountKey(api.UserId, accountId));
        var run = Task.Run(() => RunWorkerOnceAsync(fixture));
        await WaitForLockWaitersAsync(fixture, 1, run);

        // Act
        await fixture.ExecuteSqlAsync("UPDATE account_balance_states SET due_at = due_at + interval '1 minute'");
        await held.ReleaseAsync();
        await run;

        // Assert
        (await BalancesAsync(fixture, id)).Should().Equal((decimal?)null);
        var state = await StateAsync(fixture, accountId);
        state.Status.Should().Be(BalanceRecalculationStatus.Pending);
        state.FailureCount.Should().Be(0);
    }

    /// <summary>
    ///     (EN) The hosted worker calculates a due account by itself when recalculation is switched on; switched off, nothing
    ///     is calculated and the mark stays.<br />
    ///     (VI) Worker chạy nền tự tính account đến hạn khi bật tính lại; khi tắt thì không tính gì và dấu vẫn còn.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Hosted_Worker_Should_Calculate_Only_When_Switched_On(bool enabled)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        if (enabled) await fixture.StartBalanceWorkerAsync();
        using var api = await fixture.LoginAsync("recalc-switch");
        var accountId = await api.CreateAccountAsync("Switched account");
        var id = await CreateTransactionAsync(api, accountId, Day2);

        // Act
        clock.Advance(PastQuietTime);
        // The worker polls every two real seconds: switched off, wait for more than two polls.
        var limit = TimeSpan.FromSeconds(enabled ? 30 : 5);
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < limit &&
               (await StateAsync(fixture, accountId)).Status == BalanceRecalculationStatus.Pending)
            await Task.Delay(100);

        // Assert
        (await StateAsync(fixture, accountId)).Status.Should()
            .Be(enabled ? BalanceRecalculationStatus.UpToDate : BalanceRecalculationStatus.Pending);
        (await BalancesAsync(fixture, id)).Should().Equal(enabled ? 999_990m : null);
    }

    /// <summary>
    ///     (EN) One pass takes at most 100 due accounts, the earliest due first.<br />
    ///     (VI) Một lượt lấy tối đa 100 account đến hạn, account đến hạn sớm nhất trước.
    /// </summary>
    [Fact]
    public async Task Run_Should_Take_At_Most_100_Due_Accounts_Earliest_First()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        var owner = Guid.NewGuid();
        var accounts = Enumerable.Range(0, 101).Select(index => new Account
        {
            Id = Guid.NewGuid(), UserId = owner, Name = $"Due account {index}", Type = AccountType.Bank,
            Currency = "VND", IsActive = true, InitialBalance = 5m
        }).ToArray();
        await SaveAsync(fixture, accounts);
        // The first account is due last.
        await SaveAsync(fixture, accounts.Select((account, index) => new AccountBalanceState
        {
            UserId = owner, AccountId = account.Id, Status = BalanceRecalculationStatus.Pending,
            DueAt = clock.GetUtcNow().UtcDateTime.AddSeconds(-1 - index)
        }).ToArray());

        Task<List<Guid>> PendingAsync() => fixture.ReadAsync(database => database.AccountBalanceStates.AsNoTracking()
            .Where(state => state.Status == BalanceRecalculationStatus.Pending)
            .Select(state => state.AccountId).ToListAsync());

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await PendingAsync()).Should().Equal(accounts[0].Id);

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await PendingAsync()).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ concurrency

    /// <summary>
    ///     (EN) A create that arrives while a run holds the account waits, leaves its own pending mark, and the next run
    ///     calculates every row.<br />
    ///     (VI) Lệnh tạo đến khi lượt tính đang giữ account thì chờ, để lại dấu đang chờ của nó, và lượt sau tính đủ mọi
    ///     dòng.
    /// </summary>
    [Fact]
    public async Task Write_During_A_Run_Should_Keep_Its_Mark_For_The_Next_Run()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-during");
        var accountId = await api.CreateAccountAsync("Busy account");
        var first = await CreateTransactionAsync(api, accountId, Day2);
        clock.Advance(PastQuietTime);
        await PauseBalanceUpdatesAsync(fixture);
        await using var gate = await HeldLock.HoldAsync(fixture, GateKey);
        var run = Task.Run(() => RunWorkerOnceAsync(fixture));
        await WaitForLockWaitersAsync(fixture, 1, run);
        var create = CreateTransactionAsync(api, accountId, Day1, 100m);
        await WaitForLockWaitersAsync(fixture, 2, run, create);

        // Act
        await gate.ReleaseAsync();
        await run;
        var added = await create;

        // Assert
        (await BalancesAsync(fixture, first, added)).Should().Equal(999_990m, null);
        var state = await StateAsync(fixture, accountId);
        state.Status.Should().Be(BalanceRecalculationStatus.Pending);
        state.RecalculateFrom.Should().Be(Day1);
        state.DueAt.Should().BeCloseTo(clock.GetUtcNow().UtcDateTime.AddSeconds(10), TimeSpan.FromMilliseconds(1));

        // Act
        await RunDueAsync(fixture, clock);

        // Assert
        (await BalancesAsync(fixture, added, first)).Should().Equal(1_000_100m, 1_000_090m);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(1_000_090m);
        (await StateAsync(fixture, accountId)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);
    }

    /// <summary>
    ///     (EN) Twenty creates sent at once, with runs going on between them, end with the balances of the same writes made
    ///     one after another.<br />
    ///     (VI) Hai mươi lệnh tạo gửi cùng lúc, có lượt tính chạy xen kẽ, cho số dư như khi ghi lần lượt.
    /// </summary>
    [Fact]
    public async Task Concurrent_Creates_Should_End_With_The_Balances_Of_Sequential_Writes()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-twenty");
        var accountId = await api.CreateAccountAsync("Twenty writes");
        var numbers = Enumerable.Range(1, 20).ToArray();
        var running = 1_000_000m;
        // Distinct times make the sequential result independent of the arrival order.
        var expected = numbers.Select(number => (decimal?)(running += number % 2 == 0 ? number * 100 : -number))
            .ToArray();

        // Act
        var creates = Task.WhenAll(numbers.Select(number => CreateTransactionAsync(api, accountId,
            Day1.AddMinutes(number), number % 2 == 0 ? number * 100 : -number)));
        while (!creates.IsCompleted)
        {
            await RunDueAsync(fixture, clock);
            await Task.Delay(20);
        }

        var ids = await creates;
        await RunDueAsync(fixture, clock);

        // Assert
        (await BalancesAsync(fixture, ids)).Should().Equal(expected);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(expected[^1]);
        (await StateAsync(fixture, accountId)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);
    }

    /// <summary>
    ///     (EN) Two workers that both listed the same due account calculate it once.<br />
    ///     (VI) Hai worker cùng liệt kê một account đến hạn chỉ tính nó một lần.
    /// </summary>
    [Fact]
    public async Task Two_Workers_Should_Calculate_A_Due_Account_Once()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-two-workers");
        var accountId = await api.CreateAccountAsync("Shared account");
        var id = await CreateTransactionAsync(api, accountId, Day2);
        clock.Advance(PastQuietTime);
        await CountRunsAsync(fixture);
        await PauseBalanceUpdatesAsync(fixture);
        await using var gate = await HeldLock.HoldAsync(fixture, GateKey);
        var first = Task.Run(() => RunWorkerOnceAsync(fixture));
        await WaitForLockWaitersAsync(fixture, 1, first);
        var second = Task.Run(() => RunWorkerOnceAsync(fixture));
        await WaitForLockWaitersAsync(fixture, 2, first, second);

        // Act
        await gate.ReleaseAsync();
        await Task.WhenAll(first, second);

        // Assert
        (await RunCountAsync(fixture)).Should().Be(1);
        (await BalancesAsync(fixture, id)).Should().Equal(999_990m);
        var state = await StateAsync(fixture, accountId);
        state.Status.Should().Be(BalanceRecalculationStatus.UpToDate);
        state.FailureCount.Should().Be(0);
    }

    /// <summary>
    ///     (EN) A text edit that read the row before a run wrote its new balance either fails with a concurrency conflict or
    ///     keeps that new balance; the old balance never comes back.<br />
    ///     (VI) Sửa mô tả đã đọc dòng trước khi lượt tính ghi số dư mới thì hoặc bị lỗi tương tranh hoặc giữ số dư mới; số
    ///     dư cũ không bao giờ quay lại.
    /// </summary>
    [Fact]
    public async Task Put_That_Read_Before_The_Run_Should_Not_Restore_The_Old_Balance()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-stale-put");
        var accountId = await api.CreateAccountAsync("Stale edit account");
        var edited = await CreateTransactionAsync(api, accountId, Day2);
        await RunDueAsync(fixture, clock);
        await CreateTransactionAsync(api, accountId, Day1, 100m);
        (await BalancesAsync(fixture, edited)).Should().Equal(999_990m);
        clock.Advance(PastQuietTime);
        await PauseBalanceUpdatesAsync(fixture);
        await using var gate = await HeldLock.HoldAsync(fixture, GateKey);
        var run = Task.Run(() => RunWorkerOnceAsync(fixture));
        await WaitForLockWaitersAsync(fixture, 1, run);
        var put = api.PutFormAsync($"{TransactionRoute}/{edited}",
            TransactionForm(accountId, Day2, edited, description: "Edited while calculating"));
        await WaitForLockWaitersAsync(fixture, 2, run, put);

        // Act
        await gate.ReleaseAsync();
        await run;
        using var response = await put;

        // Assert
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Conflict], body);
        if (response.StatusCode == HttpStatusCode.Conflict) body.Should().Contain("concurrency_conflict");
        (await BalancesAsync(fixture, edited)).Should().Equal(1_000_090m);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(1_000_090m);
    }

    // ------------------------------------------------------------------ failures

    /// <summary>
    ///     (EN) The account that fails first keeps its rows and balance unchanged with one failure and a retry ten seconds
    ///     later; the other account of the same owner and the account of another owner are calculated in the same pass.<br />
    ///     (VI) Account lỗi đầu tiên giữ nguyên dòng và số dư, ghi một lần lỗi và hẹn thử lại sau mười giây; account khác
    ///     cùng owner và account của owner khác vẫn được tính trong cùng lượt.
    /// </summary>
    [Fact]
    public async Task Failing_Account_Should_Not_Block_Other_Accounts_Or_Owners()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-failing");
        using var otherApi = await fixture.LoginAsync("recalc-failing-other");
        var failing = await api.CreateAccountAsync("Failing account");
        var sameOwner = await api.CreateAccountAsync("Same owner account");
        var otherOwner = await otherApi.CreateAccountAsync("Other owner account");
        var failingRow = await CreateTransactionAsync(api, failing, Day2);
        clock.Advance(TimeSpan.FromSeconds(1));
        var sameOwnerRow = await CreateTransactionAsync(api, sameOwner, Day2);
        var otherOwnerRow = await CreateTransactionAsync(otherApi, otherOwner, Day2);
        await FailCalculationAsync(fixture, failing);

        // Act
        await RunDueAsync(fixture, clock);

        // Assert
        (await BalancesAsync(fixture, failingRow, sameOwnerRow, otherOwnerRow))
            .Should().Equal(null, 999_990m, 999_990m);
        (await CurrentBalanceAsync(fixture, failing)).Should().Be(1_000_000m);
        var state = await StateAsync(fixture, failing);
        state.Status.Should().Be(BalanceRecalculationStatus.Pending);
        state.FailureCount.Should().Be(1);
        state.DueAt.Should().BeCloseTo(clock.GetUtcNow().UtcDateTime.AddSeconds(10), TimeSpan.FromMilliseconds(1));
        (await StateAsync(fixture, sameOwner)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);
        (await StateAsync(fixture, otherOwner)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);
    }

    /// <summary>
    ///     (EN) Failures 1 to 5 are retried after 10, 20, 40, 80 and 160 seconds and not before, and log no error for the
    ///     account; the sixth sets the error status, logs an error for the account and stops. A new write starts the account
    ///     again from no failure. Log messages carry no amount, and no CoreFinance log carries the database error message
    ///     or an exception.<br />
    ///     (VI) Lỗi lần 1 đến 5 được thử lại sau 10, 20, 40, 80 và 160 giây, không sớm hơn, và không ghi log lỗi cho
    ///     account; lần thứ sáu đặt trạng thái lỗi, ghi log lỗi cho account và dừng. Một lần ghi mới chạy lại account từ
    ///     chưa lỗi. Log không chứa số tiền, và không log CoreFinance nào chứa message lỗi database hay exception.
    /// </summary>
    [Fact]
    public async Task Failing_Account_Should_Retry_With_Doubling_Delays_Then_Stop_Until_A_New_Write()
    {
        // Arrange
        var clock = new TestClock();
        var logs = new LogCapture();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock, logs: logs);
        using var api = await fixture.LoginAsync("recalc-retry");
        var accountId = await api.CreateAccountAsync("Retried account");
        var first = await CreateTransactionAsync(api, accountId, Day1, 777_123m);
        await FailCalculationAsync(fixture, accountId);
        clock.Advance(PastQuietTime);
        logs.Messages.Clear();

        bool FromCoreFinance(string category) => category.StartsWith("CoreFinance.", StringComparison.Ordinal);

        int ErrorLogs() => logs.Messages.Count(entry => entry.Level >= LogLevel.Error &&
            FromCoreFinance(entry.Category) && entry.Message.Contains(accountId.ToString()));

        var failures = 0;
        foreach (var seconds in new[] { 10, 20, 40, 80, 160 })
        {
            // Act
            await RunWorkerOnceAsync(fixture);

            // Assert
            ErrorLogs().Should().Be(0, "a failure that will be retried is not logged as an error");
            failures++;
            var retry = await StateAsync(fixture, accountId);
            retry.Status.Should().Be(BalanceRecalculationStatus.Pending);
            retry.FailureCount.Should().Be(failures);
            retry.DueAt.Should().BeCloseTo(clock.GetUtcNow().UtcDateTime.AddSeconds(seconds),
                TimeSpan.FromMilliseconds(1));

            clock.Advance(TimeSpan.FromSeconds(seconds - 1));
            await RunWorkerOnceAsync(fixture);
            (await StateAsync(fixture, accountId)).FailureCount.Should().Be(failures, "it is not due yet");
            clock.Advance(TimeSpan.FromSeconds(2));
        }

        // Act
        await RunWorkerOnceAsync(fixture);
        clock.Advance(TimeSpan.FromDays(1));
        await RunWorkerOnceAsync(fixture);

        // Assert
        var stopped = await StateAsync(fixture, accountId);
        stopped.Status.Should().Be(BalanceRecalculationStatus.Error);
        stopped.FailureCount.Should().Be(6);
        ErrorLogs().Should().BeGreaterThan(0, "stopping is logged as an error");
        logs.Messages.Should().NotContain(entry => entry.Message.Contains("777123") ||
                                                   entry.Message.Contains("777,123"));
        (await BalancesAsync(fixture, first)).Should().Equal((decimal?)null);

        // Act
        var second = await CreateTransactionAsync(api, accountId, Day2);
        var restarted = await StateAsync(fixture, accountId);
        await RunDueAsync(fixture, clock);
        var failedAgain = await StateAsync(fixture, accountId);
        await fixture.ExecuteSqlAsync("DROP TRIGGER recalculation_test_fail ON accounts");
        await RunDueAsync(fixture, clock);

        // Assert
        restarted.Status.Should().Be(BalanceRecalculationStatus.Pending);
        restarted.FailureCount.Should().Be(0);
        failedAgain.Status.Should().Be(BalanceRecalculationStatus.Pending);
        failedAgain.FailureCount.Should().Be(1);
        (await BalancesAsync(fixture, first, second)).Should().Equal(1_777_123m, 1_777_113m);
        var done = await StateAsync(fixture, accountId);
        done.Status.Should().Be(BalanceRecalculationStatus.UpToDate);
        done.FailureCount.Should().Be(0);
        logs.Messages.Where(entry => FromCoreFinance(entry.Category)).Should().NotBeEmpty()
            .And.OnlyContain(entry => entry.Exception == null && !entry.Message.Contains(FailureMarker));
    }

    /// <summary>
    ///     (EN) A write that commits between a failed run and the record of that failure keeps its clean mark: the failure of
    ///     the old due time is not counted on it.<br />
    ///     (VI) Lần ghi commit giữa lượt tính lỗi và lúc ghi nhận lỗi giữ dấu sạch của nó: lỗi của thời điểm đến hạn cũ
    ///     không tính vào dấu mới.
    /// </summary>
    [Fact]
    public async Task Write_Before_The_Failure_Is_Recorded_Should_Not_Be_Counted_As_Failed()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-late-record");
        var accountId = await api.CreateAccountAsync("Late record account");
        await CreateTransactionAsync(api, accountId, Day2);
        clock.Advance(PastQuietTime);
        await FailCalculationAsync(fixture, accountId);
        await using var gate = await HeldLock.HoldAsync(fixture, GateKey);
        var run = Task.Run(() => RunWorkerOnceAsync(fixture));
        await WaitForLockWaitersAsync(fixture, 1, run);
        // The create queues on the account lock, ahead of the failure record.
        var create = CreateTransactionAsync(api, accountId, Day3);
        await WaitForLockWaitersAsync(fixture, 2, run, create);

        // Act
        await gate.ReleaseAsync();
        await run;
        await create;

        // Assert
        var state = await StateAsync(fixture, accountId);
        state.Status.Should().Be(BalanceRecalculationStatus.Pending);
        state.FailureCount.Should().Be(0);
        state.DueAt.Should().BeCloseTo(clock.GetUtcNow().UtcDateTime.AddSeconds(10), TimeSpan.FromMilliseconds(1));
    }

    /// <summary>
    ///     (EN) An account whose lock is not granted in time is skipped without a failure and without moving its due time,
    ///     the next account is calculated, and the next pass calculates the skipped one.<br />
    ///     (VI) Account không lấy được khóa kịp giờ bị bỏ qua, không tính lỗi và không đổi thời điểm đến hạn, account kế
    ///     tiếp vẫn được tính, và lượt sau tính account đã bỏ qua.
    /// </summary>
    [Fact]
    public async Task Lock_Timeout_Should_Not_Count_As_A_Failure()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-lock-timeout");
        var busy = await api.CreateAccountAsync("Locked account");
        var free = await api.CreateAccountAsync("Free account");
        var busyRow = await CreateTransactionAsync(api, busy, Day2);
        clock.Advance(TimeSpan.FromSeconds(1));
        var freeRow = await CreateTransactionAsync(api, free, Day2);
        clock.Advance(PastQuietTime);
        var dueAt = (await StateAsync(fixture, busy)).DueAt;
        await using var held = await HeldLock.HoldAsync(fixture, AccountKey(api.UserId, busy));

        // Act
        var run = Task.Run(() => RunWorkerOnceAsync(fixture));
        await WaitForLockWaitersAsync(fixture, 1, run);
        // Keep the lock past the five second wait of the run, then free it while a second wait would still be open: a
        // failure record that queued on the lock again would now be written.
        await Task.Delay(TimeSpan.FromSeconds(7));
        await held.ReleaseAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        (await BalancesAsync(fixture, busyRow, freeRow)).Should().Equal(null, 999_990m);
        var state = await StateAsync(fixture, busy);
        state.Status.Should().Be(BalanceRecalculationStatus.Pending);
        state.FailureCount.Should().Be(0);
        state.DueAt.Should().Be(dueAt);

        // Act
        await RunWorkerOnceAsync(fixture);

        // Assert
        (await BalancesAsync(fixture, busyRow)).Should().Equal(999_990m);
        (await StateAsync(fixture, busy)).Status.Should().Be(BalanceRecalculationStatus.UpToDate);
    }

    // ------------------------------------------------------------------ size

    /// <summary>
    ///     (EN) An account of 10,000 transactions, a bank account or a credit card with a CreditLimit and increases, is
    ///     calculated correctly and its lock is held for less than one second, when the run writes every row: with no
    ///     number stored, and with only the available limits of the card missing. The time of the run and of the lock are
    ///     written to the test output.<br />
    ///     (VI) Account 10.000 giao dịch, tài khoản ngân hàng hoặc thẻ tín dụng có CreditLimit và tăng hạn mức, được tính
    ///     đúng và khóa được giữ dưới một giây khi lượt tính ghi mọi dòng: chưa lưu số nào, và chỉ thiếu số khả dụng của
    ///     thẻ. Thời gian của lượt tính và của khóa được ghi ra output của test.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Run_Should_Calculate_10000_Transactions_With_The_Lock_Held_Under_One_Second(bool isCard,
        bool balancesStored)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-size");
        var accountId = isCard
            ? await CreateCardAsync(api, "50000000", "1000000")
            : await api.CreateAccountAsync("Large account");
        var rows = Enumerable.Range(1, 10_000)
            .Select(number => Row(api.UserId, accountId, Day1.AddMinutes(number), number % 2 == 0 ? number : -1m))
            .ToArray();
        var running = 1_000_000m;
        var expected = rows.Select(row => (decimal?)(running += row.RevenueAmount - row.SpentAmount)).ToArray();
        var increases = 0m;
        var expectedLimits = rows.Select((row, index) =>
        {
            if (balancesStored) row.Balance = expected[index];
            if (!isCard) return null;
            if (index % 100 == 0) row.IncreaseCreditLimit = 1_000m;
            increases += row.IncreaseCreditLimit ?? 0m;
            return 50_000_000m + increases + expected[index];
        }).ToArray();
        await SaveAsync(fixture, rows);
        await MarkDueAsync(fixture, clock, api.UserId, accountId);
        // Only the run takes an advisory lock in this database, so the lock is seen exactly while the run holds it.
        await using var observer = await fixture.OpenConnectionAsync();
        await using var isLocked = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND granted AND database = " +
            "(SELECT oid FROM pg_database WHERE datname = current_database()))", observer);
        TimeSpan? lockSeen = null;
        var lockLast = TimeSpan.Zero;
        var watch = Stopwatch.StartNew();

        // Act
        var run = Task.Run(() => RunWorkerOnceAsync(fixture));
        while (!run.IsCompleted)
        {
            if ((bool)(await isLocked.ExecuteScalarAsync())!)
            {
                lockSeen ??= watch.Elapsed;
                lockLast = watch.Elapsed;
            }

            await Task.Delay(1);
        }

        await run;
        var elapsed = watch.Elapsed;

        // Assert
        lockSeen.Should().NotBeNull("the run holds the account lock");
        var held = lockLast - lockSeen!.Value;
        output.WriteLine($"10,000 transactions (card: {isCard}, balances stored: {balancesStored}): " +
                         $"run {elapsed.TotalMilliseconds:F0} ms, " +
                         $"account lock held about {held.TotalMilliseconds:F0} ms");
        var stored = await fixture.ReadAsync(database => database.Transactions.AsNoTracking()
            .Where(row => row.AccountId == accountId).OrderBy(row => row.TransactionDate)
            .Select(row => new { row.Balance, row.AvailableLimit }).ToListAsync());
        stored.Select(row => row.Balance).Should().Equal(expected);
        stored.Select(row => row.AvailableLimit).Should().Equal(expectedLimits);
        (await CurrentBalanceAsync(fixture, accountId)).Should().Be(expected[^1]);
        (await AccountLimitAsync(fixture, accountId)).Should().Be(expectedLimits[^1]);
        held.Should().BeLessThan(TimeSpan.FromSeconds(1));
    }

    // ------------------------------------------------------------------ runs

    // One pass of the worker, without its polling loop.
    private static Task RunWorkerOnceAsync(Thm3PostgresFixture fixture) =>
        ActivatorUtilities.CreateInstance<BalanceRecalculationWorker>(fixture.Factory.Services)
            .RunOnceAsync(CancellationToken.None);

    private static Task RunDueAsync(Thm3PostgresFixture fixture, TestClock clock)
    {
        clock.Advance(PastQuietTime);
        return RunWorkerOnceAsync(fixture);
    }

    // ------------------------------------------------------------------ requests

    // As in Row, a positive amount is revenue and a negative one is spent.
    private static Dictionary<string, string> TransactionForm(Guid accountId, DateTime date, Guid? id = null,
        decimal amount = -10m, double? no = null, string description = "Calculated transaction",
        decimal? increase = null)
    {
        var form = new Dictionary<string, string>
        {
            ["AccountId"] = accountId.ToString(),
            ["TransactionDate"] = date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["SpentAmount"] = Math.Max(-amount, 0m).ToString(CultureInfo.InvariantCulture),
            ["RevenueAmount"] = Math.Max(amount, 0m).ToString(CultureInfo.InvariantCulture),
            ["CategoryType"] = amount < 0m ? "Expense" : "Income",
            ["Description"] = description
        };
        // Form values are parsed with the current culture of the in-process host.
        if (no is { } number) form["No"] = number.ToString(CultureInfo.CurrentCulture);
        if (id is { } transactionId) form["Id"] = transactionId.ToString();
        if (increase is { } raise) form["IncreaseCreditLimit"] = raise.ToString(CultureInfo.InvariantCulture);
        return form;
    }

    private static async Task<Guid> CreateTransactionAsync(BackendFinanceClient api, Guid accountId, DateTime date,
        decimal amount = -10m, double? no = null, decimal? increase = null) =>
        (await OkAsync(api.PostFormAsync(TransactionRoute,
                TransactionForm(accountId, date, amount: amount, no: no, increase: increase))))
            .GetProperty("id").GetGuid();

    private static Task PutTransactionAsync(BackendFinanceClient api, Guid id, Dictionary<string, string> form) =>
        OkAsync(api.PutFormAsync($"{TransactionRoute}/{id}", form));

    // A null CreditLimit leaves the field out of the form.
    private static Dictionary<string, string> AccountForm(string type, string? creditLimit, string initialBalance)
    {
        var form = new Dictionary<string, string>
        {
            ["Name"] = "Limit account", ["Type"] = type, ["Currency"] = "VND", ["InitialBalance"] = initialBalance,
            ["InitDate"] = BackendFinanceClient.PastInitDate
        };
        if (creditLimit != null) form["CreditLimit"] = creditLimit;
        return form;
    }

    private static async Task<Guid> CreateCardAsync(BackendFinanceClient api, string? creditLimit,
        string initialBalance) =>
        (await OkAsync(api.PostFormAsync(AccountRoute, AccountForm("CreditCard", creditLimit, initialBalance))))
        .GetProperty("id").GetGuid();

    private static Task PutCardAsync(BackendFinanceClient api, Guid id, string creditLimit, string initialBalance)
    {
        var form = AccountForm("CreditCard", creditLimit, initialBalance);
        form["Id"] = id.ToString();
        return OkAsync(api.PutFormAsync($"{AccountRoute}/{id}", form));
    }

    // Locks to the row with the version a client reads just before.
    private static async Task LockToAsync(BackendFinanceClient api, Guid accountId, Guid transactionId)
    {
        var transaction = await OkAsync(api.GetAsync($"{TransactionRoute}/{transactionId}"));
        await OkAsync(api.PostFormAsync($"{AccountRoute}/{accountId}/lock-balance/{transactionId}",
            new Dictionary<string, string> { ["version"] = transaction.GetProperty("version").GetString()! }));
    }

    // The body of a 200 answer, or an undefined element when it has none.
    private static async Task<JsonElement> OkAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, content);
        if (content.Length == 0) return default;
        using var document = JsonDocument.Parse(content);
        return document.RootElement.Clone();
    }

    // ------------------------------------------------------------------ database

    private static Transaction Row(Guid owner, Guid accountId, DateTime date, decimal amount, double? no = null,
        Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(), UserId = owner, AccountId = accountId, TransactionDate = date, No = no,
        RevenueAmount = Math.Max(amount, 0m), SpentAmount = Math.Max(-amount, 0m),
        CategoryType = amount < 0m ? CategoryType.Expense : CategoryType.Income
    };

    private static Task<int> SaveAsync(Thm3PostgresFixture fixture, params object[] entities) =>
        fixture.ReadAsync(database =>
        {
            database.AddRange(entities);
            return database.SaveChangesAsync();
        });

    private static Task<int> MarkDueAsync(Thm3PostgresFixture fixture, TestClock clock, Guid owner, Guid accountId,
        DateTime? from = null) => SaveAsync(fixture, new AccountBalanceState
    {
        UserId = owner, AccountId = accountId, Status = BalanceRecalculationStatus.Pending, RecalculateFrom = from,
        DueAt = clock.GetUtcNow().UtcDateTime.AddSeconds(-1)
    });

    // The stored balances of the rows, in the order of the ids.
    private static async Task<decimal?[]> BalancesAsync(Thm3PostgresFixture fixture, params Guid[] ids)
    {
        var balances = await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => ids.Contains(row.Id)).ToDictionaryAsync(row => row.Id, row => row.Balance));
        return ids.Select(id => balances[id]).ToArray();
    }

    // The stored available limits of the rows, in the order of the ids.
    private static async Task<decimal?[]> LimitsAsync(Thm3PostgresFixture fixture, params Guid[] ids)
    {
        var limits = await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => ids.Contains(row.Id)).ToDictionaryAsync(row => row.Id, row => row.AvailableLimit));
        return ids.Select(id => limits[id]).ToArray();
    }

    private static Task<decimal?> AccountLimitAsync(Thm3PostgresFixture fixture, Guid accountId) =>
        fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters().AsNoTracking()
            .Where(account => account.Id == accountId).Select(account => account.AvailableLimit).SingleAsync());

    private static Task<List<Guid>> LockedRowsAsync(Thm3PostgresFixture fixture, Guid accountId) =>
        fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.AccountId == accountId && row.IsBalanceLocked).Select(row => row.Id).ToListAsync());

    // The same number on the card and on all its rows, as a client wrote it before the system computed it.
    private static Task<int> StoreLimitsAsync(Thm3PostgresFixture fixture, Guid accountId, decimal available) =>
        fixture.ExecuteSqlAsync("""
            UPDATE accounts SET available_limit = @available WHERE id = @account;
            UPDATE transactions SET available_limit = @available WHERE account_id = @account;
            """, new NpgsqlParameter("account", accountId), new NpgsqlParameter("available", available));

    // Marks a calculated account again, from its first row and already due.
    private static async Task MarkAgainAsync(Thm3PostgresFixture fixture, TestClock clock, Guid accountId)
    {
        var due = clock.GetUtcNow().UtcDateTime.AddSeconds(-1);
        (await fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters()
                .Where(state => state.AccountId == accountId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(state => state.Status, BalanceRecalculationStatus.Pending)
                    .SetProperty(state => state.RecalculateFrom, (DateTime?)null)
                    .SetProperty(state => state.DueAt, due))))
            .Should().Be(1);
    }

    private static Task<decimal> CurrentBalanceAsync(Thm3PostgresFixture fixture, Guid accountId) =>
        fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters().AsNoTracking()
            .Where(account => account.Id == accountId).Select(account => account.CurrentBalance).SingleAsync());

    private static Task<AccountBalanceState> StateAsync(Thm3PostgresFixture fixture, Guid accountId) =>
        fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(state => state.AccountId == accountId));

    // xmin changes with every UPDATE of the row, even one that writes equal values.
    private static async Task<string> RowVersionAsync(Thm3PostgresFixture fixture, Guid transactionId)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT xmin::text FROM transactions WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", transactionId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    // Every calculation ends with one update of its account row; transaction writes do not update accounts.
    private static Task<int> CountRunsAsync(Thm3PostgresFixture fixture) => fixture.ExecuteSqlAsync("""
        CREATE TABLE recalculation_test_runs (account_id uuid NOT NULL);
        CREATE FUNCTION recalculation_test_count() RETURNS trigger LANGUAGE plpgsql AS $body$
        BEGIN
            INSERT INTO recalculation_test_runs (account_id) VALUES (NEW.id);
            RETURN NEW;
        END;
        $body$;
        CREATE TRIGGER recalculation_test_count AFTER UPDATE ON accounts
            FOR EACH ROW EXECUTE FUNCTION recalculation_test_count();
        """);

    private static async Task<long> RunCountAsync(Thm3PostgresFixture fixture)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM recalculation_test_runs", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    // Stops a run inside its transaction, when it first changes a balance, for as long as the gate is held.
    private static Task<int> PauseBalanceUpdatesAsync(Thm3PostgresFixture fixture) => fixture.ExecuteSqlAsync($"""
        CREATE FUNCTION recalculation_test_pause() RETURNS trigger LANGUAGE plpgsql AS $body$
        BEGIN
            PERFORM pg_advisory_xact_lock(hashtextextended('{GateKey}', 0));
            RETURN NEW;
        END;
        $body$;
        CREATE TRIGGER recalculation_test_pause BEFORE UPDATE ON transactions FOR EACH ROW
            WHEN (NEW.balance IS DISTINCT FROM OLD.balance) EXECUTE FUNCTION recalculation_test_pause();
        """);

    // Fails the calculation of one account at its account update; a held gate delays the failure.
    private static Task<int> FailCalculationAsync(Thm3PostgresFixture fixture, Guid accountId) =>
        fixture.ExecuteSqlAsync($"""
            CREATE FUNCTION recalculation_test_fail() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended('{GateKey}', 0));
                RAISE EXCEPTION '{FailureMarker}' USING ERRCODE = '23514';
            END;
            $body$;
            CREATE TRIGGER recalculation_test_fail BEFORE UPDATE ON accounts FOR EACH ROW
                WHEN (NEW.id = '{accountId}') EXECUTE FUNCTION recalculation_test_fail();
            """);

    // ------------------------------------------------------------------ locks

    // The key of the per-account lock that writes and runs share.
    private static string AccountKey(Guid owner, Guid accountId) => $"account:{owner:N}:{accountId:N}";

    private static async Task WaitForLockWaitersAsync(Thm3PostgresFixture fixture, int waiters,
        params Task[] operations)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
            connection);
        var waited = Stopwatch.StartNew();
        while ((long)(await command.ExecuteScalarAsync())! < waiters)
        {
            var finished = operations.FirstOrDefault(operation => operation.IsCompleted);
            if (finished != null) await finished;
            finished.Should().BeNull("every operation must still wait on a lock");
            waited.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20), "{0} lock waiters are expected", waiters);
            await Task.Delay(10);
        }
    }

    private sealed class HeldLock(NpgsqlConnection connection) : IAsyncDisposable
    {
        private bool _released;

        public static async Task<HeldLock> HoldAsync(Thm3PostgresFixture fixture, string key)
        {
            var connection = await fixture.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(hashtextextended(@key, 0))",
                connection);
            command.Parameters.AddWithValue("key", key);
            await command.ExecuteNonQueryAsync();
            return new HeldLock(connection);
        }

        public async Task ReleaseAsync()
        {
            if (_released) return;
            _released = true;
            // A pooled connection keeps session locks until its next use, so release them explicitly.
            await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock_all()", connection);
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await ReleaseAsync();
            await connection.DisposeAsync();
        }
    }

    // ------------------------------------------------------------------ doubles

    // Only the current time is controlled: timers stay real, so a hosted worker keeps polling.
    private sealed class TestClock : TimeProvider
    {
        private long _utcTicks = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
    }

    private sealed class LogCapture : ILoggerProvider
    {
        public ConcurrentQueue<(string Category, LogLevel Level, string Message, string? Exception)> Messages { get; } =
            new();

        public ILogger CreateLogger(string categoryName) => new Logger(Messages, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(
            ConcurrentQueue<(string Category, LogLevel Level, string Message, string? Exception)> messages,
            string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                messages.Enqueue((category, logLevel, formatter(state, exception), exception?.ToString()));
        }
    }
}
