using System.Globalization;
using System.Net;
using System.Text.Json;
using CoreFinance.Application.Interfaces;
using CoreFinance.Domain.Enums;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof that every write path leaves a recalculation mark in the same database
///     transaction as its change: the marked accounts and positions, how marks merge, the writes that leave none, and
///     the failed or refused writes.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật rằng mọi đường ghi để lại dấu tính lại trong cùng transaction cơ sở dữ
///     liệu với thay đổi: account và vị trí được đánh dấu, cách gộp dấu, các thao tác ghi không để lại dấu, và các thao
///     tác lỗi hoặc bị từ chối.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceMarkPostgresTests
{
    private const string TransactionRoute = "/api/Transaction";
    private const string AccountRoute = "/api/Account";
    private const string DebtRoute = "/internal/debt";

    // The quiet time before a marked account is due, from the write that marked it.
    private static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(10);

    private static readonly DateTime Day1 = new(2026, 3, 1, 9, 0, 0);
    private static readonly DateTime Day2 = new(2026, 3, 10, 9, 0, 0);
    private static readonly DateTime Day3 = new(2026, 3, 20, 9, 0, 0);

    // ------------------------------------------------------------------ transaction writes

    /// <summary>
    ///     (EN) A create marks its account, for its owner, from the transaction date, due ten seconds later; no other
    ///     account is marked.<br />
    ///     (VI) Tạo giao dịch đánh dấu account của nó, theo owner, từ ngày giao dịch, đến hạn sau mười giây; không account
    ///     nào khác bị đánh dấu.
    /// </summary>
    [Fact]
    public async Task Create_Should_Mark_The_Account_From_The_Transaction_Date()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-create");
        var accountId = await api.CreateAccountAsync("Created on");
        await api.CreateAccountAsync("Untouched");
        var start = DateTime.UtcNow;

        // Act
        await CreateTransactionAsync(api, accountId, Day2);

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (accountId, Day2));
    }

    /// <summary>
    ///     (EN) Record payment of a period marks the account of the actual transaction from its date.<br />
    ///     (VI) Ghi nhận thanh toán kỳ đánh dấu account của giao dịch thực từ ngày của nó.
    /// </summary>
    [Fact]
    public async Task RecordPayment_Should_Mark_The_Account_From_The_Actual_Transaction_Date()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-record");
        var accountId = await api.CreateAccountAsync("Paying account");
        var periodId = await api.CreateExpectedAsync(Day2, 100m, accountId: accountId);
        await ClearMarksAsync(fixture);
        var start = DateTime.UtcNow;

        // Act
        await OkAsync(api.RecordPaymentAsync(periodId));

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (accountId, Day2));
    }

    /// <summary>
    ///     (EN) An update of the spent amount, the revenue amount, the date or No marks the account from the earlier of
    ///     the stored and the new date.<br />
    ///     (VI) Sửa số tiền chi, số tiền thu, ngày hoặc No đánh dấu account từ ngày sớm hơn giữa ngày đang lưu và ngày mới.
    /// </summary>
    [Theory]
    [InlineData("spent", 2)]
    [InlineData("revenue", 2)]
    [InlineData("later date", 2)]
    [InlineData("earlier date", 1)]
    [InlineData("no", 2)]
    public async Task Update_Should_Mark_From_The_Earlier_Of_The_Stored_And_The_New_Date(string change, int expectedDay)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-update");
        var accountId = await api.CreateAccountAsync("Edited account");
        var id = await CreateTransactionAsync(api, accountId, Day2);
        var form = change switch
        {
            "spent" => TransactionForm(accountId, Day2, id, spent: 25m),
            "revenue" => TransactionForm(accountId, Day2, id, revenue: 5m),
            "later date" => TransactionForm(accountId, Day3, id),
            "earlier date" => TransactionForm(accountId, Day1, id),
            "no" => TransactionForm(accountId, Day2, id, no: 5),
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        await ClearMarksAsync(fixture);
        var start = DateTime.UtcNow;

        // Act
        await OkAsync(api.PutFormAsync($"{TransactionRoute}/{id}", form));

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (accountId, Day(expectedDay)));
    }

    /// <summary>
    ///     (EN) A move marks the old account from the stored date and the new account from the new date, whether the new
    ///     date is later or earlier.<br />
    ///     (VI) Chuyển account đánh dấu account cũ từ ngày đang lưu và account mới từ ngày mới, dù ngày mới muộn hơn hay
    ///     sớm hơn.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Move_Should_Mark_The_Old_Account_From_The_Old_Date_And_The_New_One_From_The_New_Date(int newDay)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-move");
        var source = await api.CreateAccountAsync("Source account");
        var target = await api.CreateAccountAsync("Target account");
        var id = await CreateTransactionAsync(api, source, Day2);
        await ClearMarksAsync(fixture);
        var start = DateTime.UtcNow;

        // Act
        await OkAsync(api.PutFormAsync($"{TransactionRoute}/{id}", TransactionForm(target, Day(newDay), id)));

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (source, Day2), (target, Day(newDay)));
    }

    /// <summary>
    ///     (EN) An amount edit of a transaction whose account is soft deleted still marks that account.<br />
    ///     (VI) Sửa số tiền của giao dịch thuộc account đã xóa mềm vẫn đánh dấu account đó.
    /// </summary>
    [Fact]
    public async Task Update_Should_Mark_A_Soft_Deleted_Account()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-deleted-account");
        var accountId = await api.CreateAccountAsync("Deleted account");
        var id = await CreateTransactionAsync(api, accountId, Day2);
        await OkAsync(api.DeleteAsync($"{AccountRoute}/{accountId}"));
        await ClearMarksAsync(fixture);
        var start = DateTime.UtcNow;

        // Act
        await OkAsync(api.PutFormAsync($"{TransactionRoute}/{id}", TransactionForm(accountId, Day2, id, spent: 25m)));

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (accountId, Day2));
    }

    /// <summary>
    ///     (EN) A soft delete marks the account from the date of the deleted transaction.<br />
    ///     (VI) Xóa mềm đánh dấu account từ ngày của giao dịch bị xóa.
    /// </summary>
    [Fact]
    public async Task Delete_Should_Mark_The_Account_From_The_Deleted_Transaction_Date()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-delete");
        var accountId = await api.CreateAccountAsync("Delete account");
        var id = await CreateTransactionAsync(api, accountId, Day2);
        await ClearMarksAsync(fixture);
        var start = DateTime.UtcNow;

        // Act
        await OkAsync(api.DeleteAsync($"{TransactionRoute}/{id}"));

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (accountId, Day2));
    }

    /// <summary>
    ///     (EN) A hard delete, which has no route and is called on the service, marks the account from the date of the
    ///     removed transaction.<br />
    ///     (VI) Xóa cứng, không có route nên gọi trên service, đánh dấu account từ ngày của giao dịch bị xóa.
    /// </summary>
    [Fact]
    public async Task DeleteHard_Should_Mark_The_Account_From_The_Removed_Transaction_Date()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-hard-delete");
        var accountId = await api.CreateAccountAsync("Hard delete account");
        var id = await CreateTransactionAsync(api, accountId, Day2);
        await ClearMarksAsync(fixture);
        var start = DateTime.UtcNow;

        // Act
        await fixture.WithOwnerAsync(api.UserId,
            services => services.GetRequiredService<ITransactionService>().DeleteHardAsync(id));

        // Assert
        (await fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().CountAsync())).Should().Be(0);
        await AssertMarksAsync(fixture, api.UserId, start, (accountId, Day2));
    }

    // ------------------------------------------------------------------ debt writes

    /// <summary>
    ///     (EN) A debt payment and a disbursement that create a transaction mark its account from its date.<br />
    ///     (VI) Thanh toán nợ và giải ngân tạo giao dịch thì đánh dấu account của nó từ ngày của nó.
    /// </summary>
    [Theory]
    [InlineData("payment")]
    [InlineData("disbursement")]
    public async Task Debt_Create_Should_Mark_The_Account_From_The_Created_Transaction_Date(string kind)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-debt-create");
        var accountId = await api.CreateAccountAsync("Debt account");
        var start = DateTime.UtcNow;

        // Act
        var reply = await OkAsync(kind == "payment"
            ? api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()), PaymentBody(accountId))
            : api.PostJsonAsync(DisbursementPath(Guid.NewGuid()), DisbursementBody(accountId)));

        // Assert
        var date = await TransactionDateAsync(fixture, reply.GetProperty("transactionId").GetGuid());
        await AssertMarksAsync(fixture, api.UserId, start, (accountId, date));
    }

    /// <summary>
    ///     (EN) Linking an existing transaction as a debt payment or disbursement marks the account of that transaction
    ///     from its date.<br />
    ///     (VI) Liên kết giao dịch có sẵn làm thanh toán hoặc giải ngân nợ đánh dấu account của giao dịch đó từ ngày của
    ///     nó.
    /// </summary>
    [Theory]
    [InlineData("payment")]
    [InlineData("disbursement")]
    public async Task Debt_Attach_Should_Mark_The_Account_Of_The_Existing_Transaction_From_Its_Date(string kind)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-debt-attach");
        var accountId = await api.CreateAccountAsync("Attach account");
        var id = kind == "payment"
            ? await CreateTransactionAsync(api, accountId, Day2, spent: 850m)
            : await CreateTransactionAsync(api, accountId, Day2, spent: 0m, revenue: 5000m);
        await ClearMarksAsync(fixture);
        var start = DateTime.UtcNow;

        // Act
        await OkAsync(kind == "payment"
            ? api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()), PaymentLink(id))
            : api.PostJsonAsync(DisbursementPath(Guid.NewGuid()), DisbursementLink(id)));

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (accountId, Day2));
    }

    /// <summary>
    ///     (EN) Deleting a debt marks the account of the disbursement it deletes, from its date, and not the account of a
    ///     payment it only unlinks.<br />
    ///     (VI) Xóa khoản nợ đánh dấu account của giải ngân bị xóa, từ ngày của nó, và không đánh dấu account của khoản
    ///     thanh toán chỉ bị gỡ liên kết.
    /// </summary>
    [Fact]
    public async Task Debt_Delete_Should_Mark_Only_The_Account_Of_The_Disbursement_It_Deletes()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-debt-delete");
        var disbursedTo = await api.CreateAccountAsync("Disbursed to");
        var paidFrom = await api.CreateAccountAsync("Paid from");
        var debtId = Guid.NewGuid();
        var disbursement = await OkAsync(api.PostJsonAsync(DisbursementPath(debtId), DisbursementBody(disbursedTo)));
        await OkAsync(api.PostJsonAsync(PaymentPath(debtId, Guid.NewGuid()), PaymentBody(paidFrom, "2026-03-01")));
        var date = await TransactionDateAsync(fixture, disbursement.GetProperty("transactionId").GetGuid());
        await ClearMarksAsync(fixture);
        var start = DateTime.UtcNow;

        // Act
        await OkAsync(api.DeleteAsync($"{DebtRoute}/{debtId}"));

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (disbursedTo, date));
    }

    // ------------------------------------------------------------------ confirm and account

    /// <summary>
    ///     (EN) Confirm marks the account of the actual transaction from its date, not the account or the date of the
    ///     period.<br />
    ///     (VI) Confirm đánh dấu account của giao dịch thực từ ngày của nó, không theo account hay ngày của kỳ.
    /// </summary>
    [Fact]
    public async Task Confirm_Should_Mark_The_Account_Of_The_Actual_Transaction_From_Its_Date()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-confirm");
        var actualAccount = await api.CreateAccountAsync("Actual account");
        var periodAccount = await api.CreateAccountAsync("Period account");
        var actualId = await CreateTransactionAsync(api, actualAccount, Day1);
        var periodId = await api.CreateExpectedAsync(Day3, 10m, accountId: periodAccount);
        await ClearMarksAsync(fixture);
        var start = DateTime.UtcNow;

        // Act
        await OkAsync(api.ConfirmExpectedAsync(periodId, actualId));

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (actualAccount, Day1));
    }

    /// <summary>
    ///     (EN) A PUT that changes InitialBalance, moves InitDate earlier or sets a first InitDate marks the account from
    ///     the first transaction.<br />
    ///     (VI) PUT đổi InitialBalance, dời InitDate sớm hơn hoặc đặt InitDate lần đầu đánh dấu account từ dòng đầu.
    /// </summary>
    [Theory]
    [InlineData("initial balance")]
    [InlineData("earlier InitDate")]
    [InlineData("first InitDate")]
    public async Task Account_Update_Should_Mark_From_The_First_Row_When_InitialBalance_Or_InitDate_Changes(string change)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-account");
        var accountId = await api.CreateAccountAsync("Replaced account");
        if (change == "first InitDate")
            await fixture.ExecuteSqlAsync("UPDATE accounts SET init_date = NULL WHERE id = @id",
                new NpgsqlParameter("id", accountId));
        var form = change switch
        {
            "initial balance" => AccountForm(accountId, initialBalance: "999999.5"),
            "earlier InitDate" => AccountForm(accountId, initDate: "1999-12-31"),
            _ => AccountForm(accountId)
        };
        var start = DateTime.UtcNow;

        // Act
        await OkAsync(api.PutFormAsync($"{AccountRoute}/{accountId}", form));

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (accountId, null));
    }

    // ------------------------------------------------------------------ merging

    /// <summary>
    ///     (EN) A second write merges into the mark of the account: the earlier position wins, a pending or failed mark
    ///     without a position stays without one, an up-to-date row takes the new position, and every merge sets Pending, a
    ///     zero failure count and a new due time.<br />
    ///     (VI) Lần ghi sau gộp vào dấu của account: vị trí sớm hơn thắng, dấu đang chờ hoặc lỗi không có vị trí thì giữ
    ///     không có vị trí, dòng đã cập nhật nhận vị trí mới, và mọi lần gộp đặt Pending, số lần lỗi 0 và hạn mới.
    /// </summary>
    [Theory]
    [InlineData(BalanceRecalculationStatus.Pending, 3, 2)]
    [InlineData(BalanceRecalculationStatus.Pending, 1, 1)]
    [InlineData(BalanceRecalculationStatus.Pending, null, null)]
    [InlineData(BalanceRecalculationStatus.Error, 3, 2)]
    [InlineData(BalanceRecalculationStatus.Error, 1, 1)]
    [InlineData(BalanceRecalculationStatus.Error, null, null)]
    [InlineData(BalanceRecalculationStatus.UpToDate, 1, 2)]
    [InlineData(BalanceRecalculationStatus.UpToDate, 3, 2)]
    [InlineData(BalanceRecalculationStatus.UpToDate, null, 2)]
    public async Task Write_Should_Merge_Into_The_Existing_Mark(BalanceRecalculationStatus status, int? storedDay,
        int? expectedDay)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-merge");
        var accountId = await api.CreateAccountAsync("Merged account");
        await SeedMarkAsync(fixture, api.UserId, accountId, status, storedDay is { } stored ? Day(stored) : null);
        var start = DateTime.UtcNow;

        // Act
        await CreateTransactionAsync(api, accountId, Day2);

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start,
            (accountId, expectedDay is { } expected ? Day(expected) : null));
    }

    /// <summary>
    ///     (EN) A change of InitialBalance replaces the position of any existing mark with "from the first row".<br />
    ///     (VI) Đổi InitialBalance thay vị trí của mọi dấu đang có bằng "từ dòng đầu".
    /// </summary>
    [Theory]
    [InlineData(BalanceRecalculationStatus.Pending)]
    [InlineData(BalanceRecalculationStatus.Error)]
    [InlineData(BalanceRecalculationStatus.UpToDate)]
    public async Task Account_Update_Should_Replace_A_Stored_Position_With_The_First_Row(
        BalanceRecalculationStatus status)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-merge-account");
        var accountId = await api.CreateAccountAsync("Merged account");
        await SeedMarkAsync(fixture, api.UserId, accountId, status, Day2);
        var start = DateTime.UtcNow;

        // Act
        await OkAsync(api.PutFormAsync($"{AccountRoute}/{accountId}", AccountForm(accountId, initialBalance: "5")));

        // Assert
        await AssertMarksAsync(fixture, api.UserId, start, (accountId, null));
    }

    /// <summary>
    ///     (EN) Writes one after another keep one mark per account at the earliest position, and a mark from the first row
    ///     stays there after a later write.<br />
    ///     (VI) Các lần ghi nối tiếp giữ mỗi account một dấu ở vị trí sớm nhất, và dấu từ dòng đầu vẫn giữ sau lần ghi
    ///     tiếp theo.
    /// </summary>
    [Fact]
    public async Task Successive_Writes_Should_Keep_One_Mark_At_The_Earliest_Position()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-successive");
        var accountId = await api.CreateAccountAsync("Successive account");
        (string Name, Func<Task> Write, DateTime? Expected)[] writes =
        [
            ("first", () => CreateTransactionAsync(api, accountId, Day2), Day2),
            ("earlier", () => CreateTransactionAsync(api, accountId, Day1), Day1),
            ("later", () => CreateTransactionAsync(api, accountId, Day3), Day1),
            ("initial balance", () => OkAsync(api.PutFormAsync($"{AccountRoute}/{accountId}",
                AccountForm(accountId, initialBalance: "5"))), null),
            ("after the first row", () => CreateTransactionAsync(api, accountId, Day1), null)
        ];

        foreach (var (name, write, expected) in writes)
        {
            var start = DateTime.UtcNow;

            // Act
            await write();

            // Assert
            await AssertMarksAsync(fixture, api.UserId, start, name, (accountId, expected));
        }
    }

    // ------------------------------------------------------------------ writes that leave no mark

    /// <summary>
    ///     (EN) Writes that change no amount, position, account, InitialBalance or InitDate leave no mark: a description
    ///     or a manual and bank balance edit, a resent No, an account rename, releasing a payment, closing a debt, a
    ///     repeated debt payment, and deleting a debt whose disbursement was only linked.<br />
    ///     (VI) Thao tác ghi không đổi số tiền, vị trí, account, InitialBalance hay InitDate không để lại dấu: sửa mô tả
    ///     hoặc số dư tạm và số dư sao kê, gửi lại No, đổi tên account, gỡ thanh toán, đóng khoản nợ, gửi lại thanh toán
    ///     nợ, và xóa khoản nợ chỉ liên kết giải ngân.
    /// </summary>
    [Fact]
    public async Task Writes_That_Change_No_Balance_Input_Should_Leave_No_Mark()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-none");
        var accountId = await api.CreateAccountAsync("Quiet account");
        var id = await CreateTransactionAsync(api, accountId, Day2);
        var storedNo = await fixture.ReadAsync(database => database.Transactions.AsNoTracking()
            .IgnoreQueryFilters().Where(row => row.Id == id).Select(row => row.No!.Value).SingleAsync());
        var balances = TransactionForm(accountId, Day2, id);
        balances["BalanceManual"] = "123";
        balances["BalanceBank"] = "456";

        var debtId = Guid.NewGuid();
        var released = Guid.NewGuid();
        var kept = Guid.NewGuid();
        await OkAsync(api.PostJsonAsync(PaymentPath(debtId, released), PaymentBody(accountId)));
        await OkAsync(api.PostJsonAsync(PaymentPath(debtId, kept), PaymentBody(accountId)));
        var linkedDebtId = Guid.NewGuid();
        var received = await CreateTransactionAsync(api, accountId, Day2, spent: 0m, revenue: 5000m);
        await OkAsync(api.PostJsonAsync(DisbursementPath(linkedDebtId), DisbursementLink(received)));
        await ClearMarksAsync(fixture);

        (string Name, Func<Task<HttpResponseMessage>> Write)[] writes =
        [
            ("description", () => api.PutFormAsync($"{TransactionRoute}/{id}",
                TransactionForm(accountId, Day2, id, description: "Edited"))),
            ("resent No", () => api.PutFormAsync($"{TransactionRoute}/{id}",
                TransactionForm(accountId, Day2, id, no: storedNo))),
            ("manual and bank balance", () => api.PutFormAsync($"{TransactionRoute}/{id}", balances)),
            ("account rename", () => api.PutFormAsync($"{AccountRoute}/{accountId}", AccountForm(accountId))),
            ("release", () => api.PostJsonAsync($"{DebtRoute}/{debtId}/payments/{released}/release", new { })),
            ("repeated payment", () => api.PostJsonAsync(PaymentPath(debtId, kept), PaymentBody(accountId))),
            ("close", () => api.PostJsonAsync($"{DebtRoute}/{debtId}/close", new { })),
            ("delete debt with a linked disbursement", () => api.DeleteAsync($"{DebtRoute}/{linkedDebtId}"))
        ];

        foreach (var (name, write) in writes)
        {
            // Act
            await OkAsync(write(), name);

            // Assert
            (await ReadMarksAsync(fixture)).Should().BeEmpty(name);
        }
    }

    // ------------------------------------------------------------------ failed and refused writes

    /// <summary>
    ///     (EN) A write that fails, either when the mark is written or when the database transaction commits, keeps
    ///     neither the change nor the mark; the same write succeeds and marks once the failure is removed.<br />
    ///     (VI) Thao tác ghi bị lỗi, khi ghi dấu hoặc khi commit transaction cơ sở dữ liệu, không giữ lại thay đổi lẫn
    ///     dấu; cùng thao tác đó thành công và có dấu khi bỏ lỗi.
    /// </summary>
    [Theory]
    [InlineData("mark")]
    [InlineData("commit")]
    public async Task Failed_Write_Should_Keep_Neither_The_Change_Nor_The_Mark(string failurePoint)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-atomic");
        var accountId = await api.CreateAccountAsync("Atomic account");
        var edited = await CreateTransactionAsync(api, accountId, Day2);
        var deleted = await CreateTransactionAsync(api, accountId, Day2);
        var attached = await CreateTransactionAsync(api, accountId, Day2, spent: 0m, revenue: 5000m);
        var confirmed = await CreateTransactionAsync(api, accountId, Day2);
        var paidPeriod = await api.CreateExpectedAsync(Day2, 100m, accountId: accountId);
        var confirmedPeriod = await api.CreateExpectedAsync(Day3, 10m, accountId: accountId);
        var debtId = Guid.NewGuid();
        await OkAsync(api.PostJsonAsync(DisbursementPath(debtId), DisbursementBody(accountId)));
        await ClearMarksAsync(fixture);

        (string Name, Func<Task<HttpResponseMessage>> Write)[] writes =
        [
            ("create", () => api.PostFormAsync(TransactionRoute, TransactionForm(accountId, Day2))),
            ("update", () => api.PutFormAsync($"{TransactionRoute}/{edited}",
                TransactionForm(accountId, Day2, edited, spent: 25m))),
            ("delete", () => api.DeleteAsync($"{TransactionRoute}/{deleted}")),
            ("record payment", () => api.RecordPaymentAsync(paidPeriod)),
            ("debt payment", () => api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()),
                PaymentBody(accountId))),
            ("attach", () => api.PostJsonAsync(DisbursementPath(Guid.NewGuid()), DisbursementLink(attached))),
            ("delete debt", () => api.DeleteAsync($"{DebtRoute}/{debtId}")),
            ("confirm", () => api.ConfirmExpectedAsync(confirmedPeriod, confirmed)),
            ("account update", () => api.PutFormAsync($"{AccountRoute}/{accountId}",
                AccountForm(accountId, initialBalance: "5")))
        ];

        foreach (var (name, write) in writes)
        {
            await fixture.ExecuteSqlAsync(FailureSql(failurePoint));
            var before = await SnapshotAsync(fixture);

            // Act
            var succeeded = await SucceedsAsync(write);

            // Assert
            succeeded.Should().BeFalse(name);
            (await SnapshotAsync(fixture)).Should().Be(before, name);

            await fixture.ExecuteSqlAsync("DROP FUNCTION mark_test_fail() CASCADE");
            await OkAsync(write(), name);
            (await ReadMarksAsync(fixture)).Should().ContainSingle(name).Which.AccountId.Should().Be(accountId, name);
            await ClearMarksAsync(fixture);
        }
    }

    /// <summary>
    ///     (EN) A write refused with 400, 404 or 409 changes nothing and leaves no mark.<br />
    ///     (VI) Thao tác ghi bị từ chối bằng 400, 404 hoặc 409 không đổi gì và không để lại dấu.
    /// </summary>
    [Fact]
    public async Task Refused_Write_Should_Leave_No_Mark()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("mark-refused-a");
        using var other = await fixture.LoginAsync("mark-refused-b");
        var accountId = await api.CreateAccountAsync("Refusing account");
        var datedId = await api.CreateAccountAsync("Dated account");
        var foreignAccountId = await other.CreateAccountAsync("Foreign account");
        var foreign = await CreateTransactionAsync(other, foreignAccountId, Day2);
        var id = await CreateTransactionAsync(api, accountId, Day2);
        var early = await api.CreateExpectedAsync(Day1, 10m, accountId: datedId);
        var periodId = await api.CreateExpectedAsync(Day2, 10m, accountId: accountId);
        await fixture.ExecuteSqlAsync("UPDATE accounts SET init_date = DATE '2026-03-05' WHERE id = @id",
            new NpgsqlParameter("id", datedId));
        var debtId = Guid.NewGuid();
        var payment = await OkAsync(api.PostJsonAsync(PaymentPath(debtId, Guid.NewGuid()), PaymentBody(accountId)));
        var linked = payment.GetProperty("transactionId").GetGuid();
        var linkedDate = await TransactionDateAsync(fixture, linked);
        await OkAsync(api.PostJsonAsync($"{DebtRoute}/{debtId}/close", new { }));
        await ClearMarksAsync(fixture);
        var missing = Guid.NewGuid();

        (string Name, HttpStatusCode Status, Func<Task<HttpResponseMessage>> Write)[] writes =
        [
            ("invalid create", HttpStatusCode.BadRequest,
                () => api.PostFormAsync(TransactionRoute, TransactionForm(accountId, Day2, spent: -1m))),
            ("create into a foreign account", HttpStatusCode.BadRequest,
                () => api.PostFormAsync(TransactionRoute, TransactionForm(foreignAccountId, Day2))),
            ("create before InitDate", HttpStatusCode.Conflict,
                () => api.PostFormAsync(TransactionRoute, TransactionForm(datedId, Day1))),
            ("move before InitDate", HttpStatusCode.Conflict,
                () => api.PutFormAsync($"{TransactionRoute}/{id}", TransactionForm(datedId, Day1, id))),
            ("update missing", HttpStatusCode.NotFound,
                () => api.PutFormAsync($"{TransactionRoute}/{missing}", TransactionForm(accountId, Day2, missing))),
            ("delete foreign", HttpStatusCode.NotFound, () => api.DeleteAsync($"{TransactionRoute}/{foreign}")),
            ("update debt-linked amount", HttpStatusCode.Conflict,
                () => api.PutFormAsync($"{TransactionRoute}/{linked}",
                    TransactionForm(accountId, linkedDate, linked, spent: 1m))),
            ("delete debt-linked", HttpStatusCode.Conflict, () => api.DeleteAsync($"{TransactionRoute}/{linked}")),
            ("delete permanently locked debt", HttpStatusCode.Conflict,
                () => api.DeleteAsync($"{DebtRoute}/{debtId}")),
            ("later InitDate", HttpStatusCode.BadRequest,
                () => api.PutFormAsync($"{AccountRoute}/{accountId}",
                    AccountForm(accountId, initialBalance: "5", initDate: "2000-01-02"))),
            ("record payment before InitDate", HttpStatusCode.Conflict, () => api.RecordPaymentAsync(early)),
            ("confirm with a missing actual", HttpStatusCode.NotFound,
                () => api.ConfirmExpectedAsync(periodId, missing)),
            ("confirm with a debt-linked actual", HttpStatusCode.Conflict,
                () => api.ConfirmExpectedAsync(periodId, linked)),
            ("attach with another amount", HttpStatusCode.BadRequest,
                () => api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()), PaymentLink(id))),
            ("debt payment from a foreign account", HttpStatusCode.NotFound,
                () => api.PostJsonAsync(PaymentPath(Guid.NewGuid(), Guid.NewGuid()), PaymentBody(foreignAccountId)))
        ];

        foreach (var (name, status, write) in writes)
        {
            var before = await SnapshotAsync(fixture);

            // Act
            using var response = await write();

            // Assert
            response.StatusCode.Should().Be(status, $"{name}: {await response.Content.ReadAsStringAsync()}");
            (await SnapshotAsync(fixture)).Should().Be(before, name);
            (await ReadMarksAsync(fixture)).Should().BeEmpty(name);
        }
    }

    // ------------------------------------------------------------------ requests

    private static DateTime Day(int number) => number switch
    {
        1 => Day1,
        2 => Day2,
        3 => Day3,
        _ => throw new ArgumentOutOfRangeException(nameof(number))
    };

    private static Dictionary<string, string> TransactionForm(Guid accountId, DateTime date, Guid? id = null,
        decimal spent = 10m, decimal revenue = 0m, double? no = null, string description = "Marked transaction")
    {
        var form = new Dictionary<string, string>
        {
            ["AccountId"] = accountId.ToString(),
            ["TransactionDate"] = date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["SpentAmount"] = spent.ToString(CultureInfo.InvariantCulture),
            ["RevenueAmount"] = revenue.ToString(CultureInfo.InvariantCulture),
            ["CategoryType"] = spent != 0m ? "Expense" : "Income",
            ["Description"] = description
        };
        // Form values are parsed with the current culture of the in-process host.
        if (no is { } number) form["No"] = number.ToString(CultureInfo.CurrentCulture);
        if (id is { } transactionId) form["Id"] = transactionId.ToString();
        return form;
    }

    // The defaults resend what CreateAccountAsync stored, under a new name.
    private static Dictionary<string, string> AccountForm(Guid id, string initialBalance = "1000000",
        string initDate = BackendFinanceClient.PastInitDate) => new()
    {
        ["Id"] = id.ToString(), ["Name"] = "Renamed account", ["Type"] = "Bank", ["Currency"] = "VND",
        ["InitialBalance"] = initialBalance, ["InitDate"] = initDate
    };

    private static async Task<Guid> CreateTransactionAsync(BackendFinanceClient api, Guid accountId, DateTime date,
        decimal spent = 10m, decimal revenue = 0m) =>
        (await OkAsync(api.PostFormAsync(TransactionRoute,
            TransactionForm(accountId, date, spent: spent, revenue: revenue)))).GetProperty("id").GetGuid();

    private static string PaymentPath(Guid debtId, Guid paymentId) =>
        $"{DebtRoute}/{debtId}/payments/{paymentId}/record";

    private static string DisbursementPath(Guid debtId) => $"{DebtRoute}/{debtId}/disbursement";

    private static object PaymentBody(Guid accountId, string paymentDate = "2026-03-10") => new
    {
        mode = "create", direction = "borrow", principal = 800m, interest = 50m, accountId, paymentDate,
        debtName = "Car loan"
    };

    private static object PaymentLink(Guid transactionId) => new
    {
        mode = "link", direction = "borrow", principal = 800m, interest = 50m, transactionId
    };

    private static object DisbursementBody(Guid accountId) => new
    {
        mode = "create", direction = "borrow", amount = 5000m, accountId, date = "2026-03-10", debtName = "Car loan"
    };

    private static object DisbursementLink(Guid transactionId) =>
        new { mode = "link", direction = "borrow", amount = 5000m, transactionId };

    // The body of a 200 answer, or an undefined element when it has none.
    private static async Task<JsonElement> OkAsync(Task<HttpResponseMessage> request, string because = "")
    {
        using var response = await request;
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{because} {content}");
        if (content.Length == 0) return default;
        using var document = JsonDocument.Parse(content);
        return document.RootElement.Clone();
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

    // ------------------------------------------------------------------ database

    private sealed record Mark(Guid AccountId, Guid? UserId, BalanceRecalculationStatus Status,
        DateTime? RecalculateFrom, int FailureCount, DateTime DueAt);

    private static Task<List<Mark>> ReadMarksAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.AccountBalanceStates.IgnoreQueryFilters().AsNoTracking()
            .Select(state => new Mark(state.AccountId, state.UserId, state.Status, state.RecalculateFrom,
                state.FailureCount, state.DueAt))
            .ToListAsync());

    private static Task AssertMarksAsync(Thm3PostgresFixture fixture, Guid owner, DateTime start,
        params (Guid AccountId, DateTime? From)[] expected) =>
        AssertMarksAsync(fixture, owner, start, because: "", expected);

    // Exactly the expected rows, all pending for the owner with no failure, due ten seconds after a write made since start.
    private static async Task AssertMarksAsync(Thm3PostgresFixture fixture, Guid owner, DateTime start,
        string because, params (Guid AccountId, DateTime? From)[] expected)
    {
        var end = DateTime.UtcNow;
        var marks = await ReadMarksAsync(fixture);
        marks.Select(mark => (mark.AccountId, From: mark.RecalculateFrom)).Should().BeEquivalentTo(expected, because);
        foreach (var mark in marks)
        {
            mark.UserId.Should().Be(owner, because);
            mark.Status.Should().Be(BalanceRecalculationStatus.Pending, because);
            mark.FailureCount.Should().Be(0, because);
            // PostgreSQL keeps microseconds, so allow a millisecond on both sides.
            mark.DueAt.Should().BeOnOrAfter(start + QuietTime - TimeSpan.FromMilliseconds(1), because)
                .And.BeOnOrBefore(end + QuietTime + TimeSpan.FromMilliseconds(1), because);
        }
    }

    private static Task<int> ClearMarksAsync(Thm3PostgresFixture fixture) =>
        fixture.ExecuteSqlAsync("DELETE FROM account_balance_states");

    // A far later due time shows that a merge replaces it instead of keeping the later one.
    private static Task<int> SeedMarkAsync(Thm3PostgresFixture fixture, Guid owner, Guid accountId,
        BalanceRecalculationStatus status, DateTime? from) =>
        fixture.ExecuteSqlAsync(
            "INSERT INTO account_balance_states (id, user_id, account_id, status, recalculate_from, due_at, " +
            "failure_count) VALUES (@id, @owner, @account, @status, @from, @due, 6)",
            new NpgsqlParameter("id", Guid.NewGuid()), new NpgsqlParameter("owner", owner),
            new NpgsqlParameter("account", accountId), new NpgsqlParameter("status", (int)status),
            new NpgsqlParameter("from", NpgsqlDbType.Timestamp) { Value = (object?)from ?? DBNull.Value },
            new NpgsqlParameter("due", NpgsqlDbType.Timestamp) { Value = new DateTime(2100, 1, 1) });

    private static Task<DateTime> TransactionDateAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.Id == id).Select(row => row.TransactionDate).SingleAsync());

    // "mark" fails the write of the mark itself. "commit" fails at commit time, after every statement of the write ran.
    private static string FailureSql(string failurePoint) =>
        """
        CREATE FUNCTION mark_test_fail() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'Fixture-owned failure' USING ERRCODE = '23514';
        END;
        $$;
        """ + (failurePoint == "mark"
            ? """
              CREATE TRIGGER mark_test_fail BEFORE INSERT OR UPDATE ON account_balance_states
                  FOR EACH ROW EXECUTE FUNCTION mark_test_fail();
              """
            : string.Concat(new[] { "accounts", "transactions", "expected_transactions" }.Select(table =>
                $"CREATE CONSTRAINT TRIGGER mark_test_fail AFTER INSERT OR UPDATE OR DELETE ON {table} " +
                "DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION mark_test_fail();")));

    // Every account, transaction, period and mark as JSON plus its xmin: any write, even of equal values, changes it.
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
}
