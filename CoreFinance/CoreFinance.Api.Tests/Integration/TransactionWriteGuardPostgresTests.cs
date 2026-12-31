using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Npgsql;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the common transaction write guard: owner check, then input validation, then
///     `InitDate`; the per-account advisory lock with its bounded wait; and the `No` assigned to new transactions.
///     `InitDate` is set with SQL because the account API does not write it yet.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho điểm kiểm chung khi ghi giao dịch: kiểm owner, rồi dữ liệu vào, rồi
///     `InitDate`; advisory lock theo account với thời gian chờ có giới hạn; và `No` gán cho giao dịch mới. `InitDate`
///     được đặt bằng SQL vì API account chưa ghi trường này.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class TransactionWriteGuardPostgresTests
{
    private const string TransactionRoute = "/api/Transaction";
    private const string DebtRoute = "/internal/debt";
    private const string BeforeInitDateCode = "transaction_before_init_date";
    private const string AccountBusyCode = "account_busy";

    // Business day 2026-05-10 (UTC+7) spans [2026-05-09T17:00, 2026-05-10T17:00) in the stored UTC values.
    private static readonly DateOnly InitDate = new(2026, 5, 10);
    private static readonly DateTime LastInstantBeforeInitDate = new(2026, 5, 9, 16, 59, 59);
    private static readonly DateTime FirstInstantOfInitDate = new(2026, 5, 9, 17, 0, 0);
    private static readonly DateTime OnInitDate = new(2026, 5, 10, 9, 0, 0);
    private static readonly DateTime AfterInitDate = new(2026, 5, 12, 9, 0, 0);

    // ------------------------------------------------------------------ No and order

    /// <summary>
    ///     (EN) A create without `No` gets a value above every `No` of the same UTC+7 business day in the same account,
    ///     including a row stored on the previous UTC date; rows of the neighbouring business days and of another account
    ///     do not count.<br />
    ///     (VI) Tạo không gửi `No` nhận giá trị lớn hơn mọi `No` cùng ngày nghiệp vụ UTC+7 trong cùng account, kể cả row
    ///     lưu ở ngày UTC liền trước; row của ngày nghiệp vụ kề bên và của account khác không được tính.
    /// </summary>
    [Fact]
    public async Task Create_Should_Assign_A_No_Above_Every_No_Of_The_Business_Day_When_No_Is_Omitted()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-no-assign");
        var accountId = await api.CreateAccountAsync("No account");
        var otherAccountId = await api.CreateAccountAsync("Other No account");
        await CreateTransactionAsync(api, accountId, LastInstantBeforeInitDate, no: 1000);
        await CreateTransactionAsync(api, accountId, FirstInstantOfInitDate.AddDays(1), no: 2000);
        await CreateTransactionAsync(api, otherAccountId, OnInitDate, no: 3000);
        await CreateTransactionAsync(api, accountId, FirstInstantOfInitDate, no: 7);

        // Act
        var first = await CreateTransactionAsync(api, accountId, new DateTime(2026, 5, 10, 3, 0, 0));
        var second = await CreateTransactionAsync(api, accountId, new DateTime(2026, 5, 10, 2, 0, 0));
        var onEmptyDay = await CreateTransactionAsync(api, accountId, new DateTime(2026, 6, 1, 9, 0, 0));

        // Assert
        var firstNo = (await ReadTransactionAsync(fixture, first)).No;
        firstNo.Should().NotBeNull();
        firstNo!.Value.Should().BeGreaterThan(7).And.BeLessThan(1000);
        var secondNo = (await ReadTransactionAsync(fixture, second)).No;
        secondNo.Should().NotBeNull();
        secondNo!.Value.Should().BeGreaterThan(firstNo.Value, "an earlier time of day still goes after every No of the day")
            .And.BeLessThan(1000);
        (await ReadTransactionAsync(fixture, onEmptyDay)).No.Should().NotBeNull();
    }

    /// <summary>
    ///     (EN) A `No` sent by the client is stored exactly, including zero, a fraction and a duplicate of another row.<br />
    ///     (VI) `No` do client gửi được lưu đúng nguyên văn, kể cả số 0, số thập phân và số trùng với row khác.
    /// </summary>
    [Fact]
    public async Task Create_Should_Keep_The_Sent_No_Including_Zero_Fractions_And_Duplicates()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-no-sent");
        var accountId = await api.CreateAccountAsync("Sent No account");

        // Act
        var zero = await CreateTransactionAsync(api, accountId, OnInitDate, no: 0);
        var fraction = await CreateTransactionAsync(api, accountId, OnInitDate, no: 2.5);
        var duplicate = await CreateTransactionAsync(api, accountId, OnInitDate, no: 2.5);

        // Assert
        (await ReadTransactionAsync(fixture, zero)).No.Should().Be(0);
        (await ReadTransactionAsync(fixture, fraction)).No.Should().Be(2.5);
        (await ReadTransactionAsync(fixture, duplicate)).No.Should().Be(2.5);
    }

    /// <summary>
    ///     (EN) An update without `No` keeps the stored value through a text edit, a change of business day and a move to
    ///     another account; an update that sends `No` replaces it.<br />
    ///     (VI) Sửa không gửi `No` giữ giá trị đã lưu khi sửa mô tả, đổi ngày nghiệp vụ và chuyển account; sửa có gửi `No`
    ///     thì thay giá trị.
    /// </summary>
    [Fact]
    public async Task Put_Should_Keep_The_Stored_No_When_It_Is_Omitted_And_Replace_It_When_Sent()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-no-put");
        var accountId = await api.CreateAccountAsync("Put No account");
        var targetId = await api.CreateAccountAsync("Put No target");
        await CreateTransactionAsync(api, targetId, AfterInitDate, no: 80);
        var id = await CreateTransactionAsync(api, accountId, OnInitDate, no: 2.5);
        (string Name, Dictionary<string, string> Form)[] edits =
        [
            ("description", TransactionForm(accountId, OnInitDate, id: id, description: "Edited")),
            ("business day", TransactionForm(accountId, AfterInitDate, id: id)),
            ("account", TransactionForm(targetId, AfterInitDate, id: id))
        ];

        foreach (var (name, form) in edits)
        {
            // Act
            var reply = await PutAsync(api, id, form);

            // Assert
            reply.Status.Should().Be(HttpStatusCode.OK, $"{name}: {reply.Raw}");
            (await ReadTransactionAsync(fixture, id)).No.Should().Be(2.5, name);
        }

        var replaced = await PutAsync(api, id, TransactionForm(targetId, AfterInitDate, no: 0, id: id));
        replaced.Status.Should().Be(HttpStatusCode.OK, replaced.Raw);
        (await ReadTransactionAsync(fixture, id)).No.Should().Be(0);
    }

    /// <summary>
    ///     (EN) Two creates without `No` queue on the account lock and read the day only after they hold it: both end
    ///     above a `No` raised while they waited, and they differ from each other.<br />
    ///     (VI) Hai lệnh tạo không gửi `No` xếp hàng trên khóa account và chỉ đọc ngày sau khi giữ khóa: cả hai lớn hơn
    ///     `No` được nâng trong lúc chờ và khác nhau.
    /// </summary>
    [Fact]
    public async Task Concurrent_Creates_Should_Queue_On_The_Account_Lock_And_Get_Different_Nos()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-no-concurrent");
        var accountId = await api.CreateAccountAsync("Concurrent No account");
        var existing = await CreateTransactionAsync(api, accountId, OnInitDate, no: 1);
        await using var held = await AccountLock.HoldAsync(fixture, api.UserId, accountId);

        // Act
        var first = PostAsync(api, TransactionForm(accountId, OnInitDate));
        var second = PostAsync(api, TransactionForm(accountId, OnInitDate));
        await held.WaitForWaitersAsync(2, first, second);
        await fixture.ExecuteSqlAsync("UPDATE transactions SET no = 50 WHERE id = @id",
            new NpgsqlParameter("id", existing));
        await held.ReleaseAsync();
        var replies = await Task.WhenAll(first, second);

        // Assert
        var numbers = new List<double>();
        foreach (var reply in replies)
        {
            reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
            var row = await ReadTransactionAsync(fixture, reply.Id);
            row.No.Should().NotBeNull();
            numbers.Add(row.No!.Value);
        }

        numbers.Should().OnlyContain(number => number > 50).And.OnlyHaveUniqueItems();
    }

    /// <summary>
    ///     (EN) The create paths that do not take a `No` from the client (record payment, debt payment, disbursement) all
    ///     assign one above the existing values of the day.<br />
    ///     (VI) Các đường tạo không nhận `No` từ client (ghi nhận thanh toán, thanh toán nợ, giải ngân) đều gán `No` lớn
    ///     hơn các giá trị đã có trong ngày.
    /// </summary>
    [Fact]
    public async Task Every_Server_Side_Create_Path_Should_Assign_A_No()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-no-paths");
        var accountId = await api.CreateAccountAsync("Path No account");
        await CreateTransactionAsync(api, accountId, OnInitDate, no: 40);
        var periodId = await api.CreateExpectedAsync(new DateTime(2026, 5, 10), 100m, accountId: accountId);

        // Act
        var recorded = await ReplyAsync(api.RecordPaymentAsync(periodId));
        var payment = await ReplyAsync(api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()),
            PaymentBody(accountId, "2026-05-10")));
        var disbursement = await ReplyAsync(api.PostJsonAsync(DisbursementPath(Guid.NewGuid()),
            DisbursementBody(accountId, "2026-05-10")));

        // Assert
        var numbers = new List<double>();
        foreach (var (reply, property) in new[]
                 {
                     (recorded, "actualTransactionId"), (payment, "transactionId"), (disbursement, "transactionId")
                 })
        {
            reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
            var row = await ReadTransactionAsync(fixture, reply.Json.GetProperty(property).GetGuid());
            row.No.Should().NotBeNull();
            numbers.Add(row.No!.Value);
        }

        numbers.Should().OnlyContain(number => number > 40).And.OnlyHaveUniqueItems();
    }

    /// <summary>
    ///     (EN) The transaction list sorts by date and time, then `No`, then id, in both directions.<br />
    ///     (VI) Danh sách giao dịch xếp theo ngày giờ, rồi `No`, rồi id, cả hai chiều.
    /// </summary>
    [Fact]
    public async Task Filter_Should_Order_By_TransactionDate_Then_No_Then_Id()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-order");
        var accountId = await api.CreateAccountAsync("Order account");
        var secondNo = await CreateTransactionAsync(api, accountId, OnInitDate, no: 2);
        var earlierDay = await CreateTransactionAsync(api, accountId, OnInitDate.AddDays(-1), no: 9);
        var laterTime = await CreateTransactionAsync(api, accountId, OnInitDate.AddHours(1), no: 0.5);
        var firstNo = await CreateTransactionAsync(api, accountId, OnInitDate, no: 1);
        var secondNoAgain = await CreateTransactionAsync(api, accountId, OnInitDate, no: 2);
        // PostgreSQL orders uuid by its bytes, which is the ordinal order of the canonical text.
        var tied = new[] { secondNo, secondNoAgain }.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray();
        Guid[] ascending = [earlierDay, firstNo, tied[0], tied[1], laterTime];

        foreach (var (direction, expected) in new[] { (0, ascending), (1, ascending.Reverse().ToArray()) })
        {
            // Act
            var reply = await ReplyAsync(api.PostJsonAsync($"{TransactionRoute}/filter", new
            {
                orders = new[] { "TransactionDate", "No", "Id" }.Select(field => new { field, direction }),
                pagination = new { pageIndex = 1, pageSize = 50 }
            }));

            // Assert
            reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
            reply.Json.GetProperty("data").EnumerateArray().Select(row => row.GetProperty("id").GetGuid())
                .Should().Equal(expected, $"direction {direction}");
        }
    }

    /// <summary>
    ///     (EN) A filter without `orders`, omitted or empty, sorts by date and time, then `No`, then id, all descending,
    ///     and its pages hold every row once.<br />
    ///     (VI) Filter không gửi `orders`, bỏ hẳn hoặc rỗng, xếp theo ngày giờ, rồi `No`, rồi id, đều giảm dần, và các
    ///     trang chứa mỗi row đúng một lần.
    /// </summary>
    [Fact]
    public async Task Filter_Should_Page_By_TransactionDate_No_Id_Descending_When_Orders_Are_Not_Sent()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-default-order");
        var accountId = await api.CreateAccountAsync("Default order account");

        // Ids are fixed with SQL so that the order of rows with an equal date and `No` is known in advance.
        async Task<Guid> SeedAsync(int idNumber, DateTime date, double no)
        {
            var created = await CreateTransactionAsync(api, accountId, date, no);
            var id = new Guid($"00000000-0000-0000-0000-{idNumber:D12}");
            await fixture.ExecuteSqlAsync("UPDATE transactions SET id = @id WHERE id = @created",
                new NpgsqlParameter("id", id), new NpgsqlParameter("created", created));
            return id;
        }

        // Inserted out of order: neither the insert sequence nor the ids alone give the expected list.
        var tiedMiddle = await SeedAsync(5, OnInitDate, 2);
        var earlierDay = await SeedAsync(2, OnInitDate.AddDays(-1), 9);
        var laterTime = await SeedAsync(3, OnInitDate.AddHours(1), 0.5);
        var tiedHigh = await SeedAsync(6, OnInitDate, 2);
        var lowestNo = await SeedAsync(7, OnInitDate, 1);
        var tiedLow = await SeedAsync(4, OnInitDate, 2);
        var highestNo = await SeedAsync(1, OnInitDate, 5);
        // Pages of three split the tied rows between the first and the second page.
        Guid[] expected = [laterTime, highestNo, tiedHigh, tiedMiddle, tiedLow, lowestNo, earlierDay];
        (string Name, Func<object, object> Body)[] requests =
        [
            ("omitted", pagination => new { pagination }),
            ("empty", pagination => new { orders = Array.Empty<object>(), pagination })
        ];

        foreach (var (name, body) in requests)
        {
            var listed = new List<Guid>();
            for (var pageIndex = 1; pageIndex <= 3; pageIndex++)
            {
                // Act
                var reply = await ReplyAsync(api.PostJsonAsync($"{TransactionRoute}/filter",
                    body(new { pageIndex, pageSize = 3 })));

                // Assert
                reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
                listed.AddRange(reply.Json.GetProperty("data").EnumerateArray()
                    .Select(row => row.GetProperty("id").GetGuid()));
            }

            listed.Should().Equal(expected, $"orders {name}");
        }
    }

    // ------------------------------------------------------------------ account lock

    /// <summary>
    ///     (EN) Two moves in opposite directions between the same two accounts both succeed: the accounts are locked in one
    ///     fixed order, so neither request holds what the other one waits for.<br />
    ///     (VI) Hai lệnh chuyển ngược chiều giữa cùng hai account đều thành công: account được khóa theo một thứ tự cố định
    ///     nên không yêu cầu nào giữ thứ yêu cầu kia đang chờ.
    /// </summary>
    [Fact]
    public async Task Opposite_Moves_Between_Two_Accounts_Should_Both_Succeed_Without_Deadlock()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-deadlock");
        var left = await api.CreateAccountAsync("Left account");
        var right = await api.CreateAccountAsync("Right account");
        var fromLeft = await CreateTransactionAsync(api, left, OnInitDate);
        var fromRight = await CreateTransactionAsync(api, right, OnInitDate);
        await using var held = await AccountLock.HoldAsync(fixture, api.UserId, left, right);

        // Act
        var toRight = PutAsync(api, fromLeft, TransactionForm(right, OnInitDate, id: fromLeft));
        var toLeft = PutAsync(api, fromRight, TransactionForm(left, OnInitDate, id: fromRight));
        await held.WaitForWaitersAsync(2, toRight, toLeft);
        await held.ReleaseAsync();
        var replies = await Task.WhenAll(toRight, toLeft);

        // Assert
        replies.Should().OnlyContain(reply => reply.Status == HttpStatusCode.OK,
            string.Join(" | ", replies.Select(reply => reply.Raw)));
        (await ReadTransactionAsync(fixture, fromLeft)).AccountId.Should().Be(right);
        (await ReadTransactionAsync(fixture, fromRight)).AccountId.Should().Be(left);
    }

    /// <summary>
    ///     (EN) A move waits while the source account is locked, and also while the target account is locked.<br />
    ///     (VI) Lệnh chuyển account phải chờ khi account nguồn bị khóa, và cũng phải chờ khi account đích bị khóa.
    /// </summary>
    [Fact]
    public async Task Move_Should_Wait_For_The_Lock_Of_The_Source_And_Of_The_Target_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-move-locks");
        var source = await api.CreateAccountAsync("Source account");
        var target = await api.CreateAccountAsync("Target account");

        foreach (var (name, lockedAccount) in new[] { ("source", source), ("target", target) })
        {
            var id = await CreateTransactionAsync(api, source, OnInitDate);
            await using var held = await AccountLock.HoldAsync(fixture, api.UserId, lockedAccount);

            // Act
            var move = PutAsync(api, id, TransactionForm(target, OnInitDate, id: id));
            await held.WaitForWaitersAsync(1, move);
            var whileWaiting = await ReadTransactionAsync(fixture, id);
            await held.ReleaseAsync();
            var reply = await move;

            // Assert
            whileWaiting.AccountId.Should().Be(source, name);
            reply.Status.Should().Be(HttpStatusCode.OK, $"{name}: {reply.Raw}");
            (await ReadTransactionAsync(fixture, id)).AccountId.Should().Be(target, name);
        }
    }

    /// <summary>
    ///     (EN) While the account lock is held elsewhere, every public write (create, update, delete, record payment,
    ///     confirm) gives up after about five seconds with 409 `account_busy` and writes nothing; the same create succeeds
    ///     once the lock is free.<br />
    ///     (VI) Khi khóa account đang bị giữ, mọi thao tác ghi công khai (tạo, sửa, xóa, ghi nhận thanh toán, confirm) bỏ
    ///     cuộc sau khoảng năm giây với 409 `account_busy` và không ghi gì; cùng lệnh tạo thành công khi khóa được nhả.
    /// </summary>
    [Fact]
    public async Task Public_Writes_Should_Return_409_AccountBusy_And_Write_Nothing_When_The_Lock_Wait_Times_Out()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-busy-public");
        var accountId = await api.CreateAccountAsync("Busy account");
        var edited = await CreateTransactionAsync(api, accountId, OnInitDate);
        var deleted = await CreateTransactionAsync(api, accountId, OnInitDate);
        var periodId = await api.CreateExpectedAsync(new DateTime(2026, 5, 10), 100m, accountId: accountId);
        var actualId = await CreateTransactionAsync(api, accountId, OnInitDate);
        var confirmedPeriodId = await api.CreateExpectedAsync(new DateTime(2026, 5, 11), 10m, accountId: accountId);
        var before = await SnapshotAsync(fixture);
        await using var held = await AccountLock.HoldAsync(fixture, api.UserId, accountId);
        var watch = Stopwatch.StartNew();

        // Act
        (string Name, Task<Reply> Reply)[] requests =
        [
            ("create", PostAsync(api, TransactionForm(accountId, OnInitDate))),
            ("update", PutAsync(api, edited, TransactionForm(accountId, OnInitDate, id: edited, description: "Busy"))),
            ("delete", ReplyAsync(api.DeleteAsync($"{TransactionRoute}/{deleted}"))),
            ("record payment", ReplyAsync(api.RecordPaymentAsync(periodId))),
            ("confirm", ReplyAsync(api.ConfirmExpectedAsync(confirmedPeriodId, actualId)))
        ];
        await Task.WhenAll(requests.Select(request => request.Reply));
        var elapsed = watch.Elapsed;

        // Assert
        foreach (var (name, request) in requests)
            AssertError(await request, HttpStatusCode.Conflict, AccountBusyCode, name);
        elapsed.Should().BeGreaterThan(TimeSpan.FromSeconds(4.5)).And.BeLessThan(TimeSpan.FromSeconds(30));
        (await SnapshotAsync(fixture)).Should().Be(before);

        await held.ReleaseAsync();
        var retried = await PostAsync(api, TransactionForm(accountId, OnInitDate));
        retried.Status.Should().Be(HttpStatusCode.OK, retried.Raw);
    }

    /// <summary>
    ///     (EN) While the account lock is held elsewhere, the debt writes (payment, disbursement, linking an existing
    ///     transaction as either, releasing a payment, debt delete, debt close) answer 409 `concurrency_conflict`, which
    ///     the caller treats as temporary, and write nothing.<br />
    ///     (VI) Khi khóa account đang bị giữ, các thao tác ghi nợ (thanh toán, giải ngân, liên kết giao dịch có sẵn làm
    ///     một trong hai, hủy thanh toán, xóa khoản, đóng khoản) trả 409 `concurrency_conflict`, bên gọi coi là tạm thời,
    ///     và không ghi gì.
    /// </summary>
    [Fact]
    public async Task Debt_Writes_Should_Return_409_ConcurrencyConflict_And_Write_Nothing_When_The_Lock_Wait_Times_Out()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-busy-debt");
        var accountId = await api.CreateAccountAsync("Busy debt account");
        var debtId = Guid.NewGuid();
        var existing = await ReplyAsync(api.PostJsonAsync(DisbursementPath(debtId),
            DisbursementBody(accountId, "2026-05-10")));
        existing.Status.Should().Be(HttpStatusCode.OK, existing.Raw);
        var paid = await CreateTransactionAsync(api, accountId, OnInitDate, spent: 850m);
        var received = await CreateTransactionAsync(api, accountId, OnInitDate, spent: 0m, revenue: 5000m);
        // Its own debt, so that close does not queue behind the delete on the debt lock.
        var closedDebtId = Guid.NewGuid();
        var recorded = await ReplyAsync(api.PostJsonAsync(PaymentPath(closedDebtId, Guid.NewGuid()),
            PaymentBody(accountId, "2026-05-10")));
        recorded.Status.Should().Be(HttpStatusCode.OK, recorded.Raw);
        var releasedDebtId = Guid.NewGuid();
        var releasedPaymentId = Guid.NewGuid();
        var releasable = await ReplyAsync(api.PostJsonAsync(PaymentPath(releasedDebtId, releasedPaymentId),
            PaymentBody(accountId, "2026-05-10")));
        releasable.Status.Should().Be(HttpStatusCode.OK, releasable.Raw);
        var before = await SnapshotAsync(fixture);
        await using var held = await AccountLock.HoldAsync(fixture, api.UserId, accountId);
        var watch = Stopwatch.StartNew();

        // Act
        (string Name, Task<Reply> Reply)[] requests =
        [
            ("release payment", ReplyAsync(api.PostJsonAsync(ReleasePath(releasedDebtId, releasedPaymentId), new { }))),
            ("payment", ReplyAsync(api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()),
                PaymentBody(accountId, "2026-05-10")))),
            ("disbursement", ReplyAsync(api.PostJsonAsync(DisbursementPath(Guid.NewGuid()),
                DisbursementBody(accountId, "2026-05-10")))),
            ("delete debt", ReplyAsync(api.DeleteAsync($"{DebtRoute}/{debtId}"))),
            ("close debt", ReplyAsync(api.PostJsonAsync($"{DebtRoute}/{closedDebtId}/close", new { }))),
            ("link payment", ReplyAsync(api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()),
                PaymentLinkBody(paid)))),
            ("link disbursement", ReplyAsync(api.PostJsonAsync(DisbursementPath(Guid.NewGuid()),
                DisbursementLinkBody(received))))
        ];
        await Task.WhenAll(requests.Select(request => request.Reply));
        var elapsed = watch.Elapsed;

        // Assert
        foreach (var (name, request) in requests)
            AssertError(await request, HttpStatusCode.Conflict, "concurrency_conflict", name);
        elapsed.Should().BeGreaterThan(TimeSpan.FromSeconds(4.5)).And.BeLessThan(TimeSpan.FromSeconds(30));
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) Releasing takes the account lock only after its checks: while the lock is held elsewhere, a payment held by
    ///     another debt or by the disbursement answers 404, a permanently locked one 409, and an unknown one 200, all at
    ///     once and without writing.<br />
    ///     (VI) Hủy thanh toán chỉ lấy khóa account sau khi kiểm xong: khi khóa đang bị giữ, thanh toán đang thuộc khoản
    ///     khác hoặc là giải ngân trả 404, thanh toán bị khóa vĩnh viễn trả 409, thanh toán không tồn tại trả 200, tất cả
    ///     trả ngay và không ghi gì.
    /// </summary>
    [Fact]
    public async Task Release_Refusals_And_Unknown_Payments_Should_Answer_Without_Waiting_For_The_Account_Lock()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-release-refuse");
        var accountId = await api.CreateAccountAsync("Release account");
        var debtId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var closedDebtId = Guid.NewGuid();
        var permanentPaymentId = Guid.NewGuid();
        foreach (var (path, body) in new[]
                 {
                     (PaymentPath(debtId, paymentId), PaymentBody(accountId, "2026-05-10")),
                     (DisbursementPath(debtId), DisbursementBody(accountId, "2026-05-10")),
                     (PaymentPath(closedDebtId, permanentPaymentId), PaymentBody(accountId, "2026-05-10")),
                     ($"{DebtRoute}/{closedDebtId}/close", new { })
                 })
        {
            var seeded = await ReplyAsync(api.PostJsonAsync(path, body));
            seeded.Status.Should().Be(HttpStatusCode.OK, seeded.Raw);
        }

        var before = await SnapshotAsync(fixture);
        await using var held = await AccountLock.HoldAsync(fixture, api.UserId, accountId);
        var watch = Stopwatch.StartNew();

        // Act
        var otherDebt = await ReplyAsync(api.PostJsonAsync(ReleasePath(Guid.NewGuid(), paymentId), new { }));
        var disbursement = await ReplyAsync(api.PostJsonAsync(ReleasePath(debtId, debtId), new { }));
        var permanent = await ReplyAsync(api.PostJsonAsync(ReleasePath(closedDebtId, permanentPaymentId), new { }));
        var unknown = await ReplyAsync(api.PostJsonAsync(ReleasePath(debtId, Guid.NewGuid()), new { }));

        // Assert
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4.5), "no answer waits for the five-second lock");
        AssertError(otherDebt, HttpStatusCode.NotFound, "debt_payment_not_found", "payment of another debt");
        AssertError(disbursement, HttpStatusCode.NotFound, "debt_payment_not_found", "the disbursement");
        AssertError(permanent, HttpStatusCode.Conflict, "debt_linked_transaction_locked", "permanent payment");
        unknown.Status.Should().Be(HttpStatusCode.OK, unknown.Raw);
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) Confirm and linking take the account lock only after their checks: while the lock is held elsewhere every
    ///     refusal still answers at once with {code,message}, a missing period or transaction 404 before any 400, and
    ///     nothing is written.<br />
    ///     (VI) Confirm và liên kết chỉ lấy khóa account sau khi kiểm xong: khi khóa đang bị giữ, mọi từ chối vẫn trả ngay
    ///     {code,message}, kỳ hoặc giao dịch không tồn tại trả 404 trước mọi 400, và không ghi gì.
    /// </summary>
    [Fact]
    public async Task Confirm_And_Link_Refusals_Should_Answer_Without_Waiting_For_The_Account_Lock()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-refuse-before-lock");
        var accountId = await api.CreateAccountAsync("Refusal account");
        var free = await CreateTransactionAsync(api, accountId, OnInitDate, spent: 850m);
        var taken = await CreateTransactionAsync(api, accountId, OnInitDate, spent: 850m);
        var takenBy = await api.CreateExpectedAsync(new DateTime(2026, 5, 10), 10m, accountId: accountId);
        (await ReplyAsync(api.ConfirmExpectedAsync(takenBy, taken))).Status.Should().Be(HttpStatusCode.OK);
        var periodId = await api.CreateExpectedAsync(new DateTime(2026, 5, 11), 10m, accountId: accountId);
        var linked = await ReplyAsync(api.PostJsonAsync(DisbursementPath(Guid.NewGuid()),
            DisbursementBody(accountId, "2026-05-10")));
        linked.Status.Should().Be(HttpStatusCode.OK, linked.Raw);
        var linkedId = linked.Json.GetProperty("transactionId").GetGuid();
        var smallReceipt = await CreateTransactionAsync(api, accountId, OnInitDate, spent: 0m, revenue: 10m);
        var dollarAccountId = await api.CreateAccountAsync("Dollar account");
        var dollars = await CreateTransactionAsync(api, dollarAccountId, OnInitDate, spent: 850m);
        await fixture.ExecuteSqlAsync("UPDATE accounts SET currency = 'USD' WHERE id = @id",
            new NpgsqlParameter("id", dollarAccountId));
        var borrowedDebtId = Guid.NewGuid();
        var cancelled = await ScheduleAsync(api, borrowedDebtId, "borrow");
        await fixture.ExecuteSqlAsync("UPDATE expected_transactions SET status = 2 WHERE id = @id",
            new NpgsqlParameter("id", cancelled));
        var lentDebtId = Guid.NewGuid();
        var receivable = await ScheduleAsync(api, lentDebtId, "lend");
        var before = await SnapshotAsync(fixture);
        await using var held = await AccountLock.HoldAsync(fixture, api.UserId, accountId, dollarAccountId);
        (string Name, HttpStatusCode Status, string Code, Func<Task<HttpResponseMessage>> Request)[] requests =
        [
            ("confirm a missing period with an empty actual", HttpStatusCode.NotFound, "expected_transaction_not_found",
                () => api.ConfirmExpectedAsync(Guid.NewGuid(), Guid.Empty)),
            ("confirm with an empty actual", HttpStatusCode.BadRequest, "invalid_actual_transaction",
                () => api.ConfirmExpectedAsync(periodId, Guid.Empty)),
            ("confirm with a missing actual", HttpStatusCode.NotFound, "actual_transaction_not_found",
                () => api.ConfirmExpectedAsync(periodId, Guid.NewGuid())),
            ("confirm with a debt-linked actual", HttpStatusCode.Conflict, "debt_linked_transaction",
                () => api.ConfirmExpectedAsync(periodId, linkedId)),
            ("confirm with a linked actual", HttpStatusCode.Conflict, "already_linked",
                () => api.ConfirmExpectedAsync(periodId, taken)),
            ("link a missing transaction with an invalid amount", HttpStatusCode.NotFound,
                "actual_transaction_not_found", () => api.PostJsonAsync(
                    PaymentPath(Guid.NewGuid(), Guid.NewGuid()), PaymentLinkBody(Guid.NewGuid(), principal: -1m))),
            ("link another amount", HttpStatusCode.BadRequest, "debt_transaction_amount_mismatch",
                () => api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()),
                    PaymentLinkBody(free, principal: 1m))),
            ("link a confirmed transaction", HttpStatusCode.Conflict, "already_linked",
                () => api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()), PaymentLinkBody(taken))),
            ("link a transaction of another debt", HttpStatusCode.Conflict, "already_linked",
                () => api.PostJsonAsync(DisbursementPath(Guid.NewGuid()), DisbursementLinkBody(linkedId))),
            ("link the other side", HttpStatusCode.BadRequest, "debt_transaction_direction_mismatch",
                () => api.PostJsonAsync(DisbursementPath(Guid.NewGuid()), DisbursementLinkBody(free))),
            ("link a disbursement of another amount", HttpStatusCode.BadRequest, "debt_transaction_amount_mismatch",
                () => api.PostJsonAsync(DisbursementPath(Guid.NewGuid()), DisbursementLinkBody(smallReceipt))),
            ("link a transaction that is not VND", HttpStatusCode.BadRequest, "debt_account_not_vnd",
                () => api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()), PaymentLinkBody(dollars))),
            ("link to an installment that is not pending", HttpStatusCode.Conflict, "debt_installment_not_pending",
                () => api.PostJsonAsync(PaymentPath(borrowedDebtId, Guid.NewGuid()),
                    PaymentLinkBody(free, installmentId: cancelled))),
            ("link to an installment of the other direction", HttpStatusCode.Conflict,
                "debt_installment_direction_mismatch", () => api.PostJsonAsync(
                    PaymentPath(lentDebtId, Guid.NewGuid()), PaymentLinkBody(free, installmentId: receivable)))
        ];
        var watch = Stopwatch.StartNew();

        foreach (var (name, status, code, request) in requests)
        {
            // Act
            var reply = await ReplyAsync(request());

            // Assert
            AssertError(reply, status, code, name);
            reply.Json.EnumerateObject().Select(property => property.Name).Should()
                .BeEquivalentTo(["code", "message"], name);
        }

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4.5), "no refusal waits for the five-second lock");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A link re-checks the transaction once it holds the account lock. An amount or direction changed during the
    ///     wait answers the code of the first check, a debt link or a period answers already linked, a soft delete answers
    ///     404, a move to another account 409 `concurrency_conflict`, and nothing is written; a change of the description
    ///     alone still links.<br />
    ///     (VI) Gắn giao dịch kiểm lại giao dịch sau khi giữ khóa account. Số tiền hoặc chiều đổi trong lúc chờ trả mã của
    ///     lần kiểm đầu, có liên kết nợ hoặc kỳ trả đã liên kết, bị xóa mềm trả 404, chuyển account trả 409
    ///     `concurrency_conflict`, và không ghi gì; chỉ đổi mô tả thì vẫn gắn.
    /// </summary>
    [Theory]
    [InlineData("payment", "amount", HttpStatusCode.BadRequest, "debt_transaction_amount_mismatch")]
    [InlineData("payment", "direction", HttpStatusCode.BadRequest, "debt_transaction_direction_mismatch")]
    [InlineData("payment", "debt link", HttpStatusCode.Conflict, "already_linked")]
    [InlineData("payment", "period", HttpStatusCode.Conflict, "already_linked")]
    [InlineData("payment", "soft delete", HttpStatusCode.NotFound, "actual_transaction_not_found")]
    [InlineData("payment", "account", HttpStatusCode.Conflict, "concurrency_conflict")]
    [InlineData("payment", "description", HttpStatusCode.OK, null)]
    [InlineData("disbursement", "amount", HttpStatusCode.BadRequest, "debt_transaction_amount_mismatch")]
    [InlineData("disbursement", "period", HttpStatusCode.Conflict, "already_linked")]
    [InlineData("disbursement", "soft delete", HttpStatusCode.NotFound, "actual_transaction_not_found")]
    [InlineData("disbursement", "description", HttpStatusCode.OK, null)]
    public async Task Link_Should_Check_Again_A_Transaction_That_Changed_While_It_Waited_For_The_Account_Lock(
        string kind, string change, HttpStatusCode status, string? code)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-link-changed");
        var accountId = await api.CreateAccountAsync("Changed link account");
        var otherAccountId = await api.CreateAccountAsync("Changed link target");
        var periodId = await api.CreateExpectedAsync(new DateTime(2026, 5, 10), 10m, accountId: accountId);
        var payment = string.Equals(kind, "payment", StringComparison.Ordinal);
        var id = await CreateTransactionAsync(api, accountId, OnInitDate, spent: payment ? 850m : 0m,
            revenue: payment ? 0m : 5000m);
        var debtId = Guid.NewGuid();
        var sql = change switch
        {
            "amount" => "UPDATE transactions SET spent_amount = spent_amount * 2, revenue_amount = revenue_amount * 2 WHERE id = @id",
            "direction" => "UPDATE transactions SET spent_amount = revenue_amount, revenue_amount = spent_amount WHERE id = @id",
            "debt link" => "UPDATE transactions SET debt_id = @other, debt_link_id = @other, debt_link_kind = 1 WHERE id = @id",
            "period" => "UPDATE expected_transactions SET status = 1, actual_transaction_id = @id WHERE id = @period",
            "soft delete" => "UPDATE transactions SET is_deleted = '20260510000000' WHERE id = @id",
            "account" => "UPDATE transactions SET account_id = @account WHERE id = @id",
            _ => "UPDATE transactions SET description = 'Changed while waiting' WHERE id = @id"
        };
        await using var held = await AccountLock.HoldAsync(fixture, api.UserId, accountId);
        var linking = ReplyAsync(payment
            ? api.PostJsonAsync(PaymentPath(debtId, Guid.NewGuid()), PaymentLinkBody(id))
            : api.PostJsonAsync(DisbursementPath(debtId), DisbursementLinkBody(id)));
        await held.WaitForWaitersAsync(1, linking);
        (await fixture.ExecuteSqlAsync(sql, new NpgsqlParameter("id", id), new NpgsqlParameter("period", periodId),
            new NpgsqlParameter("account", otherAccountId), new NpgsqlParameter("other", Guid.NewGuid())))
            .Should().Be(1);
        var changed = await SnapshotAsync(fixture);

        // Act
        await held.ReleaseAsync();
        var reply = await linking;

        // Assert
        if (code is null)
        {
            reply.Status.Should().Be(status, reply.Raw);
            var row = await fixture.ReadAsync(database => database.Transactions.AsNoTracking()
                .SingleAsync(transaction => transaction.Id == id));
            row.DebtId.Should().Be(debtId);
            row.Description.Should().Be("Changed while waiting");
        }
        else
        {
            AssertError(reply, status, code, change);
            (await SnapshotAsync(fixture)).Should().Be(changed);
        }
    }

    /// <summary>
    ///     (EN) The five-second limit covers only the account lock: an update whose own UPDATE then waits longer on a row
    ///     lock still succeeds.<br />
    ///     (VI) Giới hạn năm giây chỉ áp cho khóa account: lệnh sửa mà UPDATE sau đó chờ khóa row lâu hơn vẫn thành công.
    /// </summary>
    [Fact]
    public async Task Lock_Timeout_Should_Not_Apply_To_Writes_Made_After_The_Account_Lock_Is_Taken()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-timeout-reset");
        var accountId = await api.CreateAccountAsync("Row lock account");
        var id = await CreateTransactionAsync(api, accountId, OnInitDate);
        await using var blocker = await fixture.OpenConnectionAsync();
        await using var rowLock = await blocker.BeginTransactionAsync();
        await using (var select = new NpgsqlCommand("SELECT 1 FROM transactions WHERE id = @id FOR UPDATE", blocker,
                         rowLock))
        {
            select.Parameters.AddWithValue("id", id);
            await select.ExecuteNonQueryAsync();
        }

        // Act
        var update = PutAsync(api, id, TransactionForm(accountId, OnInitDate, id: id, description: "After the wait"));
        await WaitForBlockedByAsync(fixture, blocker.ProcessID, 1, update);
        await Task.Delay(TimeSpan.FromSeconds(6.5));
        var finishedWhileBlocked = update.IsCompleted;
        await rowLock.RollbackAsync();
        var reply = await update;

        // Assert
        finishedWhileBlocked.Should().BeFalse("the row lock wait has no five-second limit");
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        (await ReadTransactionAsync(fixture, id)).Description.Should().Be("After the wait");
    }

    // ------------------------------------------------------------------ InitDate

    /// <summary>
    ///     (EN) Create rejects the last instant of the UTC+7 day before `InitDate` with 409 {code,message} naming the date,
    ///     accepts the first instant of `InitDate`, and accepts any date on an account without `InitDate`.<br />
    ///     (VI) Tạo giao dịch từ chối khoảnh khắc cuối của ngày UTC+7 trước `InitDate` bằng 409 {code,message} nêu ngày,
    ///     nhận khoảnh khắc đầu của `InitDate`, và nhận mọi ngày trên account không có `InitDate`.
    /// </summary>
    [Fact]
    public async Task Create_Should_Reject_The_Day_Before_InitDate_And_Accept_InitDate_Itself()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-init-create");
        var accountId = await api.CreateAccountAsync("InitDate account");
        var undatedId = await api.CreateAccountAsync("Account without InitDate");
        await SetInitDateAsync(fixture, accountId, InitDate);
        var before = await SnapshotAsync(fixture);

        // Act
        var rejected = await PostAsync(api, TransactionForm(accountId, LastInstantBeforeInitDate));
        var afterRejection = await SnapshotAsync(fixture);
        var accepted = await PostAsync(api, TransactionForm(accountId, FirstInstantOfInitDate));
        var undated = await PostAsync(api, TransactionForm(undatedId, new DateTime(2000, 1, 1)));

        // Assert
        AssertBeforeInitDate(rejected, "create");
        afterRejection.Should().Be(before);
        accepted.Status.Should().Be(HttpStatusCode.OK, accepted.Raw);
        undated.Status.Should().Be(HttpStatusCode.OK, undated.Raw);
    }

    /// <summary>
    ///     (EN) An update that moves the date before `InitDate`, or moves the transaction to an account whose `InitDate` is
    ///     later than the date, is rejected and changes nothing; the same move with a later date succeeds.<br />
    ///     (VI) Lệnh sửa đưa ngày về trước `InitDate`, hoặc chuyển giao dịch sang account có `InitDate` muộn hơn ngày, bị từ
    ///     chối và không đổi gì; cùng lệnh chuyển với ngày muộn hơn thì thành công.
    /// </summary>
    [Fact]
    public async Task Put_Should_Reject_A_Date_Change_Or_An_Account_Move_Before_InitDate()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-init-put");
        var accountId = await api.CreateAccountAsync("InitDate account");
        var undatedId = await api.CreateAccountAsync("Account without InitDate");
        var dated = await CreateTransactionAsync(api, accountId, OnInitDate);
        var moved = await CreateTransactionAsync(api, undatedId, new DateTime(2026, 5, 1, 9, 0, 0));
        await SetInitDateAsync(fixture, accountId, InitDate);
        var before = await SnapshotAsync(fixture);

        // Act
        var dateChange = await PutAsync(api, dated, TransactionForm(accountId, LastInstantBeforeInitDate, id: dated));
        var move = await PutAsync(api, moved, TransactionForm(accountId, new DateTime(2026, 5, 1, 9, 0, 0), id: moved));
        var afterRejections = await SnapshotAsync(fixture);
        var allowedMove = await PutAsync(api, moved, TransactionForm(accountId, AfterInitDate, id: moved));

        // Assert
        AssertBeforeInitDate(dateChange, "date change");
        AssertBeforeInitDate(move, "account move");
        afterRejections.Should().Be(before);
        allowedMove.Status.Should().Be(HttpStatusCode.OK, allowedMove.Raw);
        (await ReadTransactionAsync(fixture, moved)).AccountId.Should().Be(accountId);
    }

    /// <summary>
    ///     (EN) A stored transaction that is already before `InitDate` stays editable while its account and UTC+7 business
    ///     day are unchanged; moving it to another day that is still too early is rejected.<br />
    ///     (VI) Giao dịch đã nằm trước `InitDate` vẫn sửa được khi account và ngày nghiệp vụ UTC+7 không đổi; dời sang ngày
    ///     khác vẫn còn quá sớm thì bị từ chối.
    /// </summary>
    [Fact]
    public async Task Put_Should_Not_Check_InitDate_When_The_Account_And_Business_Day_Are_Unchanged()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-init-legacy");
        var accountId = await api.CreateAccountAsync("Legacy account");
        var stored = new DateTime(2026, 5, 1, 2, 0, 0);
        var id = await CreateTransactionAsync(api, accountId, stored);
        await SetInitDateAsync(fixture, accountId, InitDate);

        // Act
        var description = await PutAsync(api, id,
            TransactionForm(accountId, stored, id: id, description: "Legacy edit"));
        // 2026-04-30T20:00 UTC is 03:00 on 2026-05-01 in UTC+7: another UTC date, the same business day.
        var sameDay = await PutAsync(api, id,
            TransactionForm(accountId, new DateTime(2026, 4, 30, 20, 0, 0), id: id, description: "Same day"));
        var before = await SnapshotAsync(fixture);
        var otherDay = await PutAsync(api, id, TransactionForm(accountId, stored.AddDays(1), id: id));

        // Assert
        description.Status.Should().Be(HttpStatusCode.OK, description.Raw);
        sameDay.Status.Should().Be(HttpStatusCode.OK, sameDay.Raw);
        AssertBeforeInitDate(otherDay, "another early day");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) Record payment of a period dated before `InitDate` answers 409 {code,message}, leaves the period pending and
    ///     creates nothing; a period on `InitDate` is paid.<br />
    ///     (VI) Ghi nhận thanh toán cho kỳ có ngày trước `InitDate` trả 409 {code,message}, kỳ vẫn chờ và không tạo gì; kỳ
    ///     đúng ngày `InitDate` thì thanh toán được.
    /// </summary>
    [Fact]
    public async Task RecordPayment_Should_Reject_A_Period_Before_InitDate_And_Keep_It_Pending()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-init-record");
        var accountId = await api.CreateAccountAsync("Record account");
        var early = await api.CreateExpectedAsync(new DateTime(2026, 5, 9), 100m, accountId: accountId);
        var onDay = await api.CreateExpectedAsync(new DateTime(2026, 5, 10), 100m, accountId: accountId);
        await SetInitDateAsync(fixture, accountId, InitDate);
        var before = await SnapshotAsync(fixture);

        // Act
        var rejected = await ReplyAsync(api.RecordPaymentAsync(early));
        var afterRejection = await SnapshotAsync(fixture);
        var accepted = await ReplyAsync(api.RecordPaymentAsync(onDay));

        // Assert
        AssertBeforeInitDate(rejected, "record payment");
        afterRejection.Should().Be(before, "the period stays pending and no transaction is created");
        accepted.Status.Should().Be(HttpStatusCode.OK, accepted.Raw);
    }

    /// <summary>
    ///     (EN) A period with the minimum date still answers 400 `invalid_request`, because input validation comes before
    ///     `InitDate`.<br />
    ///     (VI) Kỳ có ngày nhỏ nhất vẫn trả 400 `invalid_request`, vì kiểm dữ liệu đứng trước `InitDate`.
    /// </summary>
    [Fact]
    public async Task RecordPayment_Should_Answer_InvalidRequest_When_The_Period_Date_Is_The_Minimum_Value()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-init-min");
        var accountId = await api.CreateAccountAsync("Minimum date account");
        var periodId = await api.CreateExpectedAsync(new DateTime(2026, 5, 10), 100m, accountId: accountId);
        await fixture.ExecuteSqlAsync("UPDATE expected_transactions SET expected_date = '0001-01-01' WHERE id = @id",
            new NpgsqlParameter("id", periodId));
        await SetInitDateAsync(fixture, accountId, InitDate);
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await ReplyAsync(api.RecordPaymentAsync(periodId));

        // Assert
        AssertError(reply, HttpStatusCode.BadRequest, "invalid_request", "minimum date");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A debt payment dated before `InitDate` answers 409 {code,message}, leaves no transaction and the installment
    ///     pending; the same payment reference is then recorded with a valid day.<br />
    ///     (VI) Thanh toán nợ có ngày trước `InitDate` trả 409 {code,message}, không để lại giao dịch và kỳ vẫn chờ; cùng
    ///     tham chiếu thanh toán sau đó ghi được với ngày hợp lệ.
    /// </summary>
    [Fact]
    public async Task DebtPayment_Should_Reject_A_Day_Before_InitDate_And_Accept_A_Valid_Day_Afterwards()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-init-payment");
        var accountId = await api.CreateAccountAsync("Payment account");
        var debtId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var schedule = await ReplyAsync(api.PostJsonAsync($"{DebtRoute}/{debtId}/schedules/1", new
        {
            direction = "borrow", firstDueDate = "2026-05-20", debtName = "Car loan", debtCounterparty = "Bank A",
            installments = new[] { new { principal = 800m, interest = 50m } }
        }));
        schedule.Status.Should().Be(HttpStatusCode.OK, schedule.Raw);
        var installmentId = schedule.Json.GetProperty("installments")[0].GetProperty("id").GetGuid();
        await SetInitDateAsync(fixture, accountId, InitDate);
        var before = await SnapshotAsync(fixture);

        // Act
        var rejected = await ReplyAsync(api.PostJsonAsync(PaymentPath(debtId, paymentId),
            PaymentBody(accountId, "2026-05-09", installmentId)));
        var afterRejection = await SnapshotAsync(fixture);
        var accepted = await ReplyAsync(api.PostJsonAsync(PaymentPath(debtId, paymentId),
            PaymentBody(accountId, "2026-05-10", installmentId)));

        // Assert
        AssertBeforeInitDate(rejected, "debt payment");
        afterRejection.Should().Be(before, "no transaction is created and the installment stays pending");
        accepted.Status.Should().Be(HttpStatusCode.OK, accepted.Raw);
    }

    /// <summary>
    ///     (EN) A disbursement dated before `InitDate` answers 409 {code,message} and creates nothing; a disbursement on
    ///     `InitDate` is then recorded for the same debt.<br />
    ///     (VI) Giải ngân có ngày trước `InitDate` trả 409 {code,message} và không tạo gì; cùng khoản nợ sau đó ghi được giải
    ///     ngân đúng ngày `InitDate`.
    /// </summary>
    [Fact]
    public async Task Disbursement_Should_Reject_A_Day_Before_InitDate_And_Accept_InitDate_Itself()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-init-disbursement");
        var accountId = await api.CreateAccountAsync("Disbursement account");
        var debtId = Guid.NewGuid();
        await SetInitDateAsync(fixture, accountId, InitDate);
        var before = await SnapshotAsync(fixture);

        // Act
        var rejected = await ReplyAsync(api.PostJsonAsync(DisbursementPath(debtId),
            DisbursementBody(accountId, "2026-05-09")));
        var afterRejection = await SnapshotAsync(fixture);
        var accepted = await ReplyAsync(api.PostJsonAsync(DisbursementPath(debtId),
            DisbursementBody(accountId, "2026-05-10")));

        // Assert
        AssertBeforeInitDate(rejected, "disbursement");
        afterRejection.Should().Be(before);
        accepted.Status.Should().Be(HttpStatusCode.OK, accepted.Raw);
    }

    /// <summary>
    ///     (EN) Confirming a period with an existing transaction, and linking an existing transaction as a debt payment or
    ///     disbursement, do not check `InitDate`.<br />
    ///     (VI) Xác nhận kỳ bằng giao dịch có sẵn, và liên kết giao dịch có sẵn làm thanh toán hoặc giải ngân nợ, không kiểm
    ///     `InitDate`.
    /// </summary>
    [Fact]
    public async Task Confirm_And_Link_Of_An_Existing_Transaction_Should_Not_Check_InitDate()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-init-link");
        var accountId = await api.CreateAccountAsync("Link account");
        var early = new DateTime(2026, 5, 1, 9, 0, 0);
        var confirmed = await CreateTransactionAsync(api, accountId, early);
        var paid = await CreateTransactionAsync(api, accountId, early, spent: 850m);
        var received = await CreateTransactionAsync(api, accountId, early, spent: 0m, revenue: 5000m);
        var periodId = await api.CreateExpectedAsync(early, 10m, accountId: accountId);
        await SetInitDateAsync(fixture, accountId, InitDate);

        // Act
        var confirm = await ReplyAsync(api.ConfirmExpectedAsync(periodId, confirmed));
        var payment = await ReplyAsync(api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()),
            PaymentLinkBody(paid)));
        var disbursement = await ReplyAsync(api.PostJsonAsync(DisbursementPath(Guid.NewGuid()),
            DisbursementLinkBody(received)));

        // Assert
        confirm.Status.Should().Be(HttpStatusCode.OK, confirm.Raw);
        payment.Status.Should().Be(HttpStatusCode.OK, payment.Raw);
        disbursement.Status.Should().Be(HttpStatusCode.OK, disbursement.Raw);
    }

    // ------------------------------------------------------------------ ownership and order of checks

    /// <summary>
    ///     (EN) A create or move into another owner's account or a missing one answers the same 400 on `AccountId` alone,
    ///     even when the input is also invalid and the date is before that account's `InitDate`, and writes nothing.<br />
    ///     (VI) Tạo hoặc chuyển vào account của người khác hoặc không tồn tại trả cùng một 400 chỉ theo `AccountId`, kể cả
    ///     khi dữ liệu vào cũng sai và ngày trước `InitDate` của account đó, và không ghi gì.
    /// </summary>
    [Fact]
    public async Task Writes_Into_A_Foreign_Or_Missing_Account_Should_Return_The_Same_400_On_AccountId()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var owner = await fixture.LoginAsync("guard-owner-account-a");
        using var other = await fixture.LoginAsync("guard-owner-account-b");
        var accountId = await owner.CreateAccountAsync("Own account");
        var foreignId = await other.CreateAccountAsync("Foreign account");
        await SetInitDateAsync(fixture, foreignId, InitDate);
        var id = await CreateTransactionAsync(owner, accountId, OnInitDate);
        var before = await SnapshotAsync(fixture);
        var messages = new Dictionary<string, List<string>> { ["create"] = [], ["update"] = [] };

        foreach (var target in new[] { foreignId, Guid.NewGuid() })
        foreach (var spent in new[] { 10m, -1m })
        {
            // Act
            var create = await PostAsync(owner, TransactionForm(target, LastInstantBeforeInitDate, spent: spent));
            var update = await PutAsync(owner, id,
                TransactionForm(target, LastInstantBeforeInitDate, id: id, spent: spent));

            // Assert
            foreach (var (name, reply) in new[] { ("create", create), ("update", update) })
            {
                reply.Status.Should().Be(HttpStatusCode.BadRequest, $"{name}: {reply.Raw}");
                var errors = reply.Json.GetProperty("errors").EnumerateObject().ToList();
                errors.Should().ContainSingle(reply.Raw).Which.Name.Should().Be("AccountId");
                messages[name].Add(errors[0].Value.GetRawText());
                reply.Raw.Should().NotContain("2026-05-10");
            }
        }

        messages["create"].Distinct().Should().ContainSingle("foreign and missing must not be told apart");
        messages["update"].Distinct().Should().ContainSingle("foreign and missing must not be told apart");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) Invalid input on an owned account is reported before `InitDate`, on create, update and both debt writes.<br />
    ///     (VI) Dữ liệu vào sai trên account của mình được báo trước `InitDate`, ở tạo, sửa và cả hai thao tác ghi nợ.
    /// </summary>
    [Fact]
    public async Task Invalid_Input_Should_Be_Reported_Before_InitDate()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-validation-order");
        var accountId = await api.CreateAccountAsync("Validation account");
        var id = await CreateTransactionAsync(api, accountId, OnInitDate);
        await SetInitDateAsync(fixture, accountId, InitDate);
        var before = await SnapshotAsync(fixture);

        // Act
        var create = await PostAsync(api, TransactionForm(accountId, LastInstantBeforeInitDate, spent: -1m));
        var update = await PutAsync(api, id,
            TransactionForm(accountId, LastInstantBeforeInitDate, id: id, spent: -1m));
        var payment = await ReplyAsync(api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()),
            PaymentBody(accountId, "2026-05-09", principal: 10.001m)));
        var disbursement = await ReplyAsync(api.PostJsonAsync(DisbursementPath(Guid.NewGuid()),
            DisbursementBody(accountId, "2026-05-09", amount: 0m)));

        // Assert
        foreach (var reply in new[] { create, update })
        {
            reply.Status.Should().Be(HttpStatusCode.BadRequest, reply.Raw);
            reply.Json.GetProperty("errors").TryGetProperty("SpentAmount", out _).Should().BeTrue(reply.Raw);
        }

        AssertError(payment, HttpStatusCode.BadRequest, "invalid_request", "debt payment");
        AssertError(disbursement, HttpStatusCode.BadRequest, "invalid_request", "disbursement");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) The debt writes answer 404 `account_not_found` for another owner's account, never the `InitDate` error.<br />
    ///     (VI) Các thao tác ghi nợ trả 404 `account_not_found` cho account của người khác, không bao giờ trả lỗi `InitDate`.
    /// </summary>
    [Fact]
    public async Task Debt_Writes_Into_A_Foreign_Account_Should_Return_404_Without_InitDate()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var owner = await fixture.LoginAsync("guard-owner-debt-a");
        using var other = await fixture.LoginAsync("guard-owner-debt-b");
        var foreignId = await other.CreateAccountAsync("Foreign account");
        await SetInitDateAsync(fixture, foreignId, InitDate);
        var before = await SnapshotAsync(fixture);

        // Act
        var payment = await ReplyAsync(owner.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()),
            PaymentBody(foreignId, "2026-05-09")));
        var disbursement = await ReplyAsync(owner.PostJsonAsync(DisbursementPath(Guid.NewGuid()),
            DisbursementBody(foreignId, "2026-05-09")));

        // Assert
        foreach (var (name, reply) in new[] { ("payment", payment), ("disbursement", disbursement) })
        {
            AssertError(reply, HttpStatusCode.NotFound, "account_not_found", name);
            reply.Raw.Should().NotContain("2026-05-10", name);
        }

        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) Update and delete answer the same 404 {code,message} for another owner's transaction, a missing one and an
    ///     already deleted one, never the `InitDate` error, and write nothing.<br />
    ///     (VI) Sửa và xóa trả cùng một 404 {code,message} cho giao dịch của người khác, không tồn tại và đã xóa, không bao
    ///     giờ trả lỗi `InitDate`, và không ghi gì.
    /// </summary>
    [Fact]
    public async Task Put_And_Delete_Should_Return_The_Same_404_For_Foreign_Missing_And_Deleted_Transactions()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var owner = await fixture.LoginAsync("guard-missing-a");
        using var other = await fixture.LoginAsync("guard-missing-b");
        var accountId = await owner.CreateAccountAsync("Own account");
        var foreignAccountId = await other.CreateAccountAsync("Foreign account");
        var foreign = await CreateTransactionAsync(other, foreignAccountId, OnInitDate);
        var deleted = await CreateTransactionAsync(owner, accountId, OnInitDate);
        var firstDelete = await ReplyAsync(owner.DeleteAsync($"{TransactionRoute}/{deleted}"));
        firstDelete.Status.Should().Be(HttpStatusCode.OK, firstDelete.Raw);
        await SetInitDateAsync(fixture, accountId, InitDate);
        var before = await SnapshotAsync(fixture);
        var bodies = new List<string>();

        foreach (var (name, id) in new[] { ("foreign", foreign), ("missing", Guid.NewGuid()), ("deleted", deleted) })
        {
            // Act
            var update = await PutAsync(owner, id, TransactionForm(accountId, LastInstantBeforeInitDate, id: id));
            var delete = await ReplyAsync(owner.DeleteAsync($"{TransactionRoute}/{id}"));

            // Assert
            foreach (var reply in new[] { update, delete })
            {
                reply.Status.Should().Be(HttpStatusCode.NotFound, $"{name}: {reply.Raw}");
                reply.Json.EnumerateObject().Select(property => property.Name).Should()
                    .BeEquivalentTo(["code", "message"], name);
                bodies.Add(reply.Raw);
            }
        }

        bodies.Distinct().Should().ContainSingle("the three cases and both verbs must not be told apart");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A debt-linked transaction updated with another user's id and unchanged locked fields is saved and keeps its
    ///     owner.<br />
    ///     (VI) Giao dịch đang gắn nợ được sửa với user id của người khác và trường khóa không đổi thì lưu được và giữ owner.
    /// </summary>
    [Fact]
    public async Task Put_Should_Keep_The_Owner_Of_A_Debt_Linked_Transaction_When_The_Form_Names_Another_User()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-linked-owner");
        var accountId = await api.CreateAccountAsync("Linked account");
        var disbursement = await ReplyAsync(api.PostJsonAsync(DisbursementPath(Guid.NewGuid()),
            DisbursementBody(accountId, "2026-05-10")));
        disbursement.Status.Should().Be(HttpStatusCode.OK, disbursement.Raw);
        var id = disbursement.Json.GetProperty("transactionId").GetGuid();
        var form = TransactionForm(accountId, new DateTime(2026, 5, 10), id: id, spent: 0m, revenue: 5000m,
            description: "Edited linked row");
        form["UserId"] = Guid.NewGuid().ToString();

        // Act
        var reply = await PutAsync(api, id, form);

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        var row = await ReadTransactionAsync(fixture, id);
        row.UserId.Should().Be(api.UserId);
        row.Description.Should().Be("Edited linked row");
    }

    // ------------------------------------------------------------------ deleted accounts

    /// <summary>
    ///     (EN) A transaction of a deleted account is still editable while it stays on that account: an edit of its text
    ///     and amount, and a move to a later day, answer 200 and are stored.<br />
    ///     (VI) Giao dịch của account đã xóa vẫn sửa được khi không chuyển account: sửa mô tả và số tiền, và đổi sang ngày
    ///     muộn hơn, trả 200 và được lưu.
    /// </summary>
    [Fact]
    public async Task Put_Should_Save_A_Transaction_Of_A_Deleted_Account_When_It_Stays_On_That_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-deleted-edit");
        var accountId = await api.CreateAccountAsync("Deleted account");
        var id = await CreateTransactionAsync(api, accountId, OnInitDate, no: 2.5);
        await SetInitDateAsync(fixture, accountId, InitDate);
        await DeleteAccountAsync(fixture, api, accountId);

        // Act
        var edit = await PutAsync(api, id,
            TransactionForm(accountId, OnInitDate, id: id, spent: 25m, description: "Edited after delete"));

        // Assert
        edit.Status.Should().Be(HttpStatusCode.OK, edit.Raw);
        (await ReadTransactionAsync(fixture, id)).Should()
            .Be(new StoredTransaction(accountId, api.UserId, 2.5, "Edited after delete"));
        (await ReadAmountAndDateAsync(fixture, id)).Should().Be((25m, OnInitDate));

        // Act
        var laterDay = await PutAsync(api, id,
            TransactionForm(accountId, AfterInitDate, id: id, spent: 25m, description: "Later day"));

        // Assert
        laterDay.Status.Should().Be(HttpStatusCode.OK, laterDay.Raw);
        (await ReadAmountAndDateAsync(fixture, id)).Should().Be((25m, AfterInitDate));
    }

    /// <summary>
    ///     (EN) Moving a transaction of a deleted account to a day before that account's `InitDate` answers 409
    ///     `transaction_before_init_date` and changes nothing.<br />
    ///     (VI) Đổi ngày giao dịch của account đã xóa về trước `InitDate` của account đó trả 409
    ///     `transaction_before_init_date` và không đổi gì.
    /// </summary>
    [Fact]
    public async Task Put_Should_Reject_A_Date_Before_The_InitDate_Of_A_Deleted_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-deleted-init");
        var accountId = await api.CreateAccountAsync("Deleted InitDate account");
        var id = await CreateTransactionAsync(api, accountId, OnInitDate);
        await SetInitDateAsync(fixture, accountId, InitDate);
        await DeleteAccountAsync(fixture, api, accountId);
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await PutAsync(api, id, TransactionForm(accountId, LastInstantBeforeInitDate, id: id));

        // Assert
        AssertBeforeInitDate(reply, "deleted account");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A move to a deleted account, from a live account or from another deleted one, is refused on AccountId and
    ///     changes nothing.<br />
    ///     (VI) Chuyển sang account đã xóa, từ account còn dùng hoặc từ account đã xóa khác, bị từ chối trên AccountId và
    ///     không đổi gì.
    /// </summary>
    [Fact]
    public async Task Put_Should_Refuse_A_Move_To_A_Deleted_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-deleted-target");
        var liveId = await api.CreateAccountAsync("Live account");
        var sourceId = await api.CreateAccountAsync("Deleted source");
        var targetId = await api.CreateAccountAsync("Deleted target");
        var onLive = await CreateTransactionAsync(api, liveId, OnInitDate);
        var onDeleted = await CreateTransactionAsync(api, sourceId, OnInitDate);
        await DeleteAccountAsync(fixture, api, sourceId);
        await DeleteAccountAsync(fixture, api, targetId);
        var before = await SnapshotAsync(fixture);

        // Act
        var fromLive = await PutAsync(api, onLive, TransactionForm(targetId, OnInitDate, id: onLive));
        var fromDeleted = await PutAsync(api, onDeleted, TransactionForm(targetId, OnInitDate, id: onDeleted));

        // Assert
        AssertAccountRefused(fromLive, "from a live account");
        AssertAccountRefused(fromDeleted, "from a deleted account");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A transaction of a deleted account can be moved to a live account of the same owner.<br />
    ///     (VI) Giao dịch của account đã xóa chuyển được sang account còn dùng của cùng owner.
    /// </summary>
    [Fact]
    public async Task Put_Should_Move_A_Transaction_From_A_Deleted_Account_To_A_Live_One()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("guard-deleted-source");
        var sourceId = await api.CreateAccountAsync("Deleted source");
        var targetId = await api.CreateAccountAsync("Live target");
        var id = await CreateTransactionAsync(api, sourceId, OnInitDate);
        await DeleteAccountAsync(fixture, api, sourceId);

        // Act
        var reply = await PutAsync(api, id, TransactionForm(targetId, OnInitDate, id: id));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        (await ReadTransactionAsync(fixture, id)).AccountId.Should().Be(targetId);
    }

    /// <summary>
    ///     (EN) Another user's account stays refused for a transaction of a deleted account: as a move target, live or
    ///     deleted, and as the stored account of the owner's transaction (set with SQL), live or deleted.<br />
    ///     (VI) Account của người khác vẫn bị từ chối với giao dịch của account đã xóa: khi là account đích, còn dùng hoặc
    ///     đã xóa, và khi là account đang lưu trên giao dịch của owner (gán bằng SQL), còn dùng hoặc đã xóa.
    /// </summary>
    [Fact]
    public async Task Put_Should_Refuse_Another_Users_Account_Even_When_It_Is_Deleted()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var owner = await fixture.LoginAsync("guard-deleted-owner-a");
        using var other = await fixture.LoginAsync("guard-deleted-owner-b");
        var accountId = await owner.CreateAccountAsync("Own deleted account");
        var foreignLiveId = await other.CreateAccountAsync("Foreign live account");
        var foreignDeletedId = await other.CreateAccountAsync("Foreign deleted account");
        await SetInitDateAsync(fixture, foreignDeletedId, InitDate);
        var id = await CreateTransactionAsync(owner, accountId, OnInitDate);
        await DeleteAccountAsync(fixture, owner, accountId);
        await DeleteAccountAsync(fixture, other, foreignDeletedId);
        var before = await SnapshotAsync(fixture);

        foreach (var (name, foreignId) in new[] { ("live", foreignLiveId), ("deleted", foreignDeletedId) })
        {
            // Act
            var move = await PutAsync(owner, id, TransactionForm(foreignId, OnInitDate, id: id));

            // Assert
            AssertAccountRefused(move, $"move to a foreign {name} account");
            (await SnapshotAsync(fixture)).Should().Be(before, name);
        }

        foreach (var (name, foreignId) in new[] { ("live", foreignLiveId), ("deleted", foreignDeletedId) })
        {
            await fixture.ExecuteSqlAsync("UPDATE transactions SET account_id = @account WHERE id = @id",
                new NpgsqlParameter("account", foreignId), new NpgsqlParameter("id", id));
            var seeded = await SnapshotAsync(fixture);

            // Act
            var kept = await PutAsync(owner, id,
                TransactionForm(foreignId, LastInstantBeforeInitDate, id: id, description: "Kept foreign account"));

            // Assert
            AssertAccountRefused(kept, $"keep a foreign {name} account");
            kept.Raw.Should().NotContain("2026-05-10", "the InitDate of a foreign account is never shown");
            (await SnapshotAsync(fixture)).Should().Be(seeded, name);
        }
    }

    // ------------------------------------------------------------------ requests

    private static Dictionary<string, string> TransactionForm(Guid accountId, DateTime date, double? no = null,
        Guid? id = null, decimal spent = 10m, decimal revenue = 0m, string description = "Guarded transaction")
    {
        var form = new Dictionary<string, string>
        {
            ["AccountId"] = accountId.ToString(),
            ["TransactionDate"] = date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["SpentAmount"] = spent.ToString(CultureInfo.InvariantCulture),
            ["RevenueAmount"] = revenue.ToString(CultureInfo.InvariantCulture),
            ["Balance"] = "0",
            ["CategoryType"] = spent != 0m ? "Expense" : "Income",
            ["Description"] = description
        };
        // Form values are parsed with the current culture of the in-process host.
        if (no is { } number) form["No"] = number.ToString(CultureInfo.CurrentCulture);
        if (id is { } transactionId) form["Id"] = transactionId.ToString();
        return form;
    }

    private static Task<Reply> PostAsync(BackendFinanceClient api, Dictionary<string, string> form) =>
        ReplyAsync(api.PostFormAsync(TransactionRoute, form));

    private static Task<Reply> PutAsync(BackendFinanceClient api, Guid id, Dictionary<string, string> form) =>
        ReplyAsync(api.PutFormAsync($"{TransactionRoute}/{id}", form));

    private static async Task<Guid> CreateTransactionAsync(BackendFinanceClient api, Guid accountId, DateTime date,
        double? no = null, decimal spent = 10m, decimal revenue = 0m)
    {
        var reply = await PostAsync(api, TransactionForm(accountId, date, no, spent: spent, revenue: revenue));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        return reply.Id;
    }

    private static string PaymentPath(Guid debtId, Guid paymentId) =>
        $"{DebtRoute}/{debtId}/payments/{paymentId}/record";

    private static string ReleasePath(Guid debtId, Guid paymentId) =>
        $"{DebtRoute}/{debtId}/payments/{paymentId}/release";

    private static string DisbursementPath(Guid debtId) => $"{DebtRoute}/{debtId}/disbursement";

    // A schedule of one installment of 850; returns its id.
    private static async Task<Guid> ScheduleAsync(BackendFinanceClient api, Guid debtId, string direction)
    {
        var reply = await ReplyAsync(api.PostJsonAsync($"{DebtRoute}/{debtId}/schedules/1", new
        {
            direction, firstDueDate = "2026-05-31", debtName = "Car loan",
            installments = new[] { new { principal = 800m, interest = 50m } }
        }));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        return reply.Json.GetProperty("installments")[0].GetProperty("id").GetGuid();
    }

    private static object PaymentBody(Guid accountId, string paymentDate, Guid? installmentId = null,
        decimal principal = 800m) => new
    {
        mode = "create", direction = "borrow", principal, interest = 50m, accountId, paymentDate, installmentId,
        debtName = "Car loan"
    };

    private static object DisbursementBody(Guid accountId, string date, decimal amount = 5000m) =>
        new { mode = "create", direction = "borrow", amount, accountId, date, debtName = "Car loan" };

    private static object PaymentLinkBody(Guid transactionId, decimal principal = 800m, Guid? installmentId = null) =>
        new { mode = "link", direction = "borrow", principal, interest = 50m, transactionId, installmentId };

    private static object DisbursementLinkBody(Guid transactionId) =>
        new { mode = "link", direction = "borrow", amount = 5000m, transactionId };

    // ------------------------------------------------------------------ replies

    private sealed record Reply(HttpStatusCode Status, string Raw, JsonElement Json)
    {
        public Guid Id => Json.GetProperty("id").GetGuid();
    }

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

    private static void AssertError(Reply reply, HttpStatusCode status, string code, string because)
    {
        reply.Status.Should().Be(status, $"{because}: {reply.Raw}");
        reply.Json.GetProperty("code").GetString().Should().Be(code, $"{because}: {reply.Raw}");
        reply.Json.GetProperty("message").GetString().Should().NotBeNullOrWhiteSpace(because);
    }

    private static void AssertBeforeInitDate(Reply reply, string because)
    {
        AssertError(reply, HttpStatusCode.Conflict, BeforeInitDateCode, because);
        reply.Json.EnumerateObject().Select(property => property.Name).Should()
            .BeEquivalentTo(["code", "message"], because);
        reply.Json.GetProperty("message").GetString().Should().Contain("2026-05-10", because);
    }

    private static void AssertAccountRefused(Reply reply, string because)
    {
        reply.Status.Should().Be(HttpStatusCode.BadRequest, $"{because}: {reply.Raw}");
        reply.Json.GetProperty("errors").EnumerateObject().Select(property => property.Name).Should()
            .ContainSingle(because).Which.Should().Be("AccountId", because);
    }

    // ------------------------------------------------------------------ database

    private static async Task DeleteAccountAsync(Thm3PostgresFixture fixture, BackendFinanceClient api, Guid accountId)
    {
        var reply = await ReplyAsync(api.DeleteAsync($"/api/Account/{accountId}"));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        var deletedMark = await fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters()
            .Where(account => account.Id == accountId).Select(account => account.IsDeleted).SingleAsync());
        deletedMark.Should().NotBeNull("the account is soft deleted and its transactions stay");
    }

    private static Task<(decimal Spent, DateTime Date)> ReadAmountAndDateAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ReadAsync(async database =>
        {
            var row = await database.Transactions.AsNoTracking().IgnoreQueryFilters()
                .SingleAsync(transaction => transaction.Id == id);
            return (row.SpentAmount, row.TransactionDate);
        });

    private sealed record StoredTransaction(Guid AccountId, Guid UserId, double? No, string? Description);

    private static Task<StoredTransaction> ReadTransactionAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.Id == id)
            .Select(row => new StoredTransaction(row.AccountId!.Value, row.UserId!.Value, row.No, row.Description))
            .SingleAsync());

    private static Task<int> SetInitDateAsync(Thm3PostgresFixture fixture, Guid accountId, DateOnly initDate) =>
        fixture.ExecuteSqlAsync("UPDATE accounts SET init_date = @initDate WHERE id = @id",
            new NpgsqlParameter("initDate", initDate), new NpgsqlParameter("id", accountId));

    // Every account, transaction, period and recalculation mark as JSON plus its xmin: any write, even of equal values,
    // changes it.
    private static async Task<string> SnapshotAsync(Thm3PostgresFixture fixture)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("""
            SELECT string_agg(entry, '|' ORDER BY entry) FROM (
                SELECT to_jsonb(a)::text || ':' || a.xmin::text AS entry FROM accounts a
                UNION ALL SELECT to_jsonb(t)::text || ':' || t.xmin::text FROM transactions t
                UNION ALL SELECT to_jsonb(e)::text || ':' || e.xmin::text FROM expected_transactions e
                UNION ALL SELECT to_jsonb(s)::text || ':' || s.xmin::text FROM account_balance_states s
            ) AS rows
            """, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    // ------------------------------------------------------------------ locks

    private static async Task WaitForBlockedByAsync(Thm3PostgresFixture fixture, int blockerProcessId, int waiters,
        params Task[] requests)
    {
        await using var observer = await fixture.OpenConnectionAsync();
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(20))
        {
            await using (var command = new NpgsqlCommand("""
                SELECT count(*) FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                  AND @blocker = ANY(pg_blocking_pids(pid))
                """, observer))
            {
                command.Parameters.AddWithValue("blocker", blockerProcessId);
                if ((long)(await command.ExecuteScalarAsync())! >= waiters) return;
            }

            if (requests.Any(request => request.IsCompleted))
                throw new InvalidOperationException("A request completed without waiting for the held lock.");
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        throw new TimeoutException($"Fewer than {waiters} requests queued on the held lock.");
    }

    /// <summary>
    ///     (EN) Holds the advisory lock of one or more accounts from a separate session, with the same key the
    ///     application uses: `account:{owner:N}:{account:N}`.<br />
    ///     (VI) Giữ advisory lock của một hay nhiều account từ session riêng, cùng khóa mà ứng dụng dùng:
    ///     `account:{owner:N}:{account:N}`.
    /// </summary>
    private sealed class AccountLock(Thm3PostgresFixture fixture, NpgsqlConnection connection) : IAsyncDisposable
    {
        private bool _released;

        public static async Task<AccountLock> HoldAsync(Thm3PostgresFixture fixture, Guid owner,
            params Guid[] accountIds)
        {
            var connection = await fixture.OpenConnectionAsync();
            foreach (var accountId in accountIds)
            {
                await using var command = new NpgsqlCommand(
                    "SELECT pg_advisory_lock(hashtextextended(@key, 0))", connection);
                command.Parameters.AddWithValue("key", $"account:{owner:N}:{accountId:N}");
                await command.ExecuteNonQueryAsync();
            }

            return new AccountLock(fixture, connection);
        }

        public Task WaitForWaitersAsync(int waiters, params Task[] requests) =>
            WaitForBlockedByAsync(fixture, connection.ProcessID, waiters, requests);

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
}
