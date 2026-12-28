using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using CoreFinance.Api.BackgroundServices;
using CoreFinance.Application.Interfaces;
using CoreFinance.Domain.Constants;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the debt link locks: a transaction that holds a debt link rejects any change of
///     its locked columns and any delete with 409, while the other columns stay editable through the same multipart form
///     the frontend sends; a period that belongs to a debt rejects the six period operations; ordinary rows keep their
///     behaviour, and concurrent writers get a 409 from the real xmin. Debt-linked rows are seeded directly because no API
///     creates them.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho khóa liên kết nợ: giao dịch đang giữ liên kết nợ từ chối mọi thay đổi
///     cột bị khóa và mọi lần xóa bằng 409, trong khi các cột khác vẫn sửa được qua đúng form multipart mà frontend gửi;
///     kỳ thuộc khoản nợ từ chối sáu thao tác kỳ; row thường giữ nguyên hành vi, và các lần ghi đồng thời nhận 409 từ
///     xmin thật. Row gắn nợ được seed trực tiếp vì chưa có API nào tạo chúng.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class DebtLockPostgresTests
{
    private const string TransactionRoute = "/api/Transaction";
    private const string ExpectedRoute = "/api/ExpectedTransaction";
    private const string ProblemMediaType = "application/problem+json";

    // Microsecond precision and not midnight: a rounded or date-only bind cannot keep this value bit-identical.
    private static readonly DateTime SeededDate = new DateTime(2026, 11, 2, 9, 30, 15, 123).AddTicks(4560);

    private static readonly LinkShape[] LinkShapes =
    [
        new("payment", DebtLinkKind.Payment, false, CoreFinanceMessages.DebtPaymentTransactionLocked),
        new("disbursement", DebtLinkKind.Disbursement, false, CoreFinanceMessages.DebtDisbursementTransactionLocked),
        new("permanent payment", DebtLinkKind.Payment, true, CoreFinanceMessages.DebtTransactionPermanentlyLocked),
        new("permanent disbursement", DebtLinkKind.Disbursement, true,
            CoreFinanceMessages.DebtTransactionPermanentlyLocked)
    ];

    private sealed record LinkShape(string Name, DebtLinkKind Kind, bool Permanent, string Message);

    // ------------------------------------------------------------------ transactions: locked columns

    /// <summary>
    ///     (EN) Reading a linked transaction and sending its values back as the multipart form the frontend builds, with
    ///     only the description changed, answers 200 for every kind and permanence and leaves every locked column and
    ///     debt link column bit-identical in the database; this also proves how the form binds the date.<br />
    ///     (VI) Đọc giao dịch đang gắn nợ rồi gửi lại giá trị dưới dạng form multipart do frontend dựng, chỉ đổi mô tả,
    ///     trả 200 với mọi loại và mức khóa và giữ mọi cột khóa lẫn cột liên kết nợ giống hệt từng bit trong database; test
    ///     này cũng chứng minh cách form bind ngày.
    /// </summary>
    [Fact]
    public async Task Put_Should_Return_200_And_Keep_Every_Locked_Column_Bit_Identical_When_The_Frontend_Form_Changes_Only_The_Description()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "debt-lock-frontend-form");
        var accountId = await caller.Api.CreateAccountAsync("Debt lock account");
        var rows = LinkShapes.Select(shape => LinkedRow(caller.UserId, accountId, shape)).ToArray();
        await SeedAsync(fixture, rows);

        foreach (var (shape, row) in LinkShapes.Zip(rows))
        {
            var before = await ReadLockedColumnsAsync(fixture, row.Id);
            var json = await ReadJsonAsync(caller.Api.GetAsync($"{TransactionRoute}/{row.Id}"));
            var fields = FrontendFields(json);
            fields.Should().ContainKey("userId", shape.Name);
            fields["transactionDate"].Should().Contain(".123456", "the value read back must carry its microseconds");
            fields["description"] = "Edited by the frontend";

            // Act
            using var response = await PutFormAsync(caller.Http, row.Id, fields);

            // Assert
            var content = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"{shape.Name}: {content}");
            (await ReadLockedColumnsAsync(fixture, row.Id)).Should().BeEquivalentTo(before, shape.Name);
            (await ScalarAsync<string>(fixture, "SELECT description FROM transactions WHERE id = @id", row.Id))
                .Should().Be("Edited by the frontend", shape.Name);
        }
    }

    /// <summary>
    ///     (EN) Changing exactly one locked field of a linked transaction by the smallest amount (0.01, one microsecond,
    ///     another account, any deleted marker) answers 409 with the lock code and message and leaves the whole row,
    ///     xmin included, untouched. Another user's id is not a change: the edit is saved and the owner is kept.<br />
    ///     (VI) Đổi đúng một trường khóa của giao dịch đang gắn nợ theo lượng nhỏ nhất (0.01, một micro giây, tài khoản
    ///     khác, dấu xóa bất kỳ) trả 409 với mã và thông báo khóa và giữ nguyên toàn bộ row, kể cả xmin. User id của người
    ///     khác không phải thay đổi: lệnh sửa được lưu và owner giữ nguyên.
    /// </summary>
    [Fact]
    public async Task Put_Should_Return_409_And_Leave_The_Row_Untouched_When_Any_Locked_Field_Changes()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "debt-lock-locked-fields");
        var accountId = await caller.Api.CreateAccountAsync("Debt lock account");
        var otherAccountId = await caller.Api.CreateAccountAsync("Other debt lock account");
        var row = LinkedRow(caller.UserId, accountId, LinkShapes[0]);
        await SeedAsync(fixture, row);
        var baseFields = FrontendFields(await ReadJsonAsync(caller.Api.GetAsync($"{TransactionRoute}/{row.Id}")));
        var before = await SnapshotAsync(fixture, "transactions", row.Id);
        var changes = new Dictionary<string, Action<Dictionary<string, string>>>
        {
            ["SpentAmount"] = fields => fields["spentAmount"] = AddOneCent(fields["spentAmount"]),
            ["RevenueAmount"] = fields => fields["revenueAmount"] = AddOneCent(fields["revenueAmount"]),
            ["AccountId"] = fields => fields["accountId"] = otherAccountId.ToString(),
            ["TransactionDate"] = fields =>
                fields["transactionDate"] = SeededDate.AddTicks(10).ToString("O", CultureInfo.InvariantCulture),
            ["Deleted"] = fields => fields["deleted"] = "20261123000000"
        };

        foreach (var (name, change) in changes)
        {
            var fields = new Dictionary<string, string>(baseFields);
            change(fields);

            // Act
            using var response = await PutFormAsync(caller.Http, row.Id, fields);

            // Assert
            await AssertErrorAsync(response, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtLinkedTransactionLocked,
                LinkShapes[0].Message, name);
            (await SnapshotAsync(fixture, "transactions", row.Id)).Should().Be(before, name);
        }

        var otherOwner = new Dictionary<string, string>(baseFields) { ["userId"] = Guid.NewGuid().ToString() };
        using var saved = await PutFormAsync(caller.Http, row.Id, otherOwner);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await fixture.ReadAsync(database => database.Transactions.AsNoTracking()
            .Where(stored => stored.Id == row.Id).Select(stored => stored.UserId).SingleAsync()))
            .Should().Be(caller.UserId, "the owner is never taken from the update form");
    }

    /// <summary>
    ///     (EN) A rejected change of a locked field reports the message of the link: payment, disbursement, or the
    ///     permanent message that wins over the kind.<br />
    ///     (VI) Thay đổi trường khóa bị từ chối báo thông báo theo liên kết: thanh toán, giải ngân, hoặc thông báo khóa vĩnh
    ///     viễn được ưu tiên hơn loại liên kết.
    /// </summary>
    [Fact]
    public async Task Put_Should_Report_The_Message_Of_The_Link_When_A_Locked_Field_Changes()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "debt-lock-put-messages");
        var accountId = await caller.Api.CreateAccountAsync("Debt lock account");
        var rows = LinkShapes.Select(shape => LinkedRow(caller.UserId, accountId, shape)).ToArray();
        await SeedAsync(fixture, rows);

        foreach (var (shape, row) in LinkShapes.Zip(rows))
        {
            var fields = FrontendFields(await ReadJsonAsync(caller.Api.GetAsync($"{TransactionRoute}/{row.Id}")));
            fields["spentAmount"] = AddOneCent(fields["spentAmount"]);
            var before = await SnapshotAsync(fixture, "transactions", row.Id);

            // Act
            using var response = await PutFormAsync(caller.Http, row.Id, fields);

            // Assert
            await AssertErrorAsync(response, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtLinkedTransactionLocked,
                shape.Message, shape.Name);
            (await SnapshotAsync(fixture, "transactions", row.Id)).Should().Be(before, shape.Name);
        }
    }

    /// <summary>
    ///     (EN) Deleting a linked transaction of each kind and permanence answers 409 with the message of the link; the row
    ///     is still present, not soft-deleted, untouched down to xmin and still readable by id.<br />
    ///     (VI) Xóa giao dịch đang gắn nợ thuộc mọi loại và mức khóa trả 409 với thông báo theo liên kết; row vẫn còn, chưa bị
    ///     xóa mềm, không đổi tới cả xmin và vẫn đọc được theo id.
    /// </summary>
    [Fact]
    public async Task Delete_Should_Return_409_With_The_Message_Of_The_Link_And_Keep_The_Row_Visible()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "debt-lock-delete");
        var accountId = await caller.Api.CreateAccountAsync("Debt lock account");
        var rows = LinkShapes.Select(shape => LinkedRow(caller.UserId, accountId, shape)).ToArray();
        await SeedAsync(fixture, rows);

        foreach (var (shape, row) in LinkShapes.Zip(rows))
        {
            var before = await SnapshotAsync(fixture, "transactions", row.Id);

            // Act
            using var response = await caller.Api.DeleteAsync($"{TransactionRoute}/{row.Id}");

            // Assert
            await AssertErrorAsync(response, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtLinkedTransactionLocked,
                shape.Message, shape.Name);
            (await SnapshotAsync(fixture, "transactions", row.Id)).Should().Be(before, shape.Name);
            (await ScalarAsync<bool>(fixture, "SELECT is_deleted IS NULL FROM transactions WHERE id = @id", row.Id))
                .Should().BeTrue(shape.Name);
            (await ReadJsonAsync(caller.Api.GetAsync($"{TransactionRoute}/{row.Id}"))).GetProperty("id").GetGuid()
                .Should().Be(row.Id, shape.Name);
        }
    }

    /// <summary>
    ///     (EN) A locked-field change that is also invalid input answers the 400 validation problem, not 409: validation
    ///     runs before the lock check and the row stays untouched.<br />
    ///     (VI) Thay đổi trường khóa đồng thời là đầu vào không hợp lệ trả 400 validation problem, không phải 409: validation
    ///     chạy trước kiểm tra khóa và row không đổi.
    /// </summary>
    [Fact]
    public async Task Put_Should_Return_400_Validation_Problem_Before_The_Lock_Check_When_The_Input_Is_Invalid()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "debt-lock-validation");
        var accountId = await caller.Api.CreateAccountAsync("Debt lock account");
        var row = LinkedRow(caller.UserId, accountId, LinkShapes[0]);
        await SeedAsync(fixture, row);
        var fields = FrontendFields(await ReadJsonAsync(caller.Api.GetAsync($"{TransactionRoute}/{row.Id}")));
        fields["spentAmount"] = "-1";
        var before = await SnapshotAsync(fixture, "transactions", row.Id);

        // Act
        using var response = await PutFormAsync(caller.Http, row.Id, fields);

        // Assert
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, content);
        response.Content.Headers.ContentType?.MediaType.Should().Be(ProblemMediaType, content);
        using var problem = JsonDocument.Parse(content);
        problem.RootElement.GetProperty("errors").TryGetProperty("SpentAmount", out var messages).Should().BeTrue(content);
        messages.GetArrayLength().Should().BeGreaterThan(0);
        (await SnapshotAsync(fixture, "transactions", row.Id)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A route id that differs from the body id answers 400 on a linked transaction, before the lock check, and
    ///     leaves the row untouched.<br />
    ///     (VI) Id route khác id trong body trả 400 với giao dịch đang gắn nợ, trước kiểm tra khóa, và giữ nguyên row.
    /// </summary>
    [Fact]
    public async Task Put_Should_Return_400_When_The_Route_Id_Differs_From_The_Body_Id()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "debt-lock-id-mismatch");
        var accountId = await caller.Api.CreateAccountAsync("Debt lock account");
        var row = LinkedRow(caller.UserId, accountId, LinkShapes[0]);
        await SeedAsync(fixture, row);
        var fields = FrontendFields(await ReadJsonAsync(caller.Api.GetAsync($"{TransactionRoute}/{row.Id}")));
        fields["id"] = Guid.NewGuid().ToString();
        fields["spentAmount"] = AddOneCent(fields["spentAmount"]);
        var before = await SnapshotAsync(fixture, "transactions", row.Id);

        // Act
        using var response = await PutFormAsync(caller.Http, row.Id, fields);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await SnapshotAsync(fixture, "transactions", row.Id)).Should().Be(before);
    }

    // ------------------------------------------------------------------ transactions: owner and token

    /// <summary>
    ///     (EN) Another owner's DELETE answers 404 and PUT answers a failure other than 409, for a linked and an ordinary
    ///     transaction alike; neither reveals the lock and neither changes the row, xmin included.<br />
    ///     (VI) DELETE của owner khác trả 404 và PUT trả lỗi khác 409, với cả giao dịch đang gắn nợ lẫn giao dịch thường;
    ///     cả hai không lộ khóa và không đổi row, kể cả xmin.
    /// </summary>
    [Fact]
    public async Task Put_And_Delete_Should_Fail_And_Leave_The_Row_Untouched_When_The_Caller_Is_Another_Owner()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var owner = await LoginAsync(fixture, "debt-lock-owner");
        using var foreign = await LoginAsync(fixture, "debt-lock-foreign");
        foreign.UserId.Should().NotBe(owner.UserId);
        var accountId = await owner.Api.CreateAccountAsync("Debt lock account");
        var linked = LinkedRow(owner.UserId, accountId, LinkShapes[0]);
        var ordinary = OrdinaryRow(owner.UserId, accountId);
        await SeedAsync(fixture, linked, ordinary);

        foreach (var (name, row) in new[] { ("linked", linked), ("ordinary", ordinary) })
        {
            var fields = FrontendFields(await ReadJsonAsync(owner.Api.GetAsync($"{TransactionRoute}/{row.Id}")));
            fields["description"] = "Edited by another owner";
            var before = await SnapshotAsync(fixture, "transactions", row.Id);

            // Act
            using var delete = await foreign.Api.DeleteAsync($"{TransactionRoute}/{row.Id}");
            using var put = await PutFormAsync(foreign.Http, row.Id, fields);

            // Assert
            delete.StatusCode.Should().Be(HttpStatusCode.NotFound, $"{name} DELETE: {await delete.Content.ReadAsStringAsync()}");
            var putContent = await put.Content.ReadAsStringAsync();
            ((int)put.StatusCode).Should().BeGreaterThanOrEqualTo(400, $"{name} PUT: {putContent}");
            put.StatusCode.Should().NotBe(HttpStatusCode.Conflict, $"{name} PUT must not reveal the lock: {putContent}");
            (await SnapshotAsync(fixture, "transactions", row.Id)).Should().Be(before, name);
        }
    }

    /// <summary>
    ///     (EN) PUT and DELETE straight at the host without any token never succeed on a linked or an ordinary
    ///     transaction and change nothing; the same routes answer an authenticated owner.<br />
    ///     (VI) PUT và DELETE gọi thẳng vào host không có token không bao giờ thành công với giao dịch đang gắn nợ hay giao
    ///     dịch thường và không đổi gì; cùng các route đó vẫn trả lời cho owner đã xác thực.
    /// </summary>
    [Fact]
    public async Task Put_And_Delete_Should_Not_Succeed_And_Leave_The_Row_Untouched_When_No_Token_Is_Sent()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var owner = await LoginAsync(fixture, "debt-lock-anonymous");
        using var anonymous = NewClient(fixture);
        var accountId = await owner.Api.CreateAccountAsync("Debt lock account");
        var linked = LinkedRow(owner.UserId, accountId, LinkShapes[0]);
        var ordinary = OrdinaryRow(owner.UserId, accountId);
        await SeedAsync(fixture, linked, ordinary);
        using (var control = await owner.Api.DeleteAsync($"{TransactionRoute}/{linked.Id}"))
            await AssertErrorAsync(control, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtLinkedTransactionLocked,
                LinkShapes[0].Message, "authenticated control");
        (await ReadJsonAsync(owner.Api.GetAsync($"{TransactionRoute}/{ordinary.Id}"))).GetProperty("id").GetGuid()
            .Should().Be(ordinary.Id);

        foreach (var (name, row) in new[] { ("linked", linked), ("ordinary", ordinary) })
        {
            var fields = FrontendFields(await ReadJsonAsync(owner.Api.GetAsync($"{TransactionRoute}/{row.Id}")));
            fields["description"] = "Edited without a token";
            var before = await SnapshotAsync(fixture, "transactions", row.Id);

            // Act + Assert
            await AssertDoesNotSucceedAsync(() => PutFormAsync(anonymous, row.Id, fields), $"{name} PUT without a token");
            await AssertDoesNotSucceedAsync(() => anonymous.DeleteAsync($"{TransactionRoute}/{row.Id}"),
                $"{name} DELETE without a token");
            (await SnapshotAsync(fixture, "transactions", row.Id)).Should().Be(before, name);
        }
    }

    // ------------------------------------------------------------------ transactions: ordinary rows

    /// <summary>
    ///     (EN) An ordinary transaction keeps its behaviour: a description edit, then an edit of every field that is locked
    ///     on a linked row, then the soft delete all answer 200 in sequence and land in the database.<br />
    ///     (VI) Giao dịch thường giữ hành vi cũ: sửa mô tả, rồi sửa mọi trường bị khóa ở giao dịch đang gắn nợ, rồi xóa mềm
    ///     đều trả 200 theo thứ tự và được ghi vào database.
    /// </summary>
    [Fact]
    public async Task Put_Put_And_Delete_Should_Succeed_In_Sequence_When_The_Transaction_Is_Not_Linked()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "debt-lock-ordinary");
        var accountId = await caller.Api.CreateAccountAsync("Ordinary account");
        var otherAccountId = await caller.Api.CreateAccountAsync("Other ordinary account");
        using var created = await caller.Api.PostFormAsync(TransactionRoute, TransactionForm(accountId, fixture.Today));
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var id = await BackendFinanceClient.IdOf(created);

        // Act
        var firstFields = FrontendFields(await ReadJsonAsync(caller.Api.GetAsync($"{TransactionRoute}/{id}")));
        firstFields["description"] = "First edit";
        using var firstPut = await PutFormAsync(caller.Http, id, firstFields);
        var firstContent = await firstPut.Content.ReadAsStringAsync();
        var afterFirst = await ReadLockedColumnsAsync(fixture, id);
        var afterFirstDescription = await ScalarAsync<string>(fixture, "SELECT description FROM transactions WHERE id = @id", id);

        var secondFields = FrontendFields(await ReadJsonAsync(caller.Api.GetAsync($"{TransactionRoute}/{id}")));
        secondFields["description"] = "Second edit";
        secondFields["spentAmount"] = "99.5";
        secondFields["revenueAmount"] = "5";
        secondFields["accountId"] = otherAccountId.ToString();
        secondFields["transactionDate"] = fixture.Today.AddDays(1).ToString("O", CultureInfo.InvariantCulture);
        using var secondPut = await PutFormAsync(caller.Http, id, secondFields);
        var secondContent = await secondPut.Content.ReadAsStringAsync();
        var afterSecond = await ReadLockedColumnsAsync(fixture, id);
        var afterSecondDescription = await ScalarAsync<string>(fixture, "SELECT description FROM transactions WHERE id = @id", id);

        using var delete = await caller.Api.DeleteAsync($"{TransactionRoute}/{id}");
        var deleteContent = await delete.Content.ReadAsStringAsync();

        // Assert
        firstPut.StatusCode.Should().Be(HttpStatusCode.OK, firstContent);
        afterFirstDescription.Should().Be("First edit");
        afterFirst["account_id"].Should().Be(accountId);
        afterFirst["user_id"].Should().Be(caller.UserId, "the form carries the owner it read");
        secondPut.StatusCode.Should().Be(HttpStatusCode.OK, secondContent);
        afterSecondDescription.Should().Be("Second edit");
        afterSecond["account_id"].Should().Be(otherAccountId);
        afterSecond["spent_amount"].Should().Be(99.5m);
        afterSecond["revenue_amount"].Should().Be(5m);
        afterSecond["transaction_date"].Should().Be(fixture.Today.AddDays(1));
        delete.StatusCode.Should().Be(HttpStatusCode.OK, deleteContent);
        (await ScalarAsync<bool>(fixture, "SELECT is_deleted IS NOT NULL FROM transactions WHERE id = @id", id))
            .Should().BeTrue("the delete of an ordinary transaction is the soft delete");
        (await ScalarAsync<string>(fixture, "SELECT description FROM transactions WHERE id = @id", id))
            .Should().Be("Second edit");
    }

    /// <summary>
    ///     (EN) Two writers of an ordinary transaction that both read the same row version never both commit: the writer
    ///     queued first commits with 200 and the other answers 409 with the concurrency code and message, for a PUT
    ///     followed by a DELETE and for a DELETE followed by a PUT, and the lost write leaves no trace.<br />
    ///     (VI) Hai bên ghi cùng một giao dịch thường đã đọc cùng phiên bản row không bao giờ cùng commit: bên xếp hàng
    ///     trước commit với 200 và bên kia trả 409 với mã và thông báo đồng thời, cho PUT rồi DELETE và cho DELETE rồi PUT,
    ///     và lần ghi thua không để lại dấu vết.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_Writers_Should_Commit_The_First_And_Return_409_To_The_Second_When_The_Transaction_Is_Not_Linked(
        bool deleteFirst)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var token = await fixture.LoginTokenAsync("debt-lock-race");
        using var firstCaller = Connect(fixture, token);
        using var secondCaller = Connect(fixture, token);
        var accountId = await firstCaller.Api.CreateAccountAsync("Race account");
        using var created = await firstCaller.Api.PostFormAsync(TransactionRoute, TransactionForm(accountId, fixture.Today));
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var id = await BackendFinanceClient.IdOf(created);
        var putFields = FrontendFields(await ReadJsonAsync(firstCaller.Api.GetAsync($"{TransactionRoute}/{id}")));
        // The first queued writer decides the row; the losing write must leave no trace.
        var expectedDeleted = deleteFirst;
        var expectedDescription = deleteFirst ? putFields["description"] : "Written by the PUT";
        putFields["description"] = "Written by the PUT";
        await using var barrier = await RowBarrier.HoldAsync(fixture, id);
        Task<HttpResponseMessage>? first = null;
        Task<HttpResponseMessage>? second = null;
        HttpResponseMessage[] responses;

        // Act
        try
        {
            first = deleteFirst
                ? firstCaller.Api.DeleteAsync($"{TransactionRoute}/{id}")
                : PutFormAsync(firstCaller.Http, id, putFields);
            var firstWaiters = await WaitForWaitersAsync(fixture,
                waiters => waiters.Count == 1 && waiters[0].Blockers.Contains(barrier.ProcessId), first);
            var firstProcess = firstWaiters.Single().ProcessId;
            second = deleteFirst
                ? PutFormAsync(secondCaller.Http, id, putFields)
                : secondCaller.Api.DeleteAsync($"{TransactionRoute}/{id}");
            // The second writer queues behind the first writer's tuple lock, not merely later in time.
            await WaitForWaitersAsync(fixture,
                waiters => waiters.Count == 2 &&
                           waiters.Any(waiter => waiter.ProcessId != firstProcess && waiter.Blockers.Contains(firstProcess)),
                first, second);
            await barrier.ReleaseAsync();
            responses = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch
        {
            await barrier.ReleaseAsync();
            await DrainAsync(first, second);
            throw;
        }

        // Assert
        try
        {
            responses[0].StatusCode.Should().Be(HttpStatusCode.OK, await responses[0].Content.ReadAsStringAsync());
            await AssertErrorAsync(responses[1], HttpStatusCode.Conflict, CoreFinanceErrorCodes.ConcurrencyConflict,
                CoreFinanceMessages.TransactionChanged, "the second writer");
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        var description = await ScalarAsync<string>(fixture, "SELECT description FROM transactions WHERE id = @id", id);
        var deleted = await ScalarAsync<bool>(fixture, "SELECT is_deleted IS NOT NULL FROM transactions WHERE id = @id", id);
        deleted.Should().Be(expectedDeleted, "the committed writer's delete state must survive the losing write");
        description.Should().Be(expectedDescription, "the committed writer's description must survive the losing write");
    }

    // ------------------------------------------------------------------ expected transactions

    /// <summary>
    ///     (EN) All six operations on a period that belongs to a debt answer 409 over HTTP with the debt installment
    ///     message (the PUT through the existing state conflict code) and leave the period, its xmin and the transactions
    ///     untouched.<br />
    ///     (VI) Cả sáu thao tác trên kỳ thuộc khoản nợ trả 409 qua HTTP với thông báo kỳ nợ (PUT qua mã xung đột trạng thái
    ///     sẵn có) và giữ nguyên kỳ, xmin của kỳ và các giao dịch.
    /// </summary>
    [Fact]
    public async Task Debt_Period_Should_Reject_All_Six_Operations_With_409_And_Stay_Untouched()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "debt-lock-period-operations");
        var accountId = await caller.Api.CreateAccountAsync("Debt period account");
        var period = DebtPeriod(caller.UserId, accountId, fixture.Today);
        await SeedPeriodsAsync(fixture, period);
        var actualId = await CreateActualAsync(caller, accountId, fixture.Today);
        var periodBefore = await SnapshotAsync(fixture, "expected_transactions", period.Id);
        var actualBefore = await SnapshotAsync(fixture, "transactions", actualId);
        var operations = new (string Name, Func<Task<HttpResponseMessage>> Send, string Code)[]
        {
            ("PUT", () => caller.Api.PutExpectedAsync(period.Id,
                new Dictionary<string, string> { ["Description"] = "Forbidden edit" }), CoreFinanceErrorCodes.StateConflict),
            ("DELETE", () => caller.Api.DeleteAsync($"{ExpectedRoute}/{period.Id}"),
                CoreFinanceErrorCodes.DebtInstallmentLocked),
            ("record-payment", () => caller.Api.RecordPaymentAsync(period.Id), CoreFinanceErrorCodes.DebtInstallmentLocked),
            ("confirm", () => caller.Api.ConfirmExpectedAsync(period.Id, actualId),
                CoreFinanceErrorCodes.DebtInstallmentLocked),
            ("cancel", () => caller.Api.CancelExpectedAsync(period.Id, "Forbidden cancellation"),
                CoreFinanceErrorCodes.DebtInstallmentLocked),
            ("adjust", () => caller.Api.AdjustExpectedAsync(period.Id, 900m, "Forbidden adjustment"),
                CoreFinanceErrorCodes.DebtInstallmentLocked)
        };

        foreach (var (name, send, code) in operations)
        {
            // Act
            using var response = await send();

            // Assert
            await AssertErrorAsync(response, HttpStatusCode.Conflict, code,
                CoreFinanceMessages.DebtInstallmentManagedByDebt, name);
        }

        (await SnapshotAsync(fixture, "expected_transactions", period.Id)).Should().Be(periodBefore);
        (await SnapshotAsync(fixture, "transactions", actualId)).Should().Be(actualBefore);
        (await fixture.ReadAsync(db => db.Transactions.IgnoreQueryFilters().CountAsync())).Should().Be(1,
            "record-payment must not create an actual for a debt period");
    }

    /// <summary>
    ///     (EN) The same operation on a period without a debt is not blocked by the guard: cancelling it answers 200 and
    ///     stores the Cancelled status.<br />
    ///     (VI) Cùng thao tác trên kỳ không có khoản nợ không bị guard chặn: hủy kỳ trả 200 và lưu trạng thái đã hủy.
    /// </summary>
    [Fact]
    public async Task Period_Without_A_Debt_Should_Not_Be_Blocked_By_The_Guard()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "debt-lock-period-ordinary");
        var accountId = await caller.Api.CreateAccountAsync("Ordinary period account");
        var id = await caller.Api.CreateExpectedAsync(fixture.Today, 100m, accountId: accountId);

        // Act
        using var response = await caller.Api.CancelExpectedAsync(id, "No longer required");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await fixture.ReadAsync(db => db.ExpectedTransactions.AsNoTracking().Where(period => period.Id == id)
                .Select(period => period.Status).SingleAsync()))
            .Should().Be(ExpectedTransactionStatus.Cancelled);
    }

    /// <summary>
    ///     (EN) Confirming a period with an actual transaction that holds a debt link answers 409 with the linked
    ///     transaction code and message and changes neither row, while the same period still confirms with an ordinary
    ///     actual.<br />
    ///     (VI) Xác nhận kỳ bằng giao dịch thực đang giữ liên kết nợ trả 409 với mã và thông báo giao dịch đang gắn nợ và không
    ///     đổi row nào, trong khi chính kỳ đó vẫn xác nhận được bằng giao dịch thực thường.
    /// </summary>
    [Fact]
    public async Task Confirm_Should_Return_409_And_Change_Nothing_When_The_Actual_Transaction_Is_Debt_Linked()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "debt-lock-confirm");
        var accountId = await caller.Api.CreateAccountAsync("Confirm account");
        var periodId = await caller.Api.CreateExpectedAsync(fixture.Today, 100m, accountId: accountId);
        var linked = LinkedRow(caller.UserId, accountId, LinkShapes[0]);
        var ordinary = OrdinaryRow(caller.UserId, accountId);
        await SeedAsync(fixture, linked, ordinary);
        var periodBefore = await SnapshotAsync(fixture, "expected_transactions", periodId);
        var linkedBefore = await SnapshotAsync(fixture, "transactions", linked.Id);

        // Act
        using var rejected = await caller.Api.ConfirmExpectedAsync(periodId, linked.Id);

        // Assert
        await AssertErrorAsync(rejected, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtLinkedTransaction,
            CoreFinanceMessages.DebtLinkedTransactionCannotConfirm, "debt-linked actual");
        (await SnapshotAsync(fixture, "expected_transactions", periodId)).Should().Be(periodBefore);
        (await SnapshotAsync(fixture, "transactions", linked.Id)).Should().Be(linkedBefore);

        using var accepted = await caller.Api.ConfirmExpectedAsync(periodId, ordinary.Id);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        (await fixture.ReadAsync(db => db.ExpectedTransactions.AsNoTracking().Where(period => period.Id == periodId)
                .Select(period => new { period.Status, period.ActualTransactionId }).SingleAsync()))
            .Should().BeEquivalentTo(new { Status = ExpectedTransactionStatus.Confirmed, ActualTransactionId = (Guid?)ordinary.Id });
    }

    // ------------------------------------------------------------------ generation worker and template delete

    /// <summary>
    ///     (EN) The recurring generation worker and the template delete leave a debt period without a template untouched,
    ///     down to xmin, while the worker still generates the periods of an ordinary template of the same owner and the
    ///     delete still tombstones that template.<br />
    ///     (VI) Worker sinh định kỳ và thao tác xóa mẫu giữ nguyên kỳ nợ không có mẫu, tới cả xmin, trong khi worker vẫn sinh
    ///     các kỳ của mẫu thường cùng owner và thao tác xóa vẫn đánh dấu xóa mẫu đó.
    /// </summary>
    [Fact]
    public async Task Generation_Worker_And_Template_Delete_Should_Not_Touch_A_Debt_Period_Without_A_Template()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var owner = Guid.NewGuid();
        var template = Template(owner, fixture.Today.AddDays(-2));
        var debtPeriod = DebtPeriod(owner, null, fixture.Today);
        await fixture.WithOwnerAsync(owner, async services =>
        {
            var database = services.GetRequiredService<CoreFinanceDbContext>();
            database.RecurringTransactionTemplates.Add(template);
            await database.SaveChangesAsync();
        });
        await SeedPeriodsAsync(fixture, debtPeriod);
        var before = await SnapshotAsync(fixture, "expected_transactions", debtPeriod.Id);
        var worker = fixture.Factory.Services.GetServices<IHostedService>()
            .OfType<RecurringTransactionGenerationService>().Single();

        // Act
        await worker.RunOnceAsync(CancellationToken.None);
        var generated = await fixture.ReadAsync(db => db.ExpectedTransactions.IgnoreQueryFilters().AsNoTracking()
            .Where(period => period.RecurringTransactionTemplateId == template.Id).ToListAsync());
        var afterGeneration = await SnapshotAsync(fixture, "expected_transactions", debtPeriod.Id);
        var deleted = await fixture.WithOwnerAsync(owner, services =>
            services.GetRequiredService<IRecurringTransactionTemplateService>().DeleteTemplateAsync(template.Id));
        var afterDelete = await SnapshotAsync(fixture, "expected_transactions", debtPeriod.Id);

        // Assert
        generated.Should().NotBeEmpty("the worker ran for the ordinary template of the same owner");
        generated.Should().OnlyContain(period => period.UserId == owner && period.DebtId == null);
        afterGeneration.Should().Be(before);
        deleted.Should().BeTrue();
        (await fixture.ReadAsync(db => db.RecurringTransactionTemplates.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.Id == template.Id).Select(row => row.IsDeleted).SingleAsync()))
            .Should().NotBeNullOrEmpty("the template delete ran");
        afterDelete.Should().Be(before);
        (await fixture.ReadAsync(db => db.Transactions.IgnoreQueryFilters().CountAsync())).Should().Be(0);
    }

    // ------------------------------------------------------------------ rows

    private static Transaction OrdinaryRow(Guid owner, Guid account) => new()
    {
        Id = Guid.NewGuid(),
        UserId = owner,
        AccountId = account,
        TransactionDate = SeededDate,
        RevenueAmount = 20.25m,
        SpentAmount = 125.50m,
        Balance = 0m,
        Description = "Seeded description",
        CategoryType = CategoryType.Expense,
        CreatedAt = new DateTime(2026, 1, 1),
        UpdatedAt = new DateTime(2026, 1, 1),
        CreateBy = owner.ToString()
    };

    private static Transaction LinkedRow(Guid owner, Guid account, LinkShape shape)
    {
        var row = OrdinaryRow(owner, account);
        row.DebtId = Guid.NewGuid();
        row.DebtLinkId = Guid.NewGuid();
        row.DebtLinkKind = shape.Kind;
        row.DebtLinkPermanent = shape.Permanent;
        return row;
    }

    private static ExpectedTransaction DebtPeriod(Guid owner, Guid? account, DateTime date) => new()
    {
        Id = Guid.NewGuid(),
        UserId = owner,
        AccountId = account,
        ExpectedDate = date,
        ExpectedAmount = 850m,
        TransactionType = RecurringTransactionType.Expense,
        Status = ExpectedTransactionStatus.Pending,
        Description = "Seeded installment",
        Category = "Debt",
        GeneratedAt = new DateTime(2026, 1, 1),
        CreatedAt = new DateTime(2026, 1, 1),
        UpdatedAt = new DateTime(2026, 1, 1),
        CreateBy = owner.ToString(),
        DebtId = Guid.NewGuid(),
        DebtScheduleVersion = 1,
        DebtInstallmentNo = 1,
        PrincipalAmount = 800m,
        InterestAmount = 50m,
        OriginalPrincipalAmount = 800m,
        OriginalInterestAmount = 50m,
        DebtName = "Car loan",
        DebtCounterparty = "Bank A"
    };

    private static RecurringTransactionTemplate Template(Guid owner, DateTime start) => new()
    {
        Id = Guid.NewGuid(),
        UserId = owner,
        AccountId = null,
        Name = "Debt lock generation template",
        Description = "Original description",
        Category = "Original category",
        Notes = "Original notes",
        Amount = 100m,
        TransactionType = RecurringTransactionType.Expense,
        Frequency = RecurrenceFrequency.Daily,
        StartDate = start,
        NextExecutionDate = start,
        IsActive = true,
        AutoGenerate = true,
        DaysInAdvance = 1,
        CreatedAt = new DateTime(2026, 1, 1),
        UpdatedAt = new DateTime(2026, 1, 1),
        CreateBy = owner.ToString()
    };

    private static Task SeedAsync(Thm3PostgresFixture fixture, params Transaction[] rows) =>
        fixture.WithOwnerAsync(rows[0].UserId!.Value, async services =>
        {
            // Persist the debt state directly: no API creates a linked transaction.
            var database = services.GetRequiredService<CoreFinanceDbContext>();
            database.Transactions.AddRange(rows);
            await database.SaveChangesAsync();
        });

    private static Task SeedPeriodsAsync(Thm3PostgresFixture fixture, params ExpectedTransaction[] periods) =>
        fixture.WithOwnerAsync(periods[0].UserId!.Value, async services =>
        {
            var database = services.GetRequiredService<CoreFinanceDbContext>();
            database.ExpectedTransactions.AddRange(periods);
            await database.SaveChangesAsync();
        });

    private static Dictionary<string, string> TransactionForm(Guid accountId, DateTime date) => new()
    {
        ["AccountId"] = accountId.ToString(),
        ["TransactionDate"] = date.ToString("O", CultureInfo.InvariantCulture),
        ["RevenueAmount"] = "0", ["SpentAmount"] = "10", ["Balance"] = "0",
        ["CategoryType"] = "Expense", ["Description"] = "Ordinary description"
    };

    private static async Task<Guid> CreateActualAsync(Caller caller, Guid accountId, DateTime date)
    {
        using var response = await caller.Api.PostFormAsync(TransactionRoute, TransactionForm(accountId, date));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BackendFinanceClient.IdOf(response);
    }

    // ------------------------------------------------------------------ http

    /// <summary>
    ///     (EN) A caller with its bearer token and the plain client the multipart requests need; disposing it disposes the
    ///     client.<br />
    ///     (VI) Người gọi có bearer token và client thuần mà request multipart cần; dispose nó sẽ dispose client.
    /// </summary>
    private sealed class Caller(HttpClient http, BackendFinanceClient api) : IDisposable
    {
        public HttpClient Http { get; } = http;
        public BackendFinanceClient Api { get; } = api;
        public Guid UserId => Api.UserId;

        public void Dispose() => Api.Dispose();
    }

    private static HttpClient NewClient(Thm3PostgresFixture fixture)
    {
        var http = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        http.Timeout = TimeSpan.FromSeconds(90);
        return http;
    }

    // The fixture hands out two gateway actors per instance: take one token per actor and build extra clients from it.
    private static Caller Connect(Thm3PostgresFixture fixture, string token)
    {
        var http = NewClient(fixture);
        try
        {
            return new Caller(http, BackendFinanceClient.Authenticate(http, token));
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    private static async Task<Caller> LoginAsync(Thm3PostgresFixture fixture, string prefix) =>
        Connect(fixture, await fixture.LoginTokenAsync(prefix));

    private static async Task<JsonElement> ReadJsonAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, content);
        using var document = JsonDocument.Parse(content);
        return document.RootElement.Clone();
    }

    /// <summary>
    ///     (EN) Turns the JSON of a read-by-id response into form fields the way the frontend does: each value is sent back
    ///     as it was read, and values that are falsy in JavaScript (null, false, 0, empty string) are not sent at all.<br />
    ///     (VI) Biến JSON của phản hồi đọc theo id thành field form giống frontend: mỗi giá trị được gửi lại đúng như đã đọc,
    ///     và giá trị falsy trong JavaScript (null, false, 0, chuỗi rỗng) hoàn toàn không được gửi.
    /// </summary>
    private static Dictionary<string, string> FrontendFields(JsonElement row)
    {
        Dictionary<string, string> fields = [];
        foreach (var property in row.EnumerateObject())
        {
            var value = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString() is { Length: > 0 } text ? text : null,
                JsonValueKind.Number => property.Value.GetDouble() == 0 ? null : property.Value.GetRawText(),
                JsonValueKind.True => "true",
                _ => null
            };
            if (value != null) fields[property.Name] = value;
        }

        return fields;
    }

    private static async Task<HttpResponseMessage> PutFormAsync(HttpClient http, Guid id,
        IDictionary<string, string> fields)
    {
        using var content = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
        {
            var part = new StringContent(value);
            // A browser FormData part carries no content type of its own.
            part.Headers.ContentType = null;
            content.Add(part, name);
        }

        return await http.PutAsync($"{TransactionRoute}/{id}", content);
    }

    private static string AddOneCent(string amount) =>
        (decimal.Parse(amount, CultureInfo.InvariantCulture) + 0.01m).ToString(CultureInfo.InvariantCulture);

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code,
        string message, string because)
    {
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, $"{because}: {content}");
        using var json = JsonDocument.Parse(content);
        json.RootElement.GetProperty("code").GetString().Should().Be(code, because);
        json.RootElement.GetProperty("message").GetString().Should().Be(message, because);
    }

    // The host may answer with a failure status or surface the failed owner resolution as an exception; a success, a
    // redirect or a missing route would each prove nothing, so they are rejected too.
    private static async Task AssertDoesNotSucceedAsync(Func<Task<HttpResponseMessage>> send, string label)
    {
        HttpResponseMessage response;
        try
        {
            response = await send();
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        using (response)
        {
            var content = await response.Content.ReadAsStringAsync();
            ((int)response.StatusCode).Should().BeGreaterThanOrEqualTo(400, $"{label}: {content}");
            new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed, HttpStatusCode.Conflict }
                .Should().NotContain(response.StatusCode, $"{label}: {content}");
        }
    }

    // ------------------------------------------------------------------ database

    private static async Task<T> ScalarAsync<T>(Thm3PostgresFixture fixture, string sql, Guid id)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    // The whole row as JSON plus its xmin: any write, even one that stores the same values, changes the result.
    private static async Task<string?> SnapshotAsync(Thm3PostgresFixture fixture, string table, Guid id)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            $"SELECT to_jsonb(row_state)::text || ':' || row_state.xmin::text FROM {table} AS row_state WHERE id = @id",
            connection);
        command.Parameters.AddWithValue("id", id);
        return (string?)await command.ExecuteScalarAsync();
    }

    private static async Task<Dictionary<string, object?>> ReadLockedColumnsAsync(Thm3PostgresFixture fixture, Guid id)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT account_id, user_id, revenue_amount, spent_amount, transaction_date, " +
            "transaction_date::text AS transaction_date_text, is_deleted, debt_id, debt_link_id, debt_link_kind, " +
            "debt_creation_ref, debt_link_permanent FROM transactions WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the row exists");
        return Enumerable.Range(0, reader.FieldCount)
            .ToDictionary(reader.GetName, index => reader.IsDBNull(index) ? null : reader.GetValue(index));
    }

    // ------------------------------------------------------------------ concurrency barrier

    private sealed record LockWaiter(int ProcessId, int[] Blockers);

    // A second writer queues on the account's advisory lock before it can reach the row.
    private static async Task<List<LockWaiter>> WaitForWaitersAsync(Thm3PostgresFixture fixture,
        Func<List<LockWaiter>, bool> ready, params Task[] requests)
    {
        await using var observer = await fixture.OpenConnectionAsync();
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(20))
        {
            var waiters = new List<LockWaiter>();
            await using (var command = new NpgsqlCommand("""
                SELECT pid, pg_blocking_pids(pid)
                FROM pg_stat_activity
                WHERE datname = current_database() AND pid <> pg_backend_pid()
                  AND state = 'active' AND wait_event_type = 'Lock'
                  AND (query ILIKE '%UPDATE transactions%' OR query ILIKE '%UPDATE "transactions"%'
                       OR query ILIKE '%pg_advisory_xact_lock%')
                """, observer))
            {
                command.CommandTimeout = 5;
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    waiters.Add(new LockWaiter(reader.GetInt32(0), reader.GetFieldValue<int[]>(1)));
            }

            if (ready(waiters)) return waiters;
            if (requests.Any(request => request.IsCompleted))
                throw new InvalidOperationException("A request completed before reaching the relational write barrier.");
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        throw new TimeoutException("The expected PostgreSQL lock waiters did not reach the deterministic barrier.");
    }

    private static async Task DrainAsync(params Task<HttpResponseMessage>?[] requests)
    {
        foreach (var request in requests)
        {
            if (request == null) continue;
            try
            {
                (await request.WaitAsync(TimeSpan.FromSeconds(30))).Dispose();
            }
            catch
            {
                // Preserve the barrier or assertion failure after giving the real request a chance to unwind.
            }
        }
    }

    /// <summary>
    ///     (EN) Holds the row lock of one transaction from a separate connection, so writers that read the row still reach
    ///     their UPDATE and queue there with the version they read.<br />
    ///     (VI) Giữ khóa row của một giao dịch từ một connection riêng, để các bên ghi đã đọc row vẫn tới được UPDATE và xếp
    ///     hàng ở đó với phiên bản đã đọc.
    /// </summary>
    private sealed class RowBarrier(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        private bool _released;
        public int ProcessId => connection.ProcessID;

        public static async Task<RowBarrier> HoldAsync(Thm3PostgresFixture fixture, Guid id)
        {
            var connection = await fixture.OpenConnectionAsync();
            NpgsqlTransaction? transaction = null;
            try
            {
                transaction = await connection.BeginTransactionAsync();
                await using var command = new NpgsqlCommand("SELECT id FROM transactions WHERE id = @id FOR UPDATE",
                    connection, transaction);
                command.Parameters.AddWithValue("id", id);
                (await command.ExecuteScalarAsync()).Should().NotBeNull("the barrier must hold an existing row");
                return new RowBarrier(connection, transaction);
            }
            catch
            {
                if (transaction != null) await transaction.DisposeAsync();
                await connection.DisposeAsync();
                throw;
            }
        }

        public async Task ReleaseAsync()
        {
            if (_released) return;
            await transaction.RollbackAsync();
            _released = true;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await ReleaseAsync();
            }
            finally
            {
                await transaction.DisposeAsync();
                await connection.DisposeAsync();
            }
        }
    }
}
