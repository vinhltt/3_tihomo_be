using System.Net;
using System.Text.Json;
using CoreFinance.Api.BackgroundServices;
using CoreFinance.Application.Configuration;
using Npgsql;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the two balance endpoints of an account: the request to recalculate from a
///     transaction and the recalculation status. Time is a controllable clock that only a test moves. A switched on host
///     has no background job unless a test says so, so a requested mark is run by an explicit worker pass.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho hai endpoint số dư của account: yêu cầu tính lại từ một giao dịch và
///     trạng thái tính lại. Thời gian là đồng hồ điều khiển được, chỉ test mới dịch. Host bật tính lại không có job nền trừ
///     khi test nêu rõ, nên dấu được yêu cầu do một lượt worker gọi tường minh chạy.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceRecalculationApiPostgresTests
{
    private const string TransactionRoute = "/api/Transaction";
    private const string AccountRoute = "/api/Account";

    // One second more than the quiet time of a mark.
    private static readonly TimeSpan PastQuietTime = TimeSpan.FromSeconds(11);

    private static readonly DateTime Day1 = new(2026, 3, 1, 9, 0, 0);
    private static readonly DateTime Day2 = new(2026, 3, 10, 9, 0, 0);
    private static readonly DateTime Day3 = new(2026, 3, 20, 9, 0, 0);

    // ------------------------------------------------------------------ sign-in and owner

    /// <summary>
    ///     (EN) Both balance endpoints answer 401 without a token and leave the mark unchanged.<br />
    ///     (VI) Cả hai endpoint số dư trả 401 khi không có token và không đổi dấu.
    /// </summary>
    [Fact]
    public async Task Balance_Endpoints_Should_Answer_401_Without_Sign_In()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-api-anonymous");
        var accountId = await api.CreateAccountAsync("Anonymous target");
        var transactionId = await CreateTransactionAsync(api, accountId, Day2);
        var before = await MarksAsync(fixture);
        using var anonymous = NewClient(fixture.Factory);

        // Act
        var request = await SendAsync(anonymous.PostAsync(RecalculateRoute(accountId, transactionId), null));
        var status = await SendAsync(anonymous.GetAsync(StatusRoute(accountId)));

        // Assert
        AssertError(request, HttpStatusCode.Unauthorized, "unauthorized", "request");
        AssertError(status, HttpStatusCode.Unauthorized, "unauthorized", "status");
        (await MarksAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A request for a missing account, another owner's account (deleted or not), a missing or deleted transaction,
    ///     a transaction of another account of the caller or a transaction of another owner answers one and the same 404
    ///     resource_not_found body and changes no mark, with recalculation on and off.<br />
    ///     (VI) Yêu cầu cho account không tồn tại, account của người khác (đã xóa hoặc chưa), giao dịch không tồn tại hoặc đã
    ///     xóa, giao dịch thuộc account khác của người gọi hoặc giao dịch của người khác trả cùng một nội dung 404
    ///     resource_not_found và không đổi dấu nào, khi tính lại bật và khi tắt.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recalculate_Should_Answer_The_Same_404_For_Every_Unreachable_Account_Or_Transaction(
        bool switchedOn)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await LoginAsync(fixture, "recalc-api-owner", switchedOn);
        using var other = await fixture.LoginAsync("recalc-api-other");
        var accountId = await api.CreateAccountAsync("Own account");
        var secondId = await api.CreateAccountAsync("Second own account");
        var foreignId = await other.CreateAccountAsync("Foreign account");
        var foreignDeletedId = await other.CreateAccountAsync("Foreign deleted account");
        var own = await CreateTransactionAsync(api, accountId, Day2);
        var deleted = await CreateTransactionAsync(api, accountId, Day2);
        var second = await CreateTransactionAsync(api, secondId, Day2);
        var foreign = await CreateTransactionAsync(other, foreignId, Day2);
        var foreignDeleted = await CreateTransactionAsync(other, foreignDeletedId, Day2);
        await DeleteAsync(api, $"{TransactionRoute}/{deleted}");
        await DeleteAsync(other, $"{AccountRoute}/{foreignDeletedId}");
        var before = await MarksAsync(fixture);
        List<string> bodies = [];

        foreach (var (name, account, transaction) in new[]
                 {
                     ("missing account", Guid.NewGuid(), own),
                     ("foreign account", foreignId, foreign),
                     ("foreign deleted account", foreignDeletedId, foreignDeleted),
                     ("missing transaction", accountId, Guid.NewGuid()),
                     ("deleted transaction", accountId, deleted),
                     ("transaction of another account", accountId, second),
                     ("foreign transaction", accountId, foreign)
                 })
        {
            // Act
            var reply = await RequestAsync(api, account, transaction);

            // Assert
            AssertError(reply, HttpStatusCode.NotFound, "resource_not_found", name);
            bodies.Add(reply.Body);
        }

        bodies.Distinct().Should().ContainSingle("the answer must not tell why the target cannot be reached");
        (await MarksAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) The status of a missing account and of another owner's account, deleted or not, is one and the same 404
    ///     resource_not_found body, with recalculation on and off.<br />
    ///     (VI) Trạng thái của account không tồn tại và của account người khác, đã xóa hoặc chưa, là cùng một nội dung 404
    ///     resource_not_found, khi tính lại bật và khi tắt.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Balance_Status_Should_Answer_The_Same_404_For_Every_Unreachable_Account(bool switchedOn)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await LoginAsync(fixture, "recalc-api-status-owner", switchedOn);
        using var other = await fixture.LoginAsync("recalc-api-status-other");
        var foreignId = await other.CreateAccountAsync("Foreign account");
        var foreignDeletedId = await other.CreateAccountAsync("Foreign deleted account");
        await CreateTransactionAsync(other, foreignId, Day2);
        await DeleteAsync(other, $"{AccountRoute}/{foreignDeletedId}");
        List<string> bodies = [];

        foreach (var (name, account) in new[]
                 {
                     ("missing account", Guid.NewGuid()), ("foreign account", foreignId),
                     ("foreign deleted account", foreignDeletedId)
                 })
        {
            // Act
            var reply = await StatusAsync(api, account);

            // Assert
            AssertError(reply, HttpStatusCode.NotFound, "resource_not_found", name);
            bodies.Add(reply.Body);
        }

        bodies.Distinct().Should().ContainSingle("a foreign account must not be told from a missing one");
    }

    // ------------------------------------------------------------------ refusals

    /// <summary>
    ///     (EN) With recalculation off a request answers 409 balance_recalculation_disabled and changes nothing: a failed
    ///     mark, a pending mark and an account without a mark stay as they are.<br />
    ///     (VI) Khi tắt tính lại, yêu cầu trả 409 balance_recalculation_disabled và không đổi gì: dấu lỗi, dấu đang chờ và
    ///     account không có dấu giữ nguyên.
    /// </summary>
    [Fact]
    public async Task Recalculate_Should_Answer_409_And_Keep_The_Mark_When_Recalculation_Is_Off()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-api-off");
        List<(string Name, Guid Account, Guid Transaction)> targets = [];
        foreach (var name in new[] { "failed mark", "pending mark", "no mark" })
        {
            var accountId = await api.CreateAccountAsync(name);
            targets.Add((name, accountId, await CreateTransactionAsync(api, accountId, Day2)));
        }

        await SetMarkAsync(fixture, targets[0].Account, BalanceRecalculationStatus.Error, Day3, 6, clock.Now);
        await SetMarkAsync(fixture, targets[2].Account, null);
        var before = await MarksAsync(fixture);

        foreach (var (name, account, transaction) in targets)
        {
            // Act
            var reply = await RequestAsync(api, account, transaction);

            // Assert
            AssertError(reply, HttpStatusCode.Conflict, "balance_recalculation_disabled", name);
        }

        (await MarksAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) While another writer holds the account lock, a request answers 409 account_busy and leaves the mark
    ///     unchanged.<br />
    ///     (VI) Khi bên ghi khác đang giữ khóa account, yêu cầu trả 409 account_busy và không đổi dấu.
    /// </summary>
    [Fact]
    public async Task Recalculate_Should_Answer_409_When_The_Account_Lock_Is_Held()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await LoginAsync(fixture, "recalc-api-busy", true);
        var accountId = await api.CreateAccountAsync("Busy account");
        var transactionId = await CreateTransactionAsync(api, accountId, Day2);
        var before = await MarksAsync(fixture);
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
        var reply = await RequestAsync(api, accountId, transactionId);

        // Assert
        AssertError(reply, HttpStatusCode.Conflict, "account_busy", "held lock");
        (await MarksAsync(fixture)).Should().Be(before);
    }

    // ------------------------------------------------------------------ request

    /// <summary>
    ///     (EN) A request answers 202 Pending without calculating; the status stays Pending until a run at the same instant,
    ///     which skips the quiet time, writes the balances and turns it to UpToDate.<br />
    ///     (VI) Yêu cầu trả 202 Pending mà chưa tính; trạng thái vẫn Pending tới khi một lượt tính tại đúng thời điểm đó, bỏ
    ///     qua khoảng lặng, ghi số dư và chuyển thành UpToDate.
    /// </summary>
    [Fact]
    public async Task Recalculate_Should_Answer_202_Pending_And_Be_UpToDate_After_A_Run()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await LoginAsync(fixture, "recalc-api-accepted", true);
        var accountId = await api.CreateAccountAsync("Requested account");
        var income = await CreateTransactionAsync(api, accountId, Day1, 100m);
        var expense = await CreateTransactionAsync(api, accountId, Day2, -30m);

        // Act
        var accepted = await RequestAsync(api, accountId, expense);
        var waiting = await StatusAsync(api, accountId);

        // Assert
        AssertStatus(accepted, HttpStatusCode.Accepted, "Pending");
        AssertStatus(waiting, HttpStatusCode.OK, "Pending");
        (await BalancesAsync(fixture, income, expense)).Should().Equal((decimal?)null, (decimal?)null);

        // Act
        await RunWorkerOnceAsync(fixture);
        var done = await StatusAsync(api, accountId);

        // Assert
        AssertStatus(done, HttpStatusCode.OK, "UpToDate");
        (await BalancesAsync(fixture, income, expense)).Should().Equal(1_000_100m, 1_000_070m);
    }

    /// <summary>
    ///     (EN) The hosted job calculates a requested account although the quiet time of its last write has not passed.<br />
    ///     (VI) Job chạy nền tính account được yêu cầu dù chưa hết khoảng lặng của lần ghi cuối.
    /// </summary>
    [Fact]
    public async Task Job_Should_Run_A_Requested_Account_Without_Waiting_For_The_Quiet_Time()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        var host = await fixture.StartBalanceWorkerAsync();
        using var api = BackendFinanceClient.Authenticate(NewClient(host),
            await fixture.LoginTokenAsync("recalc-api-job"));
        var accountId = await api.CreateAccountAsync("Job account");
        var transactionId = await CreateTransactionAsync(api, accountId, Day2);

        // Act
        var accepted = await RequestAsync(api, accountId, transactionId);
        // The clock stands still, so a mark that still waits for its quiet time never becomes due.
        var waited = System.Diagnostics.Stopwatch.StartNew();
        var status = await StatusAsync(api, accountId);
        while (waited.Elapsed < TimeSpan.FromSeconds(30) && status.Body.Contains("Pending", StringComparison.Ordinal))
        {
            await Task.Delay(100);
            status = await StatusAsync(api, accountId);
        }

        // Assert
        AssertStatus(accepted, HttpStatusCode.Accepted, "Pending");
        AssertStatus(status, HttpStatusCode.OK, "UpToDate");
        (await BalancesAsync(fixture, transactionId)).Should().Equal(999_990m);
    }

    /// <summary>
    ///     (EN) A request from the second of three days leaves a pending mark that is due now and has no failures. Its
    ///     position is the earlier of an unfinished mark and the transaction date, a mark from the first row stays so, and
    ///     an up to date or missing mark takes the transaction date.<br />
    ///     (VI) Yêu cầu từ ngày thứ hai trong ba ngày để lại dấu đang chờ, đến hạn ngay và không còn lần lỗi. Vị trí là vị
    ///     trí sớm hơn giữa dấu chưa xong và ngày giao dịch, dấu từ dòng đầu giữ nguyên, dấu đã cập nhật hoặc chưa có thì
    ///     lấy ngày giao dịch.
    /// </summary>
    /// <param name="existing">(EN) The status of the mark before; null is no mark.<br />(VI) Trạng thái dấu trước đó.</param>
    /// <param name="existingDay">(EN) Its day; 0 is the first row.<br />(VI) Ngày của nó; 0 là dòng đầu.</param>
    /// <param name="expectedDay">(EN) The day after the request.<br />(VI) Ngày sau khi yêu cầu.</param>
    [Theory]
    [InlineData(null, 0, 2)]
    [InlineData(BalanceRecalculationStatus.Pending, 1, 1)]
    [InlineData(BalanceRecalculationStatus.Pending, 3, 2)]
    [InlineData(BalanceRecalculationStatus.Pending, 0, 0)]
    [InlineData(BalanceRecalculationStatus.UpToDate, 1, 2)]
    [InlineData(BalanceRecalculationStatus.Error, 1, 1)]
    [InlineData(BalanceRecalculationStatus.Error, 3, 2)]
    public async Task Recalculate_Should_Leave_A_Mark_Due_Now_At_The_Earlier_Position(
        BalanceRecalculationStatus? existing, int existingDay, int expectedDay)
    {
        // Arrange
        DateTime? DayOf(int day) => day == 0 ? null : new[] { Day1, Day2, Day3 }[day - 1];
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await LoginAsync(fixture, "recalc-api-position", true);
        var accountId = await api.CreateAccountAsync("Positioned account");
        var transactionId = await CreateTransactionAsync(api, accountId, Day2);
        // A retry that still waits 160 seconds.
        await SetMarkAsync(fixture, accountId, existing, DayOf(existingDay), 3, clock.Now.AddSeconds(160));

        // Act
        var reply = await RequestAsync(api, accountId, transactionId);

        // Assert
        AssertStatus(reply, HttpStatusCode.Accepted, "Pending");
        var mark = (await MarkListAsync(fixture, accountId)).Should().ContainSingle().Subject;
        mark.UserId.Should().Be(api.UserId);
        mark.Status.Should().Be(BalanceRecalculationStatus.Pending);
        mark.RecalculateFrom.Should().Be(DayOf(expectedDay));
        mark.FailureCount.Should().Be(0);
        mark.DueAt.Should().BeCloseTo(clock.Now, TimeSpan.FromMilliseconds(1));
    }

    /// <summary>
    ///     (EN) A stopped account, which the job no longer runs, is calculated by the run after a request.<br />
    ///     (VI) Account đã dừng vì lỗi, job không còn chạy, được tính ở lượt sau khi có yêu cầu.
    /// </summary>
    [Fact]
    public async Task Recalculate_Should_Run_A_Failed_Account_Again()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await LoginAsync(fixture, "recalc-api-failed", true);
        var accountId = await api.CreateAccountAsync("Failed account");
        var income = await CreateTransactionAsync(api, accountId, Day1, 100m);
        var expense = await CreateTransactionAsync(api, accountId, Day2, -30m);
        await SetMarkAsync(fixture, accountId, BalanceRecalculationStatus.Error, null, 6,
            clock.Now.AddMinutes(-1));
        await RunWorkerOnceAsync(fixture);
        AssertStatus(await StatusAsync(api, accountId), HttpStatusCode.OK, "Error");

        // Act
        var reply = await RequestAsync(api, accountId, expense);
        await RunWorkerOnceAsync(fixture);

        // Assert
        AssertStatus(reply, HttpStatusCode.Accepted, "Pending");
        AssertStatus(await StatusAsync(api, accountId), HttpStatusCode.OK, "UpToDate");
        (await BalancesAsync(fixture, income, expense)).Should().Equal(1_000_100m, 1_000_070m);
    }

    /// <summary>
    ///     (EN) Requests one after another reuse the one mark of the account and keep the earliest requested position.<br />
    ///     (VI) Các yêu cầu lần lượt dùng lại đúng một dấu của account và giữ vị trí sớm nhất đã yêu cầu.
    /// </summary>
    [Fact]
    public async Task Repeated_Requests_Should_Keep_One_Mark_At_The_Earliest_Position()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await LoginAsync(fixture, "recalc-api-repeated", true);
        var accountId = await api.CreateAccountAsync("Repeated account");
        var early = await CreateTransactionAsync(api, accountId, Day1);
        var late = await CreateTransactionAsync(api, accountId, Day3);
        await SetMarkAsync(fixture, accountId, null);

        // Act
        AssertStatus(await RequestAsync(api, accountId, late), HttpStatusCode.Accepted, "Pending");
        var first = (await MarkListAsync(fixture, accountId)).Should().ContainSingle().Subject;
        AssertStatus(await RequestAsync(api, accountId, early), HttpStatusCode.Accepted, "Pending");
        AssertStatus(await RequestAsync(api, accountId, late), HttpStatusCode.Accepted, "Pending");

        // Assert
        var last = (await MarkListAsync(fixture, accountId)).Should().ContainSingle().Subject;
        last.Id.Should().Be(first.Id);
        first.RecalculateFrom.Should().Be(Day3);
        last.RecalculateFrom.Should().Be(Day1);
    }

    /// <summary>
    ///     (EN) Requests sent at once for an account without a mark all answer 202 and leave one mark.<br />
    ///     (VI) Các yêu cầu gửi cùng lúc cho account chưa có dấu đều trả 202 và để lại một dấu.
    /// </summary>
    [Fact]
    public async Task Concurrent_Requests_Should_All_Be_Accepted_And_Leave_One_Mark()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await LoginAsync(fixture, "recalc-api-concurrent", true);
        var accountId = await api.CreateAccountAsync("Clicked account");
        var transactionId = await CreateTransactionAsync(api, accountId, Day2);
        await SetMarkAsync(fixture, accountId, null);

        // Act
        var replies = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => RequestAsync(api, accountId, transactionId)));

        // Assert
        foreach (var reply in replies) AssertStatus(reply, HttpStatusCode.Accepted, "Pending");
        (await MarkListAsync(fixture, accountId)).Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) The owner can request a recalculation and read the status of their own soft deleted account.<br />
    ///     (VI) Owner yêu cầu tính lại và đọc được trạng thái account đã xóa mềm của chính mình.
    /// </summary>
    [Fact]
    public async Task Recalculate_Should_Work_For_A_Deleted_Account_Of_The_Owner()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await LoginAsync(fixture, "recalc-api-deleted", true);
        var accountId = await api.CreateAccountAsync("Deleted account");
        var transactionId = await CreateTransactionAsync(api, accountId, Day2);
        await DeleteAsync(api, $"{AccountRoute}/{accountId}");

        // Act
        var accepted = await RequestAsync(api, accountId, transactionId);
        var waiting = await StatusAsync(api, accountId);
        await RunWorkerOnceAsync(fixture);
        var done = await StatusAsync(api, accountId);

        // Assert
        AssertStatus(accepted, HttpStatusCode.Accepted, "Pending");
        AssertStatus(waiting, HttpStatusCode.OK, "Pending");
        AssertStatus(done, HttpStatusCode.OK, "UpToDate");
        (await BalancesAsync(fixture, transactionId)).Should().Equal(999_990m);
    }

    // ------------------------------------------------------------------ status

    /// <summary>
    ///     (EN) With recalculation off the status is still read: UpToDate without a mark, otherwise the status of the mark,
    ///     and reading changes nothing.<br />
    ///     (VI) Khi tắt tính lại vẫn đọc được trạng thái: UpToDate khi không có dấu, ngược lại là trạng thái của dấu, và việc
    ///     đọc không đổi gì.
    /// </summary>
    [Theory]
    [InlineData(null, "UpToDate")]
    [InlineData(BalanceRecalculationStatus.UpToDate, "UpToDate")]
    [InlineData(BalanceRecalculationStatus.Pending, "Pending")]
    [InlineData(BalanceRecalculationStatus.Error, "Error")]
    public async Task Balance_Status_Should_Report_The_Mark_When_Recalculation_Is_Off(
        BalanceRecalculationStatus? stored, string expected)
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await fixture.LoginAsync("recalc-api-read");
        var accountId = await api.CreateAccountAsync("Read account");
        await CreateTransactionAsync(api, accountId, Day2);
        await SetMarkAsync(fixture, accountId, stored, null, 0, clock.Now);
        var before = await MarksAsync(fixture);

        // Act
        var reply = await StatusAsync(api, accountId);

        // Assert
        AssertStatus(reply, HttpStatusCode.OK, expected);
        (await MarksAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) While a requested recalculation waits, the transaction and the account APIs return the old balances; after
    ///     the run they return the new ones.<br />
    ///     (VI) Khi yêu cầu tính lại đang chờ, API giao dịch và account trả số dư cũ; sau lượt tính trả số dư mới.
    /// </summary>
    [Fact]
    public async Task Other_Apis_Should_Return_The_Old_Balances_While_Pending()
    {
        // Arrange
        var clock = new TestClock();
        await using var fixture = await Thm3PostgresFixture.CreateAsync(timeProvider: clock);
        using var api = await LoginAsync(fixture, "recalc-api-old", true);
        var accountId = await api.CreateAccountAsync("Old balance account");
        await CreateTransactionAsync(api, accountId, Day1, 100m);
        var edited = await CreateTransactionAsync(api, accountId, Day2, -30m);
        clock.Advance(PastQuietTime);
        await RunWorkerOnceAsync(fixture);
        var form = TransactionForm(accountId, Day2, -50m);
        form["Id"] = edited.ToString();
        using (var put = await api.PutFormAsync($"{TransactionRoute}/{edited}", form))
            put.StatusCode.Should().Be(HttpStatusCode.OK);

        async Task<(decimal Row, decimal Account)> ReadBalancesAsync() => (
            await NumberAsync(api, $"{TransactionRoute}/{edited}", "balance"),
            await NumberAsync(api, $"{AccountRoute}/{accountId}", "currentBalance"));

        // Act
        var accepted = await RequestAsync(api, accountId, edited);
        var waiting = await ReadBalancesAsync();
        var status = await StatusAsync(api, accountId);
        await RunWorkerOnceAsync(fixture);
        var done = await ReadBalancesAsync();

        // Assert
        AssertStatus(accepted, HttpStatusCode.Accepted, "Pending");
        AssertStatus(status, HttpStatusCode.OK, "Pending");
        waiting.Should().Be((1_000_070m, 1_000_070m));
        done.Should().Be((1_000_050m, 1_000_050m));
    }

    // ------------------------------------------------------------------ hosts and runs

    // A switched on host is a second one on the same database without the job: only RunWorkerOnceAsync calculates.
    private static async Task<BackendFinanceClient> LoginAsync(Thm3PostgresFixture fixture, string prefix,
        bool switchedOn)
    {
        if (!switchedOn) return await fixture.LoginAsync(prefix);
        var host = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.PostConfigure<BalanceRecalculationSettings>(settings => settings.Enabled = true);
            services.Remove(services.Single(service =>
                service.ImplementationType == typeof(BalanceRecalculationWorker)));
        }));
        return BackendFinanceClient.Authenticate(NewClient(host), await fixture.LoginTokenAsync(prefix));
    }

    private static HttpClient NewClient(WebApplicationFactory<Program> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    // One pass of the worker, without its polling loop.
    private static Task RunWorkerOnceAsync(Thm3PostgresFixture fixture) =>
        ActivatorUtilities.CreateInstance<BalanceRecalculationWorker>(fixture.Factory.Services)
            .RunOnceAsync(CancellationToken.None);

    // ------------------------------------------------------------------ requests and replies

    private static string RecalculateRoute(Guid accountId, Guid transactionId) =>
        $"{AccountRoute}/{accountId}/recalculate-balance/{transactionId}";

    private static string StatusRoute(Guid accountId) => $"{AccountRoute}/{accountId}/balance-status";

    // The request has no body: both ids are in the route.
    private static Task<(HttpStatusCode Status, string Body)> RequestAsync(BackendFinanceClient api, Guid accountId,
        Guid transactionId) =>
        SendAsync(api.PostFormAsync(RecalculateRoute(accountId, transactionId), new Dictionary<string, string>()));

    private static Task<(HttpStatusCode Status, string Body)> StatusAsync(BackendFinanceClient api, Guid accountId) =>
        SendAsync(api.GetAsync(StatusRoute(accountId)));

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static void AssertStatus((HttpStatusCode Status, string Body) reply, HttpStatusCode code, string status)
    {
        reply.Status.Should().Be(code, reply.Body);
        using var document = JsonDocument.Parse(reply.Body);
        document.RootElement.EnumerateObject().Select(property => (property.Name, property.Value.ToString()))
            .Should().Equal(("status", status));
    }

    private static void AssertError((HttpStatusCode Status, string Body) reply, HttpStatusCode code, string errorCode,
        string because)
    {
        reply.Status.Should().Be(code, $"{because}: {reply.Body}");
        reply.Body.Should().NotBeEmpty($"{because}: an answer of routing has no body");
        using var document = JsonDocument.Parse(reply.Body);
        document.RootElement.EnumerateObject().Select(property => property.Name)
            .Should().BeEquivalentTo(["code", "message"], because);
        document.RootElement.GetProperty("code").GetString().Should().Be(errorCode, because);
        document.RootElement.GetProperty("message").GetString().Should().NotBeNullOrWhiteSpace(because);
    }

    // As in the other balance tests, a positive amount is revenue and a negative one is spent.
    private static Dictionary<string, string> TransactionForm(Guid accountId, DateTime date, decimal amount) => new()
    {
        ["AccountId"] = accountId.ToString(),
        ["TransactionDate"] = date.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
        ["SpentAmount"] = Math.Max(-amount, 0m).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["RevenueAmount"] = Math.Max(amount, 0m).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["CategoryType"] = amount < 0m ? "Expense" : "Income",
        ["Description"] = "Requested transaction"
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

    private static async Task<decimal> NumberAsync(BackendFinanceClient api, string route, string property)
    {
        var (status, body) = await SendAsync(api.GetAsync(route));
        status.Should().Be(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty(property).GetDecimal();
    }

    // ------------------------------------------------------------------ database

    // Replaces the mark the writes left on the account; a null status removes it.
    private static Task<int> SetMarkAsync(Thm3PostgresFixture fixture, Guid accountId,
        BalanceRecalculationStatus? status, DateTime? from = null, int failureCount = 0, DateTime dueAt = default) =>
        fixture.ReadAsync(database =>
        {
            var marks = database.AccountBalanceStates.IgnoreQueryFilters()
                .Where(mark => mark.AccountId == accountId);
            return status is { } value
                ? marks.ExecuteUpdateAsync(setters => setters.SetProperty(mark => mark.Status, value)
                    .SetProperty(mark => mark.RecalculateFrom, from)
                    .SetProperty(mark => mark.FailureCount, failureCount)
                    .SetProperty(mark => mark.DueAt, dueAt))
                : marks.ExecuteDeleteAsync();
        });

    private static Task<List<AccountBalanceState>> MarkListAsync(Thm3PostgresFixture fixture, Guid accountId) =>
        fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters().AsNoTracking()
            .Where(mark => mark.AccountId == accountId).ToListAsync());

    // Every mark as JSON plus its xmin: any write, even of equal values, changes it.
    private static async Task<string> MarksAsync(Thm3PostgresFixture fixture)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("""
            SELECT coalesce(string_agg(to_jsonb(s)::text || ':' || s.xmin::text, '|' ORDER BY s.account_id), '')
            FROM account_balance_states s
            """, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    // The stored balances of the rows, in the order of the ids.
    private static async Task<decimal?[]> BalancesAsync(Thm3PostgresFixture fixture, params Guid[] ids)
    {
        var balances = await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => ids.Contains(row.Id)).ToDictionaryAsync(row => row.Id, row => row.Balance));
        return ids.Select(id => balances[id]).ToArray();
    }

    // ------------------------------------------------------------------ doubles

    // Only the current time is controlled: timers stay real, so a hosted worker keeps polling.
    private sealed class TestClock : TimeProvider
    {
        private long _utcTicks = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond;

        public DateTime Now => GetUtcNow().UtcDateTime;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
    }
}
