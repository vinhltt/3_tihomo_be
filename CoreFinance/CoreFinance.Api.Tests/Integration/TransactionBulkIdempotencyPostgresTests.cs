using System.Diagnostics;
using System.Net;
using System.Text.Json;
using CoreFinance.Api.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Npgsql;
using Tests.Shared.Helpers;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the Idempotency-Key of the bulk create: a resent batch answers the ids of
///     the
///     first send and writes nothing, a key used for something else answers 409, a failed batch leaves no record, and
///     concurrent sends never create a batch twice or answer 500.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho Idempotency-Key của tạo lô: gửi lại lô trả id của lần đầu và không
///     ghi
///     gì, key đã dùng cho nội dung khác trả 409, lô hỏng không để lại bản ghi, và các lần gửi đồng thời không bao giờ
///     tạo
///     lô hai lần hay trả 500.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class TransactionBulkIdempotencyPostgresTests(ITestOutputHelper output)
{
    private const string BulkRoute = "/api/Transaction/bulk";
    private const string KeyHeader = "Idempotency-Key";
    private const string ReusedCode = "idempotency_key_reused";
    private const string ValidDate = "2026-03-10T09:00:00";

    private const string WaitsForAccountLock =
        "locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())";

    private const string WaitsForRecordTable = "relation = 'idempotency_records'::regclass";

    // ------------------------------------------------------------------ resend

    /// <summary>
    ///     (EN) The same key and content answer the same ids in the same order and write no transaction, mark or second
    ///     record; the one record holds the owner, source Api, key, account, a SHA-256 in hex and the ids.<br />
    ///     (VI) Cùng key và nội dung trả đúng các id theo đúng thứ tự, không ghi thêm giao dịch, dấu hay bản ghi thứ
    ///     hai;
    ///     bản ghi duy nhất giữ owner, nguồn Api, key, account, SHA-256 dạng hex và các id.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_The_Same_Ids_And_Write_Nothing_More_When_The_Same_Key_Is_Sent_Again()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-resend");
        var accountId = await caller.Api.CreateAccountAsync("Resend account");
        var key = NewKey();
        object[] rows = [Row(ValidDate, "first"), Row("2026-03-09T09:00:00", "second")];
        var first = await PostAsync(caller, accountId, key, rows);
        first.Status.Should().Be(HttpStatusCode.OK, first.Raw);
        var dueAt = (await MarksAsync(fixture)).Should().ContainSingle().Subject.DueAt;

        // Act
        var again = await PostAsync(caller, accountId, key, rows);
        var third = await PostAsync(caller, accountId, key, rows);

        // Assert
        foreach (var reply in new[] { again, third })
        {
            reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
            reply.Json.EnumerateObject().Select(property => property.Name).Should().Equal("ids");
            Ids(reply).Should().Equal(Ids(first));
        }

        (await CountAsync(fixture)).Should().Be(2);
        (await MarksAsync(fixture)).Should().ContainSingle().Which.DueAt.Should().Be(dueAt);
        var record = (await RecordsAsync(fixture)).Should().ContainSingle().Subject;
        record.UserId.Should().Be(caller.Api.UserId);
        record.Source.Should().Be(IdempotencySource.Api);
        record.IdempotencyKey.Should().Be(key);
        record.AccountId.Should().Be(accountId);
        record.RequestHash.Should().MatchRegex("^[0-9a-fA-F]{64}$");
        record.TransactionIds.Should().Equal(Ids(first));
    }

    /// <summary>
    ///     (EN) After InitDate moved past the rows, the resend still answers the stored ids, while the same rows
    ///     without a
    ///     key or with a new key are refused as too early, and other content with the used key answers reused.<br />
    ///     (VI) Sau khi InitDate vượt qua các dòng, gửi lại vẫn trả id đã lưu, còn cùng các dòng đó không có key hoặc
    ///     với
    ///     key mới thì bị từ chối vì quá sớm, và nội dung khác với key đã dùng trả lỗi key đã dùng.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_The_Stored_Ids_When_InitDate_Has_Moved_Past_The_Rows()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-init-date");
        var accountId = await caller.Api.CreateAccountAsync("Moved init date account");
        var key = NewKey();
        var first = await PostAsync(caller, accountId, key, Row(ValidDate));
        first.Status.Should().Be(HttpStatusCode.OK, first.Raw);
        await SetInitDateAsync(fixture, accountId, new DateOnly(2026, 6, 1));

        // Act
        var again = await PostAsync(caller, accountId, key, Row(ValidDate));
        var withoutKey = await PostAsync(caller, accountId, null, Row(ValidDate));
        var newKey = await PostAsync(caller, accountId, NewKey(), Row(ValidDate));
        var otherContent = await PostAsync(caller, accountId, key, Row(ValidDate, spent: 11m));

        // Assert
        again.Status.Should().Be(HttpStatusCode.OK, again.Raw);
        Ids(again).Should().Equal(Ids(first));
        foreach (var refused in new[] { withoutKey, newKey })
        {
            refused.Status.Should().Be(HttpStatusCode.Conflict, refused.Raw);
            refused.Json.GetProperty("code").GetString().Should().Be("transaction_before_init_date");
        }

        AssertReused(otherContent);
        (await CountAsync(fixture)).Should().Be(1);
        (await RecordsAsync(fixture)).Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) After one created transaction was edited and another deleted, the resend answers the stored ids, keeps
    ///     the
    ///     edit and the deletion and creates nothing.<br />
    ///     (VI) Sau khi một giao dịch đã tạo bị sửa và một giao dịch bị xóa, gửi lại trả id đã lưu, giữ nguyên phần
    ///     sửa, phần
    ///     xóa và không tạo gì.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_The_Stored_Ids_When_Created_Transactions_Were_Edited_Or_Deleted()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-edited");
        var accountId = await caller.Api.CreateAccountAsync("Edited account");
        var key = NewKey();
        object[] rows = [Row(ValidDate, "to edit"), Row(ValidDate, "to delete")];
        var first = await PostAsync(caller, accountId, key, rows);
        first.Status.Should().Be(HttpStatusCode.OK, first.Raw);
        var ids = Ids(first);
        await fixture.ExecuteSqlAsync(
            "UPDATE transactions SET description = 'edited', spent_amount = 99 WHERE id = @id",
            new NpgsqlParameter("id", ids[0]));
        using (var deleted = await caller.Api.DeleteAsync($"/api/Transaction/{ids[1]}"))
            deleted.IsSuccessStatusCode.Should().BeTrue();

        // Act
        var again = await PostAsync(caller, accountId, key, rows);

        // Assert
        again.Status.Should().Be(HttpStatusCode.OK, again.Raw);
        Ids(again).Should().Equal(ids);
        var stored = await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Select(row => new { row.Id, row.Description, Deleted = row.IsDeleted != null })
            .ToListAsync());
        stored.Should().BeEquivalentTo(new[]
        {
            new { Id = ids[0], Description = (string?)"edited", Deleted = false },
            new { Id = ids[1], Description = (string?)"to delete", Deleted = true }
        });
    }

    /// <summary>
    ///     (EN) Changing only values the server ignores or reads the same way is the same content: userId, no, balance,
    ///     unknown names, an empty or explicit account of a row, explicit null or default values, the order and the
    ///     casing
    ///     of names.<br />
    ///     (VI) Chỉ đổi giá trị mà server bỏ qua hoặc đọc như cũ thì vẫn cùng nội dung: userId, no, balance, tên lạ,
    ///     account
    ///     của dòng rỗng hoặc ghi rõ, giá trị null hay mặc định ghi rõ, thứ tự và hoa thường của tên.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_The_Same_Ids_When_Only_Ignored_Or_Equivalent_Values_Change()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-ignored");
        var accountId = await caller.Api.CreateAccountAsync("Ignored values account");
        var key = NewKey();
        var first = await PostAsync(caller, accountId, key, Row(ValidDate));
        first.Status.Should().Be(HttpStatusCode.OK, first.Raw);
        var variants = new (string Name, Dictionary<string, object?> Row)[]
        {
            ("userId", With(Row(ValidDate), "userId", Guid.NewGuid())),
            ("unreadable userId", With(Row(ValidDate), "userId", "not a guid")),
            ("no", With(Row(ValidDate), "no", 999)),
            ("unreadable no", With(Row(ValidDate), "no", "not a number")),
            ("balance", With(Row(ValidDate), "balance", 123456)),
            ("unknown name", With(Row(ValidDate), "unknown", new { nested = true })),
            ("empty row account", With(Row(ValidDate), "accountId", Guid.Empty)),
            ("batch account on the row", With(Row(ValidDate), "accountId", accountId)),
            ("explicit null", With(Row(ValidDate), "note", null)),
            ("explicit default", With(Row(ValidDate), "syncSms", false)),
            ("trailing zeros of an amount", With(Row(ValidDate), "spentAmount", 10.00m)),
            ("names reordered and in PascalCase", new Dictionary<string, object?>
            {
                ["Description"] = "bulk row", ["CategoryType"] = "Expense", ["RevenueAmount"] = 0m,
                ["SpentAmount"] = 10m, ["TransactionDate"] = ValidDate
            })
        };

        foreach (var (name, row) in variants)
        {
            // Act
            var reply = await PostAsync(caller, accountId, key, row);

            // Assert
            reply.Status.Should().Be(HttpStatusCode.OK, $"{name}: {reply.Raw}");
            Ids(reply).Should().Equal(Ids(first), name);
        }

        (await CountAsync(fixture)).Should().Be(1);
        (await RecordsAsync(fixture)).Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) A date counts by its stored value: Z, no offset and the same instant with an offset are the same
    ///     content,
    ///     whichever was sent first, while the same clock time at another offset is other content.<br />
    ///     (VI) Ngày được tính theo giá trị được lưu: Z, không offset và cùng thời điểm với offset là cùng nội dung,
    ///     bất kể
    ///     dạng nào gửi trước, còn cùng giờ đồng hồ ở offset khác là nội dung khác.
    /// </summary>
    [Theory]
    [InlineData("2026-10-02T00:00:00Z")]
    [InlineData("2026-10-02T00:00:00")]
    [InlineData("2026-10-02T07:00:00+07:00")]
    public async Task Bulk_Should_Treat_Date_Forms_Of_One_Stored_Value_As_The_Same_Content(string firstForm)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-dates");
        var accountId = await caller.Api.CreateAccountAsync("Date form account");
        var key = NewKey();
        var first = await PostAsync(caller, accountId, key, Row(firstForm));
        first.Status.Should().Be(HttpStatusCode.OK, first.Raw);

        foreach (var form in new[]
                 {
                     "2026-10-02T00:00:00Z", "2026-10-02T00:00:00", "2026-10-02T00:00:00.000",
                     "2026-10-02T00:00:00+00:00", "2026-10-02T07:00:00+07:00", "2026-10-01T19:00:00-05:00"
                 })
        {
            // Act
            var reply = await PostAsync(caller, accountId, key, Row(form));

            // Assert
            reply.Status.Should().Be(HttpStatusCode.OK, $"{form}: {reply.Raw}");
            Ids(reply).Should().Equal(Ids(first), form);
        }

        AssertReused(await PostAsync(caller, accountId, key, Row("2026-10-02T00:00:00+07:00")));
        (await CountAsync(fixture)).Should().Be(1);
    }

    // ------------------------------------------------------------------ reused key

    /// <summary>
    ///     (EN) A used key with any other content, another account or a value that cannot be read answers 409
    ///     idempotency_key_reused and writes nothing, also when the new rows would fail their own checks.<br />
    ///     (VI) Key đã dùng với nội dung khác, account khác hoặc giá trị không đọc được trả 409 idempotency_key_reused
    ///     và
    ///     không ghi gì, kể cả khi các dòng mới không qua được kiểm dữ liệu.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_409_And_Write_Nothing_When_A_Used_Key_Carries_Something_Else()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-reused");
        var accountId = await caller.Api.CreateAccountAsync("Reused account");
        var otherId = await caller.Api.CreateAccountAsync("Other reused account");
        var key = NewKey();
        var one = Row(ValidDate, "one");
        var two = Row(ValidDate, "two");
        var first = await PostAsync(caller, accountId, key, one, two);
        first.Status.Should().Be(HttpStatusCode.OK, first.Raw);
        var variants = new (string Name, Guid AccountId, object?[] Rows)[]
        {
            ("amount", accountId, [With(Row(ValidDate, "one"), "spentAmount", 11), two]),
            ("description", accountId, [Row(ValidDate, "ONE"), two]),
            ("date", accountId, [Row("2026-03-10T09:00:01", "one"), two]),
            ("optional field added", accountId, [With(Row(ValidDate, "one"), "note", "added"), two]),
            ("row order", accountId, [two, one]),
            ("row added", accountId, [one, two, Row(ValidDate, "three")]),
            ("row removed", accountId, [one]),
            ("row of another account", accountId, [With(Row(ValidDate, "one"), "accountId", otherId), two]),
            ("invalid row", accountId, [With(Row(ValidDate, "one"), "spentAmount", -1), two]),
            ("null row", accountId, [null, two]),
            ("other account", otherId, [one, two]),
            // The unreadable value leaves its field empty, so the rows read the same as the first time.
            ("unreadable optional value", accountId, [With(Row(ValidDate, "one"), "note", 5), two]),
            ("unreadable flag", accountId, [With(Row(ValidDate, "one"), "syncSms", "zz"), two])
        };

        foreach (var (name, account, rows) in variants)
        {
            // Act
            var reply = await PostAsync(caller, account, key, rows);

            // Assert
            AssertReused(reply, name);
        }

        (await CountAsync(fixture)).Should().Be(2);
        (await MarksAsync(fixture)).Should().ContainSingle().Which.AccountId.Should().Be(accountId);
        (await RecordsAsync(fixture)).Should().ContainSingle().Which.TransactionIds.Should().Equal(Ids(first));
    }

    /// <summary>
    ///     (EN) A batch refused with 400 or 409 leaves no record, so the corrected batch with the same key is
    ///     created.<br />
    ///     (VI) Lô bị từ chối 400 hoặc 409 không để lại bản ghi, nên lô đã sửa gửi lại cùng key được tạo.
    /// </summary>
    [Theory]
    [InlineData("invalid row", HttpStatusCode.BadRequest)]
    [InlineData("unreadable value", HttpStatusCode.BadRequest)]
    [InlineData("unknown account", HttpStatusCode.BadRequest)]
    [InlineData("before InitDate", HttpStatusCode.Conflict)]
    [InlineData("account busy", HttpStatusCode.Conflict)]
    public async Task Bulk_Should_Create_The_Corrected_Batch_When_The_Key_Was_Sent_With_A_Refused_One(string name,
        HttpStatusCode refusal)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-corrected");
        var accountId = await caller.Api.CreateAccountAsync("Corrected account");
        await SetInitDateAsync(fixture, accountId, new DateOnly(2026, 3, 1));
        var key = NewKey();
        var target = name == "unknown account" ? Guid.NewGuid() : accountId;
        var row = name switch
        {
            "invalid row" => With(Row(ValidDate), "spentAmount", -1),
            "unreadable value" => With(Row(ValidDate), "note", 5),
            "before InitDate" => Row("2026-02-01T09:00:00"),
            _ => Row(ValidDate)
        };
        Reply refused;
        await using (var holder = await fixture.OpenConnectionAsync())
        await using (await holder.BeginTransactionAsync())
        {
            if (name == "account busy") await LockAccountAsync(holder, caller.Api.UserId, accountId);
            refused = await PostAsync(caller, target, key, row);
        }

        refused.Status.Should().Be(refusal, refused.Raw);
        (await RecordsAsync(fixture)).Should().BeEmpty();

        // Act
        var corrected = await PostAsync(caller, accountId, key, Row(ValidDate));

        // Assert
        corrected.Status.Should().Be(HttpStatusCode.OK, corrected.Raw);
        (await CountAsync(fixture)).Should().Be(1);
        (await RecordsAsync(fixture)).Should().ContainSingle().Which.TransactionIds.Should().Equal(Ids(corrected));
    }

    /// <summary>
    ///     (EN) When the database rejects the record, no row and no mark of the batch stay, and the same request
    ///     succeeds
    ///     once the record can be written.<br />
    ///     (VI) Khi database từ chối bản ghi, không dòng hay dấu nào của lô được giữ lại, và cùng yêu cầu đó thành
    ///     công khi
    ///     ghi được bản ghi.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Keep_Nothing_When_The_Record_Cannot_Be_Written()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-atomic");
        var accountId = await caller.Api.CreateAccountAsync("Atomic record account");
        var key = NewKey();
        await fixture.ExecuteSqlAsync("""
            CREATE FUNCTION reject_record() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'record rejected'; END $$;
            CREATE TRIGGER reject_record BEFORE INSERT ON idempotency_records
            FOR EACH ROW EXECUTE FUNCTION reject_record();
            """);

        // Act
        HttpStatusCode? status = null;
        try
        {
            status = (await PostAsync(caller, accountId, key, Row(ValidDate), Row(ValidDate))).Status;
        }
        catch (DbUpdateException)
        {
            // The test server hands an unhandled exception to the client instead of answering 500.
        }

        // Assert
        status.Should().NotBe(HttpStatusCode.OK).And.NotBe(HttpStatusCode.Conflict);
        (await CountAsync(fixture)).Should().Be(0);
        (await MarksAsync(fixture)).Should().BeEmpty();
        (await RecordsAsync(fixture)).Should().BeEmpty();

        await fixture.ExecuteSqlAsync("DROP TRIGGER reject_record ON idempotency_records");
        var retried = await PostAsync(caller, accountId, key, Row(ValidDate), Row(ValidDate));
        retried.Status.Should().Be(HttpStatusCode.OK, retried.Raw);
        (await CountAsync(fixture)).Should().Be(2);
    }

    // ------------------------------------------------------------------ owners

    /// <summary>
    ///     (EN) Two owners use one key independently: an owner sending the request of the other gets the account error
    ///     and
    ///     no ids, then creates and resends an own batch under that key.<br />
    ///     (VI) Hai owner dùng một key độc lập nhau: owner gửi yêu cầu của owner kia nhận lỗi account và không có id,
    ///     rồi
    ///     tạo và gửi lại lô của mình bằng chính key đó.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Keep_The_Keys_Of_Two_Owners_Apart()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var first = await LoginAsync(fixture, "key-owner");
        using var second = await LoginAsync(fixture, "key-other-owner");
        var firstAccount = await first.Api.CreateAccountAsync("First owner account");
        var secondAccount = await second.Api.CreateAccountAsync("Second owner account");
        var key = NewKey();
        var created = await PostAsync(first, firstAccount, key, Row(ValidDate));
        created.Status.Should().Be(HttpStatusCode.OK, created.Raw);

        // Act
        var copied = await PostAsync(second, firstAccount, key, Row(ValidDate));
        var own = await PostAsync(second, secondAccount, key, Row(ValidDate));
        var ownAgain = await PostAsync(second, secondAccount, key, Row(ValidDate));
        var firstAgain = await PostAsync(first, firstAccount, key, Row(ValidDate));

        // Assert
        copied.Status.Should().Be(HttpStatusCode.BadRequest, copied.Raw);
        ErrorKeys(copied).Should().Equal("accountId");
        copied.Raw.Should().NotContain(Ids(created)[0].ToString());
        own.Status.Should().Be(HttpStatusCode.OK, own.Raw);
        Ids(own).Should().NotIntersectWith(Ids(created));
        Ids(ownAgain).Should().Equal(Ids(own));
        Ids(firstAgain).Should().Equal(Ids(created));
        (await CountAsync(fixture)).Should().Be(2);
        (await RecordsAsync(fixture)).Select(record => record.UserId!.Value).Should()
            .BeEquivalentTo(new[] { first.Api.UserId, second.Api.UserId });
    }

    // ------------------------------------------------------------------ header

    /// <summary>
    ///     (EN) An empty, blank or 201 character key answers 400 on Idempotency-Key without waiting for the account
    ///     lock,
    ///     writing nothing; a wrong batch size is reported in the same answer.<br />
    ///     (VI) Key rỗng, chỉ có khoảng trắng hoặc dài 201 ký tự trả 400 ở Idempotency-Key mà không chờ khóa account,
    ///     không
    ///     ghi gì; kích thước lô sai được báo trong cùng phản hồi.
    /// </summary>
    [Theory]
    [InlineData("", 1)]
    [InlineData("   ", 1)]
    [InlineData("k", 201)]
    public async Task Bulk_Should_Answer_400_Before_The_Lock_When_The_Key_Is_Malformed(string unit, int repeat)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-malformed");
        var accountId = await caller.Api.CreateAccountAsync("Malformed key account");
        var key = string.Concat(Enumerable.Repeat(unit, repeat));
        await using var holder = await fixture.OpenConnectionAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await LockAccountAsync(holder, caller.Api.UserId, accountId);

        // Act
        var reply = await SendKeyOnServerAsync(fixture, caller, key,
            new { accountId, items = new[] { Row(ValidDate) } });
        var emptyBatch = await SendKeyOnServerAsync(fixture, caller, key,
            new { accountId, items = Array.Empty<object>() });

        // Assert
        reply.Status.Should().Be(HttpStatusCode.BadRequest, reply.Raw);
        ErrorKeys(reply).Should().Equal(KeyHeader);
        emptyBatch.Status.Should().Be(HttpStatusCode.BadRequest, emptyBatch.Raw);
        ErrorKeys(emptyBatch).Should().BeEquivalentTo("items", KeyHeader);
        (await CountAsync(fixture)).Should().Be(0);
        (await RecordsAsync(fixture)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) A key of 1 or 200 characters is stored as sent and honoured on the resend, also with the header name in
    ///     lower case.<br />
    ///     (VI) Key dài 1 hoặc 200 ký tự được lưu đúng như gửi và có hiệu lực khi gửi lại, kể cả khi tên header viết
    ///     thường.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(200)]
    public async Task Bulk_Should_Honour_A_Key_At_The_Length_Limits(int length)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-limits");
        var accountId = await caller.Api.CreateAccountAsync("Key limit account");
        var key = new string('k', length);

        // Act
        var first = await PostAsync(caller, accountId, key, Row(ValidDate));
        var again = await SendAsync(caller.Http, BulkRoute, new { accountId, items = new[] { Row(ValidDate) } }, key,
            KeyHeader.ToLowerInvariant());

        // Assert
        first.Status.Should().Be(HttpStatusCode.OK, first.Raw);
        again.Status.Should().Be(HttpStatusCode.OK, again.Raw);
        Ids(again).Should().Equal(Ids(first));
        (await RecordsAsync(fixture)).Should().ContainSingle().Which.IdempotencyKey.Should().Be(key);
    }

    /// <summary>
    ///     (EN) Without a key the same batch sent twice is created twice and no record is written.<br />
    ///     (VI) Không có key thì cùng một lô gửi hai lần được tạo hai lần và không ghi bản ghi nào.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Create_Twice_And_Write_No_Record_Without_A_Key()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-none");
        var accountId = await caller.Api.CreateAccountAsync("No key account");

        // Act
        var first = await PostAsync(caller, accountId, null, Row(ValidDate));
        var second = await PostAsync(caller, accountId, null, Row(ValidDate));

        // Assert
        first.Status.Should().Be(HttpStatusCode.OK, first.Raw);
        second.Status.Should().Be(HttpStatusCode.OK, second.Raw);
        Ids(second).Should().NotIntersectWith(Ids(first));
        (await CountAsync(fixture)).Should().Be(2);
        (await RecordsAsync(fixture)).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ concurrency

    /// <summary>
    ///     (EN) Two sends of one key and account that are both queued on the account lock create one batch and answer
    ///     the
    ///     same ids.<br />
    ///     (VI) Hai lần gửi cùng key và account cùng đang chờ khóa account chỉ tạo một lô và trả cùng id.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Create_One_Batch_When_The_Same_Key_And_Account_Arrive_Together()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-together");
        var accountId = await caller.Api.CreateAccountAsync("Together account");
        await WarmUpAsync(caller);
        var rowsBefore = await CountAsync(fixture);
        var key = NewKey();
        await using var holder = await fixture.OpenConnectionAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await LockAccountAsync(holder, caller.Api.UserId, accountId);

        // Act
        var first = PostAsync(caller, accountId, key, Row(ValidDate), Row(ValidDate));
        var second = PostAsync(caller, accountId, key, Row(ValidDate), Row(ValidDate));
        // Neither can pass the lock before both are inside the server waiting for it.
        await WaitForTwoWaitersAsync(holder, WaitsForAccountLock, first, second);
        await transaction.CommitAsync();
        var replies = await Task.WhenAll(first, second);

        // Assert
        replies.Should().OnlyContain(reply => reply.Status == HttpStatusCode.OK,
            string.Join(" | ", replies.Select(reply => reply.Raw)));
        Ids(replies[1]).Should().Equal(Ids(replies[0]));
        (await CountAsync(fixture)).Should().Be(rowsBefore + 2);
        (await RecordsAsync(fixture)).Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) Two sends of one key to two accounts that both found no record create one batch: one answers 200, the
    ///     other 409 idempotency_key_reused, and the loser keeps no row and no mark.<br />
    ///     (VI) Hai lần gửi một key vào hai account cùng chưa thấy bản ghi chỉ tạo một lô: một lần trả 200, lần kia 409
    ///     idempotency_key_reused, và bên thua không giữ lại dòng hay dấu nào.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Answer_One_200_And_One_409_When_One_Key_Arrives_For_Two_Accounts_Together()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-two-accounts");
        var accounts = new[]
        {
            await caller.Api.CreateAccountAsync("First racing account"),
            await caller.Api.CreateAccountAsync("Second racing account")
        };
        var key = NewKey();
        await using var holder = await fixture.OpenConnectionAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        // EXCLUSIVE lets the key be looked up and stops the insert of the record.
        await LockRecordTableAsync(holder);

        // Act
        var requests = accounts.Select(account => PostAsync(caller, account, key, Row(ValidDate), Row(ValidDate)))
            .ToArray();
        // Both wait to insert, so both looked the key up while no record existed: only the unique index can stop one.
        await WaitForTwoWaitersAsync(holder, WaitsForRecordTable, requests);
        await transaction.CommitAsync();
        var replies = await Task.WhenAll(requests);

        // Assert
        replies.Select(reply => reply.Status).Should()
            .BeEquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict },
                string.Join(" | ", replies.Select(reply => reply.Raw)));
        var winner = replies[0].Status == HttpStatusCode.OK ? 0 : 1;
        AssertReused(replies[1 - winner]);
        var rows = await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Select(row => new { row.Id, AccountId = row.AccountId!.Value }).ToListAsync());
        rows.Select(row => row.Id).Should().BeEquivalentTo(Ids(replies[winner]));
        rows.Should().OnlyContain(row => row.AccountId == accounts[winner]);
        (await MarksAsync(fixture)).Should().ContainSingle().Which.AccountId.Should().Be(accounts[winner]);
        (await RecordsAsync(fixture)).Should().ContainSingle().Which.AccountId.Should().Be(accounts[winner]);
    }

    /// <summary>
    ///     (EN) Two different batches queued on one account get distinct consecutive No, each batch in one run.<br />
    ///     (VI) Hai lô khác nhau cùng chờ một account nhận No liên tiếp không trùng, mỗi lô một đoạn liền nhau.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Give_Consecutive_No_When_Two_Batches_Of_One_Account_Arrive_Together()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-consecutive");
        var accountId = await caller.Api.CreateAccountAsync("Consecutive account");
        await WarmUpAsync(caller);
        await using var holder = await fixture.OpenConnectionAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await LockAccountAsync(holder, caller.Api.UserId, accountId);

        // Act
        var requests = new[] { "a", "b" }.Select(name => PostAsync(caller, accountId, NewKey(),
            Row(ValidDate, name), Row(ValidDate, name), Row(ValidDate, name))).ToArray();
        await WaitForTwoWaitersAsync(holder, WaitsForAccountLock, requests);
        await transaction.CommitAsync();
        var replies = await Task.WhenAll(requests);

        // Assert
        replies.Should().OnlyContain(reply => reply.Status == HttpStatusCode.OK,
            string.Join(" | ", replies.Select(reply => reply.Raw)));
        var numbers = await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.AccountId == accountId)
            .ToDictionaryAsync(row => row.Id, row => row.No!.Value));
        var batches = replies.Select(reply => Ids(reply).Select(id => numbers[id]).ToArray())
            .OrderBy(batch => batch[0]).ToArray();
        batches[0].Should().Equal(1d, 2d, 3d);
        batches[1].Should().Equal(4d, 5d, 6d);
    }

    // ------------------------------------------------------------------ size

    /// <summary>
    ///     (EN) 500 rows on 500 business days of an account that holds 10,000 transactions are created with a key in
    ///     under
    ///     10 seconds; the measured time is written to the test output.<br />
    ///     (VI) 500 dòng trên 500 ngày nghiệp vụ của account đang có 10.000 giao dịch được tạo kèm key trong dưới 10
    ///     giây;
    ///     thời gian đo được ghi ra test output.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Create_500_Rows_Within_10_Seconds_When_The_Account_Holds_10000_Transactions()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var caller = await LoginAsync(fixture, "key-volume");
        var accountId = await caller.Api.CreateAccountAsync("Volume account");
        // 20 transactions on each of 500 days, numbered 1 to 20.
        var seeded = await fixture.ExecuteSqlAsync("""
                INSERT INTO transactions (id, account_id, user_id, transaction_date, spent_amount, revenue_amount,
                    category_type, no, sync_misa, sync_sms, vn)
                SELECT gen_random_uuid(), @account, @owner,
                    timestamp '2025-01-01 01:00:00' + (i % 500) * interval '1 day' + (i / 500) * interval '1 minute',
                    10, 0, 1, i / 500 + 1, false, false, false
                FROM generate_series(0, 9999) AS i
                """,
            new NpgsqlParameter("account", accountId), new NpgsqlParameter("owner", caller.Api.UserId));
        seeded.Should().Be(10_000);
        await fixture.ExecuteSqlAsync("ANALYZE transactions");
        var rows = Enumerable.Range(0, 500)
            .Select(day => (object?)Row(new DateTime(2025, 1, 1, 5, 0, 0).AddDays(day).ToString("s")))
            .ToArray();

        // Act
        var watch = Stopwatch.StartNew();
        var reply = await PostAsync(caller, accountId, NewKey(), rows);
        watch.Stop();

        // Assert
        output.WriteLine($"500 rows on 10,000 transactions: {watch.ElapsedMilliseconds} ms");
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        var ids = Ids(reply);
        ids.Should().HaveCount(500);
        var numbers = await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => ids.Contains(row.Id)).Select(row => row.No!.Value).ToListAsync());
        numbers.Should().HaveCount(500).And.OnlyContain(number => number == 21d);
    }

    // ------------------------------------------------------------------ logs

    /// <summary>
    ///     (EN) A created, a resent, a reused and a raced key leave the key, the hash and the content out of every
    ///     log.<br />
    ///     (VI) Key được tạo, gửi lại, dùng lại và tranh chấp không để key, hash hay nội dung vào log nào.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Leave_Key_Hash_And_Content_Out_Of_Logs()
    {
        // Arrange
        await using var host = await LogPrivacyHost.CreateOnPostgresAsync();
        var owner = Guid.CreateVersion7();
        using var http = host.CreateClient();
        http.DefaultRequestHeaders.Authorization = TestJwt.Bearer(owner);
        Guid[] accounts = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        string connectionString;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<CoreFinanceDbContext>();
            connectionString = context.Database.GetConnectionString()!;
            context.Accounts.AddRange(accounts.Select(id => new Account
            {
                Id = id, UserId = owner, Name = "Seeded account", Type = AccountType.Bank, Currency = "VND"
            }));
            await context.SaveChangesAsync();
        }

        var key = $"key-{Guid.NewGuid():N}";
        var racedKey = $"raced-{Guid.NewGuid():N}";
        var marker = $"marker-{Guid.NewGuid():N}";
        Task<Reply> Post(Guid account, string idempotencyKey, decimal spent = 10m) => SendAsync(http, BulkRoute,
            new { accountId = account, items = new[] { Row(ValidDate, marker, spent) } }, idempotencyKey);

        // Act
        var created = await Post(accounts[0], key);
        var again = await Post(accounts[0], key);
        var reused = await Post(accounts[0], key, 11m);
        Reply[] raced;
        await using (var holder = new NpgsqlConnection(connectionString))
        {
            await holder.OpenAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await LockRecordTableAsync(holder);
            var requests = accounts.Select(account => Post(account, racedKey)).ToArray();
            await WaitForTwoWaitersAsync(holder, WaitsForRecordTable, requests);
            await transaction.CommitAsync();
            raced = await Task.WhenAll(requests);
        }

        // Assert
        created.Status.Should().Be(HttpStatusCode.OK, created.Raw);
        again.Status.Should().Be(HttpStatusCode.OK, again.Raw);
        AssertReused(reused);
        raced.Select(reply => reply.Status).Should()
            .BeEquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        await using var reading = host.Services.CreateAsyncScope();
        var hashes = await reading.ServiceProvider.GetRequiredService<CoreFinanceDbContext>().IdempotencyRecords
            .IgnoreQueryFilters().Select(record => record.RequestHash).ToListAsync();
        hashes.Should().HaveCount(2);
        host.Logs.Should().NotBeEmpty();
        host.FindLeaks([
            ("key", key), ("raced key", racedKey), ("content", marker),
            .. hashes.Select(hash => ("hash", hash))
        ]).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ gateway

    /// <summary>
    ///     (EN) Through the real gateway the body and the header reach the service: the second send answers the ids of
    ///     the
    ///     first and writes nothing, and other content with the key answers 409.<br />
    ///     (VI) Qua gateway thật, body và header tới được service: lần gửi thứ hai trả id của lần đầu và không ghi gì,
    ///     còn
    ///     nội dung khác với key đó trả 409.
    /// </summary>
    [Fact]
    public async Task Bulk_Should_Pass_Body_And_Idempotency_Key_Through_The_Gateway()
    {
        // Arrange
        var token = await ExternalBackend.LoginThroughGatewayAsync(ExternalBackend.NewUser("bulk-gateway"));
        var gateway = ExternalBackend.Client("gateway");
        using var api = BackendFinanceClient.Authenticate(gateway, token);
        using var account = await api.PostFormAsync("/api/core-finance/Account", new Dictionary<string, string>
        {
            ["Name"] = "Gateway bulk account", ["Type"] = "Bank", ["Currency"] = "VND", ["InitialBalance"] = "0",
            ["InitDate"] = BackendFinanceClient.PastInitDate
        });
        account.StatusCode.Should().Be(HttpStatusCode.OK, await account.Content.ReadAsStringAsync());
        var accountId = await BackendFinanceClient.IdOf(account);
        const string route = "/api/core-finance/Transaction/bulk";
        var key = NewKey();
        var body = new { accountId, items = new[] { Row(ValidDate, "gateway one"), Row(ValidDate, "gateway two") } };

        // Act
        var first = await SendAsync(gateway, route, body, key);
        var again = await SendAsync(gateway, route, body, key);
        var other = await SendAsync(gateway, route, new { accountId, items = new[] { Row(ValidDate) } }, key);

        // Assert
        first.Status.Should().Be(HttpStatusCode.OK, first.Raw);
        again.Status.Should().Be(HttpStatusCode.OK, again.Raw);
        Ids(again).Should().Equal(Ids(first));
        AssertReused(other);
        await using var connection =
            new NpgsqlConnection(ExternalBackend.Database("TIHOMO_TEST_DB_COREFINANCE"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT string_agg(description, ',' ORDER BY no) FROM transactions WHERE account_id = @id", connection);
        command.Parameters.AddWithValue("id", accountId);
        (await command.ExecuteScalarAsync()).Should().Be("gateway one,gateway two");
    }

    // ------------------------------------------------------------------ requests

    private sealed record Caller(HttpClient Http, BackendFinanceClient Api) : IDisposable
    {
        public void Dispose() => Api.Dispose();
    }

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

    private static string NewKey() => Guid.CreateVersion7().ToString();

    private static Dictionary<string, object?> Row(string date, string description = "bulk row", decimal spent = 10m) =>
        new()
        {
            ["transactionDate"] = date,
            ["spentAmount"] = spent,
            ["revenueAmount"] = 0m,
            ["categoryType"] = "Expense",
            ["description"] = description
        };

    private static Dictionary<string, object?> With(Dictionary<string, object?> row, string name, object? value)
    {
        row[name] = value;
        return row;
    }

    private static Task<Reply> PostAsync(Caller caller, Guid accountId, string? key, params object?[] items) =>
        SendAsync(caller.Http, BulkRoute, new { accountId, items }, key);

    private static async Task<Reply> SendAsync(HttpClient http, string route, object body, string? key,
        string keyHeader = KeyHeader)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(body) };
        if (key != null) request.Headers.TryAddWithoutValidation(keyHeader, key).Should().BeTrue();
        using var response = await http.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        JsonElement json = default;
        if (response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.Ordinal) == true)
        {
            using var document = JsonDocument.Parse(raw);
            json = document.RootElement.Clone();
        }

        return new Reply(response.StatusCode, raw, json);
    }

    // HttpClient of the test server drops a header with an empty value, so the request is built on the server side.
    private static async Task<Reply> SendKeyOnServerAsync(Thm3PostgresFixture fixture, Caller caller, string key,
        object body)
    {
        var content = JsonSerializer.SerializeToUtf8Bytes(body);
        var context = await fixture.Factory.Server.SendAsync(server =>
        {
            server.Request.Method = HttpMethod.Post.Method;
            server.Request.Scheme = "https";
            server.Request.Host = new HostString("localhost");
            server.Request.Path = BulkRoute;
            server.Request.Headers.Authorization = caller.Http.DefaultRequestHeaders.Authorization!.ToString();
            server.Request.Headers[KeyHeader] = key;
            server.Request.ContentType = "application/json";
            server.Request.ContentLength = content.Length;
            server.Request.Body = new MemoryStream(content);
        });
        using var reader = new StreamReader(context.Response.Body);
        var raw = await reader.ReadToEndAsync();
        JsonElement json = default;
        if (context.Response.ContentType?.Contains("json", StringComparison.Ordinal) == true)
        {
            using var document = JsonDocument.Parse(raw);
            json = document.RootElement.Clone();
        }

        return new Reply((HttpStatusCode)context.Response.StatusCode, raw, json);
    }

    // Loads the code of the bulk path first, so a queued request is not waiting on a cold start.
    private static async Task WarmUpAsync(Caller caller)
    {
        var accountId = await caller.Api.CreateAccountAsync("Warm up account");
        var reply = await PostAsync(caller, accountId, null, Row(ValidDate));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
    }

    // ------------------------------------------------------------------ replies

    private sealed record Reply(HttpStatusCode Status, string Raw, JsonElement Json);

    private static Guid[] Ids(Reply reply) =>
        reply.Json.GetProperty("ids").EnumerateArray().Select(id => id.GetGuid()).ToArray();

    private static string[] ErrorKeys(Reply reply) =>
        reply.Json.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToArray();

    private static void AssertReused(Reply reply, string name = "")
    {
        reply.Status.Should().Be(HttpStatusCode.Conflict, $"{name}: {reply.Raw}");
        reply.Json.EnumerateObject().Select(property => property.Name).Should()
            .BeEquivalentTo(new[] { "code", "message" }, name);
        reply.Json.GetProperty("code").GetString().Should().Be(ReusedCode, name);
        reply.Json.GetProperty("message").GetString().Should().NotBeNullOrWhiteSpace(name);
    }

    // ------------------------------------------------------------------ database

    private static Task<List<IdempotencyRecord>> RecordsAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.IdempotencyRecords.IgnoreQueryFilters().AsNoTracking().ToListAsync());

    private static Task<List<AccountBalanceState>> MarksAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters().AsNoTracking().ToListAsync());

    private static Task<int> CountAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().CountAsync());

    private static Task<int> SetInitDateAsync(Thm3PostgresFixture fixture, Guid accountId, DateOnly initDate) =>
        fixture.ExecuteSqlAsync("UPDATE accounts SET init_date = @initDate WHERE id = @id",
            new NpgsqlParameter("initDate", initDate), new NpgsqlParameter("id", accountId));

    // ------------------------------------------------------------------ locks

    // The lock every write of the account takes; it is released when the transaction of the connection ends.
    private static async Task LockAccountAsync(NpgsqlConnection holder, Guid owner, Guid accountId)
    {
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", holder);
        command.Parameters.AddWithValue("key", $"account:{owner:N}:{accountId:N}");
        await command.ExecuteNonQueryAsync();
    }

    private static async Task LockRecordTableAsync(NpgsqlConnection holder)
    {
        await using var command = new NpgsqlCommand("LOCK TABLE idempotency_records IN EXCLUSIVE MODE", holder);
        await command.ExecuteNonQueryAsync();
    }

    // Returns once two requests are queued behind a lock of the holder, so both are inside the server at the same time.
    // The wait is shorter than the five seconds after which the account lock gives up.
    private static async Task WaitForTwoWaitersAsync(NpgsqlConnection holder, string waitedLock,
        params Task<Reply>[] requests)
    {
        await using var command =
            new NpgsqlCommand($"SELECT count(*) FROM pg_locks WHERE NOT granted AND {waitedLock}", holder);
        var waited = Stopwatch.StartNew();
        while ((long)(await command.ExecuteScalarAsync())! < 2)
        {
            if (requests.FirstOrDefault(request => request.IsCompleted) is { } done)
                throw new InvalidOperationException(
                    $"A request ended before both were queued: {(await done).Status} {(await done).Raw}");
            if (waited.Elapsed > TimeSpan.FromSeconds(4))
                throw new TimeoutException("The two requests were not queued behind the lock.");
            await Task.Delay(20);
        }
    }
}
