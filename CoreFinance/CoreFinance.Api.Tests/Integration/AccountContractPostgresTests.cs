using System.Diagnostics;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Tests.Shared.Helpers;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the Account contract: sign-in and owner checks on the account and transaction
///     endpoints, viewing and replacing `InitialBalance` and `InitDate` with PUT, and the account lock a PUT and a DELETE
///     take.
///     The business calendar of the API is fixed on 2026-05-10 (UTC+7).<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho contract Account: bắt đăng nhập và kiểm owner trên endpoint account và
///     giao dịch, xem và thay `InitialBalance`, `InitDate` bằng PUT, và khóa account mà PUT, DELETE lấy. Lịch nghiệp vụ của API
///     được cố định ở ngày 2026-05-10 (UTC+7).
/// </summary>
[Trait("Category", "Characterization")]
public sealed class AccountContractPostgresTests
{
    private const string AccountRoute = "/api/Account";
    private const string TransactionRoute = "/api/Transaction";
    private const string Today = "2026-05-10";
    private const string Tomorrow = "2026-05-11";
    private const string StoredInitDate = "2026-05-01";

    // 17:30 UTC on 2026-05-09 is already 2026-05-10 in UTC+7, so a rule that reads the UTC date is told apart.
    private static readonly DateTimeOffset BusinessNow = new(2026, 5, 9, 17, 30, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------ sign-in

    /// <summary>
    ///     (EN) Every account and transaction operation without a token answers 401 and writes nothing.<br />
    ///     (VI) Mọi thao tác account và giao dịch không có token trả 401 và không ghi gì.
    /// </summary>
    [Fact]
    public async Task Account_And_Transaction_Operations_Should_Return_401_Without_Sign_In()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-anonymous");
        var accountId = await CreateAccountAsync(api, AccountForm(code: "anonymous_target"));
        var transactionId = await CreateTransactionAsync(api, accountId, "Anonymous target");
        var before = await SnapshotAsync(fixture);
        using var anonymous = NewClient(fixture);

        foreach (var (name, send) in Operations(anonymous, accountId, "anonymous_target", transactionId))
        {
            // Act
            var reply = await ReplyAsync(send());

            // Assert
            AssertError(reply, HttpStatusCode.Unauthorized, "unauthorized", name);
        }

        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A validly signed token without a usable owner claim answers 403 on every account and transaction operation
    ///     and writes nothing.<br />
    ///     (VI) Token ký hợp lệ nhưng không có claim owner dùng được trả 403 ở mọi thao tác account và giao dịch và không
    ///     ghi gì.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Account_And_Transaction_Operations_Should_Return_403_When_The_Owner_Claim_Is_Unusable(
        string? ownerClaim)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-malformed");
        var accountId = await CreateAccountAsync(api, AccountForm(code: "malformed_target"));
        var transactionId = await CreateTransactionAsync(api, accountId, "Malformed target");
        var before = await SnapshotAsync(fixture);
        using var malformed = NewClient(fixture);
        malformed.DefaultRequestHeaders.Authorization = ExternalBackend.Bearer(SignOwnerToken(ownerClaim));

        foreach (var (name, send) in Operations(malformed, accountId, "malformed_target", transactionId))
        {
            // Act
            var reply = await ReplyAsync(send());

            // Assert
            AssertError(reply, HttpStatusCode.Forbidden, "forbidden", name);
        }

        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    // ------------------------------------------------------------------ owner

    /// <summary>
    ///     (EN) PUT, DELETE and GET by id of another owner's account answer the same 404 {code,message} as a missing one,
    ///     also when the PUT sends an `InitDate` later than the stored one of that account, and write nothing.<br />
    ///     (VI) PUT, DELETE và GET theo id của account người khác trả cùng 404 {code,message} như account không tồn tại,
    ///     kể cả khi PUT gửi `InitDate` muộn hơn giá trị đang lưu của account đó, và không ghi gì.
    /// </summary>
    [Fact]
    public async Task Account_Of_Another_Owner_Should_Answer_The_Same_404_As_A_Missing_One()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var owner = await fixture.LoginAsync("account-owner-a");
        using var other = await fixture.LoginAsync("account-owner-b");
        var foreignId = await CreateAccountAsync(other, AccountForm(name: "Foreign account"));
        var missingId = Guid.NewGuid();
        var before = await SnapshotAsync(fixture);
        var bodies = new Dictionary<string, List<string>>();

        foreach (var (target, id) in new[] { ("foreign", foreignId), ("missing", missingId) })
        {
            // Act
            var replies = new[]
            {
                ("put earlier date", await PutAsync(owner, id, UpdateForm(id, initDate: "2026-04-01"))),
                ("put later date", await PutAsync(owner, id, UpdateForm(id, initDate: "2026-05-05"))),
                ("delete", await ReplyAsync(owner.DeleteAsync($"{AccountRoute}/{id}"))),
                ("get", await ReplyAsync(owner.GetAsync($"{AccountRoute}/{id}")))
            };

            // Assert
            foreach (var (verb, reply) in replies)
            {
                AssertNotFound(reply, $"{verb} {target}");
                bodies.TryAdd(verb, []);
                bodies[verb].Add(reply.Raw);
            }
        }

        foreach (var (verb, replies) in bodies)
            replies.Distinct().Should().ContainSingle($"{verb} must not tell a foreign account from a missing one");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) The owner deletes their own account; afterwards PUT, DELETE and GET by id answer 404 and write nothing.<br />
    ///     (VI) Owner xóa được account của mình; sau đó PUT, DELETE và GET theo id trả 404 và không ghi gì.
    /// </summary>
    [Fact]
    public async Task Deleted_Account_Should_Answer_404_On_Put_Delete_And_Get()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-delete");
        var id = await CreateAccountAsync(api, AccountForm());

        // Act
        var deleted = await ReplyAsync(api.DeleteAsync($"{AccountRoute}/{id}"));

        // Assert
        deleted.Status.Should().Be(HttpStatusCode.OK, deleted.Raw);
        (await ReadAccountAsync(fixture, id)).IsDeleted.Should().NotBeNull("the delete is a soft delete");
        var before = await SnapshotAsync(fixture);
        AssertNotFound(await PutAsync(api, id, UpdateForm(id)), "put");
        AssertNotFound(await ReplyAsync(api.DeleteAsync($"{AccountRoute}/{id}")), "delete");
        AssertNotFound(await ReplyAsync(api.GetAsync($"{AccountRoute}/{id}")), "get");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) GET transaction by id answers 404 {code,message} for another owner's transaction and for a missing one,
    ///     and 200 for the owner's.<br />
    ///     (VI) GET giao dịch theo id trả 404 {code,message} cho giao dịch của người khác và không tồn tại, và 200 cho của
    ///     mình.
    /// </summary>
    [Fact]
    public async Task Transaction_GetById_Should_Answer_404_For_Foreign_And_Missing_Transactions()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var owner = await fixture.LoginAsync("account-tx-a");
        using var other = await fixture.LoginAsync("account-tx-b");
        var accountId = await CreateAccountAsync(owner, AccountForm(name: "Own account"));
        var foreignAccountId = await CreateAccountAsync(other, AccountForm(name: "Foreign account"));
        var own = await CreateTransactionAsync(owner, accountId, "Own row");
        var foreign = await CreateTransactionAsync(other, foreignAccountId, "Foreign row");

        // Act
        var ownReply = await ReplyAsync(owner.GetAsync($"{TransactionRoute}/{own}"));
        var foreignReply = await ReplyAsync(owner.GetAsync($"{TransactionRoute}/{foreign}"));
        var missingReply = await ReplyAsync(owner.GetAsync($"{TransactionRoute}/{Guid.NewGuid()}"));

        // Assert
        ownReply.Status.Should().Be(HttpStatusCode.OK, ownReply.Raw);
        ownReply.Json.GetProperty("id").GetGuid().Should().Be(own);
        AssertNotFound(foreignReply, "foreign transaction");
        AssertNotFound(missingReply, "missing transaction");
        foreignReply.Raw.Should().Be(missingReply.Raw, "a foreign transaction must not be told from a missing one");
    }

    /// <summary>
    ///     (EN) Account by code, account selections and both filter endpoints return the caller's rows only.<br />
    ///     (VI) Account theo code, danh sách chọn account và hai endpoint filter chỉ trả row của người gọi.
    /// </summary>
    [Fact]
    public async Task Read_Paths_Should_Not_Return_The_Data_Of_Another_Owner()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var owner = await fixture.LoginAsync("account-read-a");
        using var other = await fixture.LoginAsync("account-read-b");
        var accountId = await CreateAccountAsync(owner, AccountForm(name: "Own account", code: "own_code"));
        var foreignAccountId = await CreateAccountAsync(other,
            AccountForm(name: "Foreign account", code: "foreign_code"));
        var own = await CreateTransactionAsync(owner, accountId, "Own row");
        await CreateTransactionAsync(other, foreignAccountId, "Foreign secret row");
        // code/{code} finds active accounts only, and no API path activates one.
        await fixture.ExecuteSqlAsync("UPDATE accounts SET is_active = TRUE");

        // Act
        var ownByCode = await ReplyAsync(owner.GetAsync($"{AccountRoute}/code/own_code"));
        var foreignByCode = await ReplyAsync(owner.GetAsync($"{AccountRoute}/code/foreign_code"));
        var selections = await ReplyAsync(owner.GetAsync($"{AccountRoute}/selections"));
        var accounts = await ReplyAsync(owner.PostJsonAsync($"{AccountRoute}/filter", new { }));
        var accountSearch = await ReplyAsync(owner.PostJsonAsync($"{AccountRoute}/filter",
            new { searchValue = "Foreign account" }));
        var transactions = await ReplyAsync(owner.PostJsonAsync($"{TransactionRoute}/filter", new { }));
        var transactionSearch = await ReplyAsync(owner.PostJsonAsync($"{TransactionRoute}/filter",
            new { searchValue = "Foreign secret row" }));
        var foreignControl = await ReplyAsync(other.PostJsonAsync($"{TransactionRoute}/filter",
            new { searchValue = "Foreign secret row" }));

        // Assert
        ownByCode.Status.Should().Be(HttpStatusCode.OK, ownByCode.Raw);
        ownByCode.Json.GetProperty("id").GetGuid().Should().Be(accountId);
        foreignByCode.Status.Should().Be(HttpStatusCode.NotFound, foreignByCode.Raw);
        selections.Status.Should().Be(HttpStatusCode.OK, selections.Raw);
        selections.Json.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).Should().Equal(accountId);
        Ids(accounts).Should().Equal(accountId);
        Ids(accountSearch).Should().BeEmpty();
        Ids(transactions).Should().Equal(own);
        Ids(transactionSearch).Should().BeEmpty();
        Ids(foreignControl).Should().ContainSingle("the search value must match its row for the empty result to count");
    }

    // ------------------------------------------------------------------ create

    /// <summary>
    ///     (EN) An account created without `InitDate`, with an empty one or with 0001-01-01 starts today in UTC+7.<br />
    ///     (VI) Account tạo không gửi `InitDate`, gửi rỗng hoặc gửi 0001-01-01 bắt đầu từ hôm nay theo UTC+7.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0001-01-01")]
    public async Task Post_Should_Use_Today_In_UtcPlus7_When_InitDate_Is_Not_Given(string? initDate)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-create-default");

        // Act
        var reply = await ReplyAsync(api.PostFormAsync(AccountRoute, AccountForm(initDate: initDate)));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        reply.Json.GetProperty("initDate").GetString().Should().Be(Today);
        (await ReadAccountAsync(fixture, reply.Id)).InitDate.Should().Be(Date(Today));
    }

    /// <summary>
    ///     (EN) A past day and today are stored as sent, together with a negative `InitialBalance`; the owner comes from the
    ///     token, not from the form.<br />
    ///     (VI) Ngày quá khứ và hôm nay được lưu đúng như gửi, kèm `InitialBalance` âm; owner lấy từ token, không lấy từ
    ///     form.
    /// </summary>
    [Theory]
    [InlineData("2019-02-28")]
    [InlineData(Today)]
    public async Task Post_Should_Store_The_Sent_InitDate_When_It_Is_Not_After_Today(string initDate)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-create-dated");
        var form = AccountForm(initDate: initDate, initialBalance: "-100");
        form["UserId"] = Guid.NewGuid().ToString();

        // Act
        var reply = await ReplyAsync(api.PostFormAsync(AccountRoute, form));

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        var stored = await ReadAccountAsync(fixture, reply.Id);
        stored.InitDate.Should().Be(Date(initDate));
        stored.InitialBalance.Should().Be(-100m);
        stored.UserId.Should().Be(api.UserId);
    }

    /// <summary>
    ///     (EN) Creating an account with an `InitDate` after today answers 400 keyed by InitDate and inserts nothing.<br />
    ///     (VI) Tạo account với `InitDate` sau hôm nay trả 400 theo field InitDate và không thêm row.
    /// </summary>
    [Fact]
    public async Task Post_Should_Return_400_When_InitDate_Is_After_Today()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-create-future");

        // Act
        var reply = await ReplyAsync(api.PostFormAsync(AccountRoute, AccountForm(initDate: Tomorrow)));

        // Assert
        AssertFieldError(reply, "InitDate", "tomorrow");
        (await fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters().CountAsync())).Should().Be(0);
    }

    // ------------------------------------------------------------------ update

    /// <summary>
    ///     (EN) Renaming with the full payload keeps `InitialBalance`, `InitDate`, `Code`, `No`,
    ///     `LastSyncTransactionId`, the card fields, `CurrentBalance` and the owner, even when the form names another user.
    ///     PUT, GET and filter return `initDate` as yyyy-MM-dd.<br />
    ///     (VI) Đổi tên với payload đủ field giữ nguyên `InitialBalance`, `InitDate`, `Code`, `No`,
    ///     `LastSyncTransactionId`, hai field thẻ, `CurrentBalance` và owner, kể cả khi form nêu user khác. PUT, GET và
    ///     filter trả `initDate` dạng yyyy-MM-dd.
    /// </summary>
    [Fact]
    public async Task Put_With_The_Full_Payload_Should_Rename_And_Keep_Every_Other_Value()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-put-full");
        var lastSync = Guid.NewGuid();
        var id = await CreateFilledAccountAsync(fixture, api, lastSync);
        var form = FullUpdateForm(id, lastSync);
        form["UserId"] = Guid.NewGuid().ToString();

        // Act
        var reply = await PutAsync(api, id, form);

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        var stored = await ReadAccountAsync(fixture, id);
        stored.Name.Should().Be("Renamed account");
        stored.InitialBalance.Should().Be(1000000m);
        stored.InitDate.Should().Be(Date(StoredInitDate));
        stored.Code.Should().Be("filled_account");
        stored.No.Should().Be(2.5);
        stored.LastSyncTransactionId.Should().Be(lastSync);
        stored.CardNumber.Should().Be("4111");
        stored.AvailableLimit.Should().Be(700m);
        stored.CurrentBalance.Should().Be(900m);
        stored.UserId.Should().Be(api.UserId);

        var read = await ReplyAsync(api.GetAsync($"{AccountRoute}/{id}"));
        var page = await ReplyAsync(api.PostJsonAsync($"{AccountRoute}/filter", new { }));
        read.Status.Should().Be(HttpStatusCode.OK, read.Raw);
        page.Status.Should().Be(HttpStatusCode.OK, page.Raw);
        foreach (var (name, view) in new[]
                 {
                     ("put", reply.Json), ("get", read.Json), ("filter", page.Json.GetProperty("data")[0])
                 })
        {
            view.GetProperty("initDate").GetString().Should().Be(StoredInitDate, name);
            view.GetProperty("initialBalance").GetDecimal().Should().Be(1000000m, name);
            view.GetProperty("currentBalance").GetDecimal().Should().Be(900m, name);
        }
    }

    /// <summary>
    ///     (EN) Card number, limit, code, No and last synced transaction are cleared whether the PUT sends them empty or
    ///     leaves them out.<br />
    ///     (VI) Số thẻ, hạn mức, code, No và giao dịch đồng bộ cuối bị xóa dù PUT gửi rỗng hay không gửi.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Put_Should_Clear_Optional_Fields_That_Are_Empty_Or_Omitted(string? sent)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-put-clear");
        var id = await CreateFilledAccountAsync(fixture, api, Guid.NewGuid());
        var form = UpdateForm(id);
        if (sent is not null)
            foreach (var field in new[] { "CardNumber", "AvailableLimit", "Code", "No", "LastSyncTransactionId" })
                form[field] = sent;

        // Act
        var reply = await PutAsync(api, id, form);

        // Assert
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        var stored = await ReadAccountAsync(fixture, id);
        stored.CardNumber.Should().BeNull();
        stored.AvailableLimit.Should().BeNull();
        stored.Code.Should().BeNull();
        stored.No.Should().BeNull();
        stored.LastSyncTransactionId.Should().BeNull();
        stored.InitialBalance.Should().Be(1000000m);
        stored.InitDate.Should().Be(Date(StoredInitDate));
    }

    /// <summary>
    ///     (EN) A PUT without `InitialBalance` or without `InitDate`, empty or omitted, answers 400 keyed by that field
    ///     and keeps the row.<br />
    ///     (VI) PUT thiếu `InitialBalance` hoặc `InitDate`, rỗng hoặc không gửi, trả 400 theo field đó và giữ nguyên row.
    /// </summary>
    [Theory]
    [InlineData("InitialBalance", null)]
    [InlineData("InitialBalance", "")]
    [InlineData("InitDate", null)]
    [InlineData("InitDate", "")]
    public async Task Put_Should_Return_400_When_InitialBalance_Or_InitDate_Is_Missing(string field, string? sent)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-put-missing");
        var id = await CreateAccountAsync(api, AccountForm(initDate: StoredInitDate));
        var form = UpdateForm(id);
        if (sent is null) form.Remove(field);
        else form[field] = sent;
        var before = await SnapshotAsync(fixture);

        // Act
        var reply = await PutAsync(api, id, form);

        // Assert
        AssertFieldError(reply, field, $"{field}='{sent}'");
        (await SnapshotAsync(fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) `InitDate` only moves earlier: a later day and 0001-01-01 answer 400 keyed by InitDate, the stored day is
    ///     accepted, and an earlier day is saved, after which a transaction of that older day is accepted.<br />
    ///     (VI) `InitDate` chỉ lùi sớm hơn: ngày muộn hơn và 0001-01-01 trả 400 theo field InitDate, gửi lại ngày đang lưu
    ///     thì nhận, ngày sớm hơn được lưu và sau đó ghi được giao dịch của ngày cũ hơn đó.
    /// </summary>
    [Fact]
    public async Task Put_Should_Only_Move_InitDate_Earlier()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-put-date");
        var id = await CreateAccountAsync(api, AccountForm(initDate: StoredInitDate));
        var olderTransaction = TransactionForm(id, "Older row", "2026-04-15T03:00:00");
        var tooEarly = await ReplyAsync(api.PostFormAsync(TransactionRoute, olderTransaction));
        var before = await SnapshotAsync(fixture);

        // Act
        var later = await PutAsync(api, id, UpdateForm(id, initDate: "2026-05-02"));
        var minimum = await PutAsync(api, id, UpdateForm(id, initDate: "0001-01-01"));
        var afterRejections = await SnapshotAsync(fixture);
        var same = await PutAsync(api, id, UpdateForm(id, initDate: StoredInitDate));
        var sameStored = await ReadAccountAsync(fixture, id);
        var earlier = await PutAsync(api, id, UpdateForm(id, initDate: "2026-04-01", initialBalance: "-250"));
        var accepted = await ReplyAsync(api.PostFormAsync(TransactionRoute, olderTransaction));

        // Assert
        AssertError(tooEarly, HttpStatusCode.Conflict, "transaction_before_init_date", "before the move");
        AssertFieldError(later, "InitDate", "a later day");
        AssertFieldError(minimum, "InitDate", "the default date");
        afterRejections.Should().Be(before);
        same.Status.Should().Be(HttpStatusCode.OK, same.Raw);
        sameStored.InitDate.Should().Be(Date(StoredInitDate));
        sameStored.Name.Should().Be("Renamed account");
        earlier.Status.Should().Be(HttpStatusCode.OK, earlier.Raw);
        var stored = await ReadAccountAsync(fixture, id);
        stored.InitDate.Should().Be(Date("2026-04-01"));
        stored.InitialBalance.Should().Be(-250m);
        accepted.Status.Should().Be(HttpStatusCode.OK, accepted.Raw);
    }

    /// <summary>
    ///     (EN) An account without a stored `InitDate` rejects tomorrow and accepts today (UTC+7).<br />
    ///     (VI) Account chưa lưu `InitDate` từ chối ngày mai và nhận hôm nay (UTC+7).
    /// </summary>
    [Fact]
    public async Task Put_Should_Accept_Up_To_Today_When_The_Stored_InitDate_Is_Null()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-put-null");
        var id = await CreateAccountAsync(api, AccountForm(initDate: StoredInitDate));
        await fixture.ExecuteSqlAsync("UPDATE accounts SET init_date = NULL WHERE id = @id",
            new NpgsqlParameter("id", id));
        var before = await SnapshotAsync(fixture);

        // Act
        var tomorrow = await PutAsync(api, id, UpdateForm(id, initDate: Tomorrow));
        var afterRejection = await SnapshotAsync(fixture);
        var today = await PutAsync(api, id, UpdateForm(id, initDate: Today));

        // Assert
        AssertFieldError(tomorrow, "InitDate", "tomorrow");
        afterRejection.Should().Be(before);
        today.Status.Should().Be(HttpStatusCode.OK, today.Raw);
        (await ReadAccountAsync(fixture, id)).InitDate.Should().Be(Date(Today));
    }

    /// <summary>
    ///     (EN) A PUT waits for the account lock of the transaction writes; past the limit it answers 409 `account_busy`
    ///     and writes nothing, and succeeds once the lock is free.<br />
    ///     (VI) PUT chờ cùng khóa account với đường ghi giao dịch; quá giới hạn thì trả 409 `account_busy` và không ghi gì,
    ///     khóa nhả ra thì thành công.
    /// </summary>
    [Fact]
    public async Task Put_Should_Return_409_AccountBusy_While_The_Account_Lock_Is_Held()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-put-lock");
        var id = await CreateAccountAsync(api, AccountForm(initDate: StoredInitDate));
        var before = await SnapshotAsync(fixture);
        await using var holder = await fixture.OpenConnectionAsync();
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_lock(hashtextextended(@key, 0))", holder))
        {
            command.Parameters.AddWithValue("key", $"account:{api.UserId:N}:{id:N}");
            await command.ExecuteNonQueryAsync();
        }

        Reply busy;
        var watch = Stopwatch.StartNew();
        try
        {
            // Act
            busy = await PutAsync(api, id, UpdateForm(id));
            watch.Stop();
        }
        finally
        {
            // A pooled connection keeps session locks until its next use, so release them explicitly.
            await using var release = new NpgsqlCommand("SELECT pg_advisory_unlock_all()", holder);
            await release.ExecuteNonQueryAsync();
        }

        // Assert
        AssertError(busy, HttpStatusCode.Conflict, "account_busy", "put while locked");
        watch.Elapsed.Should().BeGreaterThan(TimeSpan.FromSeconds(4.5)).And.BeLessThan(TimeSpan.FromSeconds(30));
        (await SnapshotAsync(fixture)).Should().Be(before);
        var retried = await PutAsync(api, id, UpdateForm(id));
        retried.Status.Should().Be(HttpStatusCode.OK, retried.Raw);
    }

    // ------------------------------------------------------------------ delete

    /// <summary>
    ///     (EN) A DELETE waits for the account lock of the transaction writes; past the limit it answers 409 `account_busy`
    ///     and the account stays, and succeeds once the lock is free.<br />
    ///     (VI) DELETE chờ cùng khóa account với đường ghi giao dịch; quá giới hạn thì trả 409 `account_busy` và account còn
    ///     nguyên, khóa nhả ra thì xóa được.
    /// </summary>
    [Fact]
    public async Task Delete_Should_Return_409_AccountBusy_While_The_Account_Lock_Is_Held()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-delete-lock");
        var id = await CreateAccountAsync(api, AccountForm());
        var before = await SnapshotAsync(fixture);
        await using var holder = await fixture.OpenConnectionAsync();
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_lock(hashtextextended(@key, 0))", holder))
        {
            command.Parameters.AddWithValue("key", $"account:{api.UserId:N}:{id:N}");
            await command.ExecuteNonQueryAsync();
        }

        Reply busy;
        var watch = Stopwatch.StartNew();
        try
        {
            // Act
            busy = await ReplyAsync(api.DeleteAsync($"{AccountRoute}/{id}"));
            watch.Stop();
        }
        finally
        {
            // A pooled connection keeps session locks until its next use, so release them explicitly.
            await using var release = new NpgsqlCommand("SELECT pg_advisory_unlock_all()", holder);
            await release.ExecuteNonQueryAsync();
        }

        // Assert
        AssertError(busy, HttpStatusCode.Conflict, "account_busy", "delete while locked");
        watch.Elapsed.Should().BeGreaterThan(TimeSpan.FromSeconds(4.5)).And.BeLessThan(TimeSpan.FromSeconds(30));
        (await SnapshotAsync(fixture)).Should().Be(before);
        var retried = await ReplyAsync(api.DeleteAsync($"{AccountRoute}/{id}"));
        retried.Status.Should().Be(HttpStatusCode.OK, retried.Raw);
        (await ReadAccountAsync(fixture, id)).IsDeleted.Should().NotBeNull("the free lock lets the delete through");
    }

    /// <summary>
    ///     (EN) A PUT sent while a DELETE of the same account is still writing runs after it: the account stays deleted, the
    ///     PUT answers 404 and changes nothing. A row lock keeps the DELETE unfinished until the PUT is queued behind it.
    ///     <br />
    ///     (VI) PUT gửi khi DELETE cùng account còn đang ghi thì chạy sau nó: account vẫn đã xóa, PUT trả 404 và không đổi
    ///     gì. Khóa row giữ cho DELETE chưa xong tới khi PUT xếp hàng sau nó.
    /// </summary>
    [Fact]
    public async Task Put_Sent_While_A_Delete_Is_Still_Writing_Should_Return_404_And_Leave_The_Account_Deleted()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync(BusinessNow);
        using var api = await fixture.LoginAsync("account-delete-put");
        var id = await CreateAccountAsync(api, AccountForm());
        await using var blocker = await fixture.OpenConnectionAsync();
        await using var rowLock = await blocker.BeginTransactionAsync();
        await using (var select = new NpgsqlCommand("SELECT 1 FROM accounts WHERE id = @id FOR UPDATE", blocker,
                         rowLock))
        {
            select.Parameters.AddWithValue("id", id);
            await select.ExecuteNonQueryAsync();
        }

        // Act
        var delete = ReplyAsync(api.DeleteAsync($"{AccountRoute}/{id}"));
        var deleteProcessId = await WaitForBlockedByAsync(fixture, blocker.ProcessID, delete);
        var update = PutAsync(api, id, UpdateForm(id));
        await WaitForBlockedByAsync(fixture, deleteProcessId, update);
        await rowLock.RollbackAsync();
        var deleted = await delete;
        var updated = await update;

        // Assert
        deleted.Status.Should().Be(HttpStatusCode.OK, deleted.Raw);
        var stored = await ReadAccountAsync(fixture, id);
        stored.IsDeleted.Should().NotBeNull(
            $"the delete succeeded before the put ran, which answered {(int)updated.Status}");
        stored.Name.Should().Be("Contract account");
        AssertNotFound(updated, "put after delete");
    }

    // ------------------------------------------------------------------ requests

    private static Dictionary<string, string> AccountForm(string name = "Contract account",
        string? initDate = StoredInitDate, string initialBalance = "1000000", string? code = null)
    {
        var form = new Dictionary<string, string>
        {
            ["Name"] = name, ["Type"] = "Bank", ["Currency"] = "VND", ["InitialBalance"] = initialBalance
        };
        if (initDate is not null) form["InitDate"] = initDate;
        if (code is not null) form["Code"] = code;
        return form;
    }

    private static Dictionary<string, string> UpdateForm(Guid id, string initDate = StoredInitDate,
        string initialBalance = "1000000") => new()
    {
        ["Id"] = id.ToString(), ["Name"] = "Renamed account", ["Type"] = "Bank", ["Currency"] = "VND",
        ["InitialBalance"] = initialBalance, ["InitDate"] = initDate
    };

    private static Dictionary<string, string> FullUpdateForm(Guid id, Guid lastSync)
    {
        var form = UpdateForm(id);
        form["CardNumber"] = "4111";
        form["AvailableLimit"] = "700";
        form["Code"] = "filled_account";
        // Form values are parsed with the current culture of the in-process host.
        form["No"] = 2.5.ToString(CultureInfo.CurrentCulture);
        form["LastSyncTransactionId"] = lastSync.ToString();
        return form;
    }

    private static Dictionary<string, string> TransactionForm(Guid accountId, string description,
        string date = "2026-05-09T03:00:00") => new()
    {
        ["AccountId"] = accountId.ToString(), ["TransactionDate"] = date, ["RevenueAmount"] = "0",
        ["SpentAmount"] = "10", ["Balance"] = "0", ["CategoryType"] = "Expense", ["Description"] = description
    };

    private static async Task<Guid> CreateAccountAsync(BackendFinanceClient api, Dictionary<string, string> form)
    {
        var reply = await ReplyAsync(api.PostFormAsync(AccountRoute, form));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        return reply.Id;
    }

    // Every optional field holds a value; the last synced transaction and the running balance have no write path.
    private static async Task<Guid> CreateFilledAccountAsync(Thm3PostgresFixture fixture, BackendFinanceClient api,
        Guid lastSync)
    {
        var form = AccountForm(code: "filled_account");
        form["CardNumber"] = "4111";
        form["AvailableLimit"] = "700";
        form["No"] = 2.5.ToString(CultureInfo.CurrentCulture);
        var id = await CreateAccountAsync(api, form);
        await fixture.ExecuteSqlAsync(
            "UPDATE accounts SET last_sync_transaction_id = @lastSync, current_balance = 900 WHERE id = @id",
            new NpgsqlParameter("lastSync", lastSync), new NpgsqlParameter("id", id));
        return id;
    }

    // The default date is inside the InitDate of the accounts these tests create.
    private static async Task<Guid> CreateTransactionAsync(BackendFinanceClient api, Guid accountId,
        string description)
    {
        var reply = await ReplyAsync(api.PostFormAsync(TransactionRoute, TransactionForm(accountId, description)));
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Raw);
        return reply.Id;
    }

    private static Task<Reply> PutAsync(BackendFinanceClient api, Guid id, Dictionary<string, string> form) =>
        ReplyAsync(api.PutFormAsync($"{AccountRoute}/{id}", form));

    private static (string Name, Func<Task<HttpResponseMessage>> Send)[] Operations(HttpClient http, Guid accountId,
        string code, Guid transactionId)
    {
        FormUrlEncodedContent Form(Dictionary<string, string> fields) => new(fields);
        var accountUpdate = UpdateForm(accountId);
        var transactionUpdate = TransactionForm(accountId, "Hijacked");
        transactionUpdate["Id"] = transactionId.ToString();
        return
        [
            ("account post", () => http.PostAsync(AccountRoute, Form(AccountForm()))),
            ("account put", () => http.PutAsync($"{AccountRoute}/{accountId}", Form(accountUpdate))),
            ("account delete", () => http.DeleteAsync($"{AccountRoute}/{accountId}")),
            ("account get", () => http.GetAsync($"{AccountRoute}/{accountId}")),
            ("account by code", () => http.GetAsync($"{AccountRoute}/code/{code}")),
            ("account selections", () => http.GetAsync($"{AccountRoute}/selections")),
            ("account filter", () => http.PostAsJsonAsync($"{AccountRoute}/filter", new { })),
            ("transaction post",
                () => http.PostAsync(TransactionRoute, Form(TransactionForm(accountId, "Hijacked")))),
            ("transaction put",
                () => http.PutAsync($"{TransactionRoute}/{transactionId}", Form(transactionUpdate))),
            ("transaction delete", () => http.DeleteAsync($"{TransactionRoute}/{transactionId}")),
            ("transaction get", () => http.GetAsync($"{TransactionRoute}/{transactionId}")),
            ("transaction filter", () => http.PostAsJsonAsync($"{TransactionRoute}/filter", new { }))
        ];
    }

    private static HttpClient NewClient(Thm3PostgresFixture fixture) =>
        fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    private static string SignOwnerToken(string? ownerClaim)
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

    private static IEnumerable<Guid> Ids(Reply page)
    {
        page.Status.Should().Be(HttpStatusCode.OK, page.Raw);
        return page.Json.GetProperty("data").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
    }

    private static void AssertError(Reply reply, HttpStatusCode status, string code, string because)
    {
        reply.Status.Should().Be(status, $"{because}: {reply.Raw}");
        reply.Json.GetProperty("code").GetString().Should().Be(code, $"{because}: {reply.Raw}");
        reply.Json.GetProperty("message").GetString().Should().NotBeNullOrWhiteSpace(because);
    }

    private static void AssertNotFound(Reply reply, string because)
    {
        AssertError(reply, HttpStatusCode.NotFound, "resource_not_found", because);
        reply.Json.EnumerateObject().Select(property => property.Name).Should()
            .BeEquivalentTo(["code", "message"], because);
    }

    // Problem details whose only broken field is the expected one.
    private static void AssertFieldError(Reply reply, string field, string because)
    {
        reply.Status.Should().Be(HttpStatusCode.BadRequest, $"{because}: {reply.Raw}");
        reply.Json.GetProperty("errors").EnumerateObject().Select(property => property.Name).Should()
            .BeEquivalentTo([field], $"{because}: {reply.Raw}");
    }

    // ------------------------------------------------------------------ database

    private static DateOnly Date(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Task<Account> ReadAccountAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ReadAsync(database => database.Accounts.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(account => account.Id == id));

    // The session waiting on a lock the blocker holds; the request must still be running while it waits.
    private static async Task<int> WaitForBlockedByAsync(Thm3PostgresFixture fixture, int blockerProcessId,
        Task request)
    {
        await using var observer = await fixture.OpenConnectionAsync();
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(20))
        {
            await using (var command = new NpgsqlCommand("""
                SELECT pid FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                  AND @blocker = ANY(pg_blocking_pids(pid))
                LIMIT 1
                """, observer))
            {
                command.Parameters.AddWithValue("blocker", blockerProcessId);
                if (await command.ExecuteScalarAsync() is int processId) return processId;
            }

            if (request.IsCompleted)
                throw new InvalidOperationException("The request completed without waiting for the held lock.");
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        throw new TimeoutException("No request queued on the held lock.");
    }

    // Every account and transaction as JSON plus its xmin: any write, even of equal values, changes it.
    private static async Task<string> SnapshotAsync(Thm3PostgresFixture fixture)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("""
            SELECT string_agg(entry, '|' ORDER BY entry) FROM (
                SELECT to_jsonb(a)::text || ':' || a.xmin::text AS entry FROM accounts a
                UNION ALL SELECT to_jsonb(t)::text || ':' || t.xmin::text FROM transactions t
            ) AS rows
            """, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
