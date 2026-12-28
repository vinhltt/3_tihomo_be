using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using CoreFinance.Api.BackgroundServices;
using CoreFinance.Domain.Constants;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the internal debt API through the real host and real bearer tokens: one
///     transaction per payment under repeated and parallel calls, link and counted modes, every rejection leaving the
///     tables byte-identical (xmin included), release, disbursement, delete, close, settle and restore called twice,
///     schedule versions and their replay, limits, adjustment and its xmin conflict, labels, reminders and forecast,
///     the generation worker, owner isolation, 401 without a token, no bearer in the host log, and the calendar day.
///     The 200 body of a call that returns data is assumed to be that data itself (camelCase, nulls omitted).<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho API nợ nội bộ qua host thật và bearer token thật: một giao dịch cho mỗi
///     thanh toán dưới các lời gọi lặp và song song, mode link và đã tính trong dư nợ ban đầu, mọi lần từ chối giữ các bảng
///     giống hệt từng byte (kể cả xmin), release, giải ngân, xóa, đóng, tất toán và khôi phục gọi hai lần, version lịch và
///     việc gửi lại, giới hạn, chỉnh kỳ và xung đột xmin, nhãn, nhắc hạn và dự báo, worker sinh kỳ, cách ly owner, 401 khi
///     không có token, bearer không nằm trong log host, và ngày lịch. Body 200 của lời gọi trả dữ liệu được giả định là
///     chính dữ liệu đó (camelCase, bỏ null).
/// </summary>
[Trait("Category", "Characterization")]
public sealed class DebtIntegrationPostgresTests
{
    private const string InternalRoute = "/internal/debt";
    private const string SoftDeletedMarker = "20261123000000";

    private static readonly DateTime SeededDate = new(2026, 11, 23, 9, 30, 0);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly string[] MonthEnds =
    [
        "2026-01-31", "2026-02-28", "2026-03-31", "2026-04-30", "2026-05-31", "2026-06-30", "2026-07-31",
        "2026-08-31", "2026-09-30", "2026-10-31", "2026-11-30", "2026-12-31"
    ];

    // ------------------------------------------------------------------ record: exactly one transaction

    /// <summary>
    ///     (EN) The same payment sent 100 times, in 20 parallel lanes of 5 repeated calls, answers 200 with one
    ///     transaction id each time and leaves exactly one transaction, linked once, and one confirmed installment.<br />
    ///     (VI) Cùng một thanh toán gửi 100 lần, trong 20 làn song song mỗi làn 5 lần lặp, đều trả 200 với cùng một id giao
    ///     dịch và chỉ để lại đúng một giao dịch, liên kết một lần, và một kỳ được xác nhận.
    /// </summary>
    [Fact]
    public async Task Record_Should_Create_Exactly_One_Transaction_When_The_Same_Payment_Is_Sent_100_Times_Repeated_And_In_Parallel()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-record-storm");
        var paymentId = Guid.NewGuid();
        var installmentId = (await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m)]))[0];
        var body = CreateBody(world.AccountId, installmentId: installmentId);

        // Act
        // Every lane parks on a gate until all of them have arrived, so the first 20 calls of the same payment are in
        // flight together instead of depending on how fast the pool starts the tasks.
        const int laneCount = 20;
        var arrived = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lanes = await Task.WhenAll(Enumerable.Range(0, laneCount).Select(_ => Task.Run(async () =>
        {
            if (Interlocked.Increment(ref arrived) == laneCount) gate.SetResult();
            await gate.Task;
            var lane = new List<Reply>();
            for (var call = 0; call < 5; call++)
                lane.Add(await RecordAsync(world.Owner, world.DebtId, paymentId, body));
            return lane;
        })));
        var replies = lanes.SelectMany(lane => lane).ToList();

        // Assert
        replies.Should().HaveCount(100);
        replies.Where(reply => reply.Status != HttpStatusCode.OK).Select(reply => $"{(int)reply.Status} {reply.Raw}")
            .Should().BeEmpty();
        replies.Select(reply => reply.Json.GetProperty("transactionId").GetGuid()).Distinct().Should().ContainSingle();
        var created = (await AllTransactionsAsync(world.Fixture)).Should().ContainSingle().Subject;
        created.DebtCreationRef.Should().Be(paymentId);
        AssertLinked(created, world.DebtId, paymentId, DebtLinkKind.Payment, "the one transaction");
        created.SpentAmount.Should().Be(850m);
        created.Balance.Should().BeNull();
        var period = await PeriodAsync(world.Fixture, installmentId);
        period.Status.Should().Be(ExpectedTransactionStatus.Confirmed);
        period.ActualTransactionId.Should().Be(created.Id);
    }

    /// <summary>
    ///     (EN) The creation reference outlives a soft delete: the same payment sent again answers the deleted row and
    ///     creates nothing, while another payment still creates a new transaction.<br />
    ///     (VI) Tham chiếu tạo sống lâu hơn xóa mềm: cùng thanh toán gửi lại trả đúng row đã xóa và không tạo gì, trong khi
    ///     thanh toán khác vẫn tạo giao dịch mới.
    /// </summary>
    [Fact]
    public async Task Record_Should_Answer_The_Soft_Deleted_Row_And_Create_Nothing_When_The_Payment_Is_Sent_Again()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-record-tombstone");
        var paymentId = Guid.NewGuid();
        var first = await RecordAsync(world.Owner, world.DebtId, paymentId, CreateBody(world.AccountId));
        ExpectOk(first, "first record");
        var transactionId = first.Json.GetProperty("transactionId").GetGuid();
        await world.Fixture.ExecuteSqlAsync("UPDATE transactions SET is_deleted = @marker WHERE id = @id",
            new NpgsqlParameter("marker", SoftDeletedMarker), new NpgsqlParameter("id", transactionId));

        // Act
        var again = await RecordAsync(world.Owner, world.DebtId, paymentId, CreateBody(world.AccountId));
        var another = await RecordAsync(world.Owner, world.DebtId, Guid.NewGuid(), CreateBody(world.AccountId));

        // Assert
        ExpectOk(again, "record after the soft delete");
        again.Json.GetProperty("transactionId").GetGuid().Should().Be(transactionId);
        ExpectOk(another, "record of another payment");
        var rows = await AllTransactionsAsync(world.Fixture);
        rows.Should().HaveCount(2);
        rows.Count(row => row.DebtCreationRef == paymentId).Should().Be(1);
    }

    // ------------------------------------------------------------------ record: link and counted

    /// <summary>
    ///     (EN) Linking an existing transaction confirms the installment with it, creates nothing, keeps the creation
    ///     reference empty, and answers the same result when sent again.<br />
    ///     (VI) Liên kết giao dịch có sẵn xác nhận kỳ bằng nó, không tạo gì, để trống tham chiếu tạo, và trả cùng kết quả
    ///     khi gửi lại.
    /// </summary>
    [Fact]
    public async Task Record_Should_Link_The_Existing_Transaction_And_Confirm_The_Installment_Once_When_Mode_Is_Link()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-record-link");
        var installmentId = (await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m)]))[0];
        var transactionId = await SeedTransactionAsync(world.Fixture, world.Owner.UserId, world.AccountId, 850m, 0m);
        var paymentId = Guid.NewGuid();

        // Act
        var first = await RecordAsync(world.Owner, world.DebtId, paymentId,
            LinkBody(transactionId, installmentId: installmentId));
        var again = await RecordAsync(world.Owner, world.DebtId, paymentId,
            LinkBody(transactionId, installmentId: installmentId));

        // Assert
        ExpectOk(first, "link");
        ExpectOk(again, "link repeated");
        first.Json.GetProperty("transactionId").GetGuid().Should().Be(transactionId);
        first.Json.GetProperty("paymentDate").GetString().Should().Be("2026-11-23");
        first.Json.GetProperty("amount").GetDecimal().Should().Be(850m);
        again.Json.GetProperty("transactionId").GetGuid().Should().Be(transactionId);
        var row = (await AllTransactionsAsync(world.Fixture)).Should().ContainSingle().Subject;
        AssertLinked(row, world.DebtId, paymentId, DebtLinkKind.Payment, "linked transaction");
        row.DebtCreationRef.Should().BeNull("the user made this transaction, not the system");
        var period = await PeriodAsync(world.Fixture, installmentId);
        period.Status.Should().Be(ExpectedTransactionStatus.Confirmed);
        period.ActualTransactionId.Should().Be(transactionId);
        period.ProcessedAt.Should().NotBeNull();
    }

    /// <summary>
    ///     (EN) An amount counted in the initial balance links the transaction and touches no installment, and the same
    ///     mode with an installment is rejected with 400 and nothing linked.<br />
    ///     (VI) Khoản đã tính trong dư nợ ban đầu liên kết giao dịch và không đụng tới kỳ nào, và cùng mode kèm kỳ bị từ chối
    ///     với 400 và không liên kết gì.
    /// </summary>
    [Fact]
    public async Task Record_Should_Link_Without_Touching_Installments_When_The_Amount_Is_Counted_In_The_Initial_Balance()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-record-counted");
        var installmentId = (await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m)]))[0];
        var counted = await SeedTransactionAsync(world.Fixture, world.Owner.UserId, world.AccountId, 850m, 0m);
        var other = await SeedTransactionAsync(world.Fixture, world.Owner.UserId, world.AccountId, 850m, 0m);
        var periodBefore = await RowSnapshotAsync(world.Fixture, "expected_transactions", installmentId);
        var paymentId = Guid.NewGuid();

        // Act
        var accepted = await RecordAsync(world.Owner, world.DebtId, paymentId,
            LinkBody(counted, mode: "countedInInitialBalance"));
        var withInstallment = await RecordAsync(world.Owner, world.DebtId, Guid.NewGuid(),
            LinkBody(other, installmentId: installmentId, mode: "countedInInitialBalance"));

        // Assert
        ExpectOk(accepted, "counted");
        AssertLinked(await TransactionAsync(world.Fixture, counted), world.DebtId, paymentId, DebtLinkKind.Payment, "counted");
        (await RowSnapshotAsync(world.Fixture, "expected_transactions", installmentId)).Should().Be(periodBefore);
        ExpectError(withInstallment, HttpStatusCode.BadRequest, CoreFinanceErrorCodes.InvalidRequest, "counted with installment");
        AssertUnlinked(await TransactionAsync(world.Fixture, other), "rejected counted");
    }

    /// <summary>
    ///     (EN) Every rejected record answers its status and code and leaves both tables byte-identical, xmin included:
    ///     another owner's transaction or account, a deleted transaction, a USD account, the wrong side, both sides, no
    ///     side, a different amount, three decimals, a transaction already linked to a debt or to a period (a deleted
    ///     period included), installments of another debt or owner, not pending, running the other way, a counted amount
    ///     with an installment, and an unknown mode.<br />
    ///     (VI) Mọi lần record bị từ chối trả đúng status và mã và giữ hai bảng giống hệt từng byte, kể cả xmin: giao dịch
    ///     hoặc tài khoản của owner khác, giao dịch đã xóa, tài khoản USD, sai phía, cả hai phía, không phía nào, số tiền
    ///     khác, ba chữ số thập phân, giao dịch đã gắn nợ hoặc gắn kỳ (kể cả kỳ đã xóa), kỳ của khoản hay owner khác, kỳ không còn chờ, kỳ
    ///     ngược chiều, khoản đã tính trong dư nợ ban đầu kèm kỳ, và mode lạ.
    /// </summary>
    [Fact]
    public async Task Record_Should_Reject_And_Leave_Both_Tables_Byte_Identical_When_The_Request_Breaks_A_Rule()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-record-reject");
        var fixture = world.Fixture;
        var owner = world.Owner;
        var other = await world.OtherOwnerAsync("debt-record-reject-other");
        var usdAccount = await SeedAccountAsync(fixture, owner.UserId, "Dollar account", "USD");
        var otherAccount = await SeedAccountAsync(fixture, other.UserId, "Other owner account", "VND");
        var otherDebtId = Guid.NewGuid();
        var pending = (await CreateScheduleAsync(owner, world.DebtId, 1, [(800m, 50m)]))[0];
        var ofAnotherDebt = (await CreateScheduleAsync(owner, otherDebtId, 1, [(800m, 50m)]))[0];
        var ofAnotherOwner = (await CreateScheduleAsync(other, world.DebtId, 1, [(800m, 50m)]))[0];
        var running = await SeedPeriodAsync(fixture, owner.UserId, row =>
        {
            AsDebtInstallment(row, world.DebtId, 5, 1);
            row.TransactionType = RecurringTransactionType.Income;
        });
        var processed = await SeedPeriodAsync(fixture, owner.UserId, row =>
        {
            AsDebtInstallment(row, world.DebtId, 6, 1);
            row.Status = ExpectedTransactionStatus.Confirmed;
        });
        var wrongSide = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 0m, 850m);
        var bothSides = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 500m, 350m);
        var noSide = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 0m, 0m);
        var otherAmount = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 800m, 0m);
        var inDollars = await SeedTransactionAsync(fixture, owner.UserId, usdAccount, 850m, 0m);
        var heldByDebt = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 850m, 0m, configure: row =>
        {
            row.DebtId = otherDebtId;
            row.DebtLinkId = Guid.NewGuid();
            row.DebtLinkKind = DebtLinkKind.Payment;
        });
        var heldByPeriod = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 850m, 0m);
        await SeedPeriodAsync(fixture, owner.UserId, row => row.ActualTransactionId = heldByPeriod);
        var heldByDeletedPeriod = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 850m, 0m);
        await SeedPeriodAsync(fixture, owner.UserId, row =>
        {
            row.ActualTransactionId = heldByDeletedPeriod;
            row.IsDeleted = SoftDeletedMarker;
        });
        var deleted = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 850m, 0m,
            configure: row => row.IsDeleted = SoftDeletedMarker);
        var foreign = await SeedTransactionAsync(fixture, other.UserId, otherAccount, 850m, 0m);
        var clean = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 850m, 0m);
        var cases = new List<(string Name, object Body, HttpStatusCode Status, string Code)>
        {
            ("another owner's transaction", LinkBody(foreign), HttpStatusCode.NotFound,
                CoreFinanceErrorCodes.ActualTransactionNotFound),
            ("another owner's account", CreateBody(otherAccount), HttpStatusCode.NotFound,
                CoreFinanceErrorCodes.AccountNotFound),
            ("deleted transaction", LinkBody(deleted), HttpStatusCode.NotFound,
                CoreFinanceErrorCodes.ActualTransactionNotFound),
            ("USD account on create", CreateBody(usdAccount), HttpStatusCode.BadRequest, CoreFinanceErrorCodes.DebtAccountNotVnd),
            ("USD account on link", LinkBody(inDollars), HttpStatusCode.BadRequest, CoreFinanceErrorCodes.DebtAccountNotVnd),
            ("wrong side", LinkBody(wrongSide), HttpStatusCode.BadRequest,
                CoreFinanceErrorCodes.DebtTransactionDirectionMismatch),
            ("both sides", LinkBody(bothSides), HttpStatusCode.BadRequest,
                CoreFinanceErrorCodes.DebtTransactionDirectionMismatch),
            ("no side", LinkBody(noSide), HttpStatusCode.BadRequest, CoreFinanceErrorCodes.DebtTransactionDirectionMismatch),
            ("different amount", LinkBody(otherAmount), HttpStatusCode.BadRequest,
                CoreFinanceErrorCodes.DebtTransactionAmountMismatch),
            ("three decimals", CreateBody(world.AccountId, principal: 10.001m), HttpStatusCode.BadRequest,
                CoreFinanceErrorCodes.InvalidRequest),
            ("held by a debt", LinkBody(heldByDebt), HttpStatusCode.Conflict, CoreFinanceErrorCodes.AlreadyLinked),
            ("held by a period", LinkBody(heldByPeriod), HttpStatusCode.Conflict, CoreFinanceErrorCodes.AlreadyLinked),
            ("held by a deleted period", LinkBody(heldByDeletedPeriod), HttpStatusCode.Conflict,
                CoreFinanceErrorCodes.AlreadyLinked),
            ("installment of another debt", CreateBody(world.AccountId, installmentId: ofAnotherDebt),
                HttpStatusCode.NotFound, CoreFinanceErrorCodes.DebtInstallmentNotFound),
            ("installment of another owner", CreateBody(world.AccountId, installmentId: ofAnotherOwner),
                HttpStatusCode.NotFound, CoreFinanceErrorCodes.DebtInstallmentNotFound),
            ("installment not pending", CreateBody(world.AccountId, installmentId: processed), HttpStatusCode.Conflict,
                CoreFinanceErrorCodes.DebtInstallmentNotPending),
            ("installment running the other way", CreateBody(world.AccountId, installmentId: running),
                HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtInstallmentDirectionMismatch),
            ("counted amount with an installment", LinkBody(clean, installmentId: pending, mode: "countedInInitialBalance"),
                HttpStatusCode.BadRequest, CoreFinanceErrorCodes.InvalidRequest),
            ("unknown mode", LinkBody(clean, mode: "pay"), HttpStatusCode.BadRequest, CoreFinanceErrorCodes.InvalidRequest)
        };
        var baseline = await TablesSnapshotAsync(fixture);

        foreach (var (name, body, status, code) in cases)
        {
            // Act
            var reply = await RecordAsync(owner, world.DebtId, Guid.NewGuid(), body);

            // Assert
            ExpectError(reply, status, code, name);
            (await TablesSnapshotAsync(fixture)).Should().Be(baseline, name);
        }
    }

    // ------------------------------------------------------------------ bodies that break a rule

    /// <summary>
    ///     (EN) A disbursement, labels or schedule body that breaks a rule, a transaction the service builds that its own
    ///     validator refuses (a payment and a disbursement dated 0001-01-01), and a body that does not bind each answer 400
    ///     with the invalid-request code and leave both tables byte-identical, xmin included.<br />
    ///     (VI) Body giải ngân, nhãn hoặc lịch vi phạm rule, giao dịch service tự dựng mà validator của nó từ chối (thanh toán
    ///     và giải ngân ghi ngày 0001-01-01), và body không bind được đều trả 400 với mã invalid-request và giữ hai bảng giống
    ///     hệt từng byte, kể cả xmin.
    /// </summary>
    [Fact]
    public async Task Disbursement_Labels_And_Schedule_Bodies_Should_Return_400_And_Change_Nothing_When_They_Break_A_Rule()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-body-rules");
        var owner = world.Owner;
        var accountId = world.AccountId;
        var freshDebt = Guid.NewGuid();
        await CreateScheduleAsync(owner, world.DebtId, 1, [(800m, 50m), (800m, 50m)]);
        ExpectOk(await RecordAsync(owner, Guid.NewGuid(), Guid.NewGuid(), CreateBody(accountId)), "payment of another debt");
        ExpectOk(await DisburseAsync(owner, Guid.NewGuid(), DisbursementCreateBody(accountId)),
            "disbursement of another debt");
        var cases = new List<(string Name, Func<Task<Reply>> Send)>
        {
            ("disbursement with three decimals",
                () => DisburseAsync(owner, freshDebt, DisbursementCreateBody(accountId, amount: 10.001m))),
            ("disbursement of zero", () => DisburseAsync(owner, freshDebt, DisbursementCreateBody(accountId, amount: 0m))),
            ("disbursement counted in the initial balance", () => DisburseAsync(owner, freshDebt, new
            {
                mode = "countedInInitialBalance", direction = "borrow", amount = 5000m, accountId, date = "2026-11-20"
            })),
            ("disbursement link without a transaction",
                () => DisburseAsync(owner, freshDebt, new { mode = "link", direction = "borrow", amount = 5000m })),
            ("disbursement create without a date", () => DisburseAsync(owner, freshDebt,
                new { mode = "create", direction = "borrow", amount = 5000m, accountId })),
            ("disbursement refused by the transaction validator",
                () => DisburseAsync(owner, freshDebt, DisbursementCreateBody(accountId, date: "0001-01-01"))),
            ("payment refused by the transaction validator",
                () => RecordAsync(owner, world.DebtId, Guid.NewGuid(), CreateBody(accountId, paymentDate: "0001-01-01"))),
            ("record body that does not bind",
                () => RecordAsync(owner, world.DebtId, Guid.NewGuid(), new { mode = "create", accountId = "not-a-guid" })),
            ("labels without a name", () => LabelsAsync(owner, world.DebtId, "   ", "Bank A")),
            ("labels name of 201 characters", () => LabelsAsync(owner, world.DebtId, new string('n', 201), "Bank A")),
            ("labels counterparty of 201 characters",
                () => LabelsAsync(owner, world.DebtId, "Car loan", new string('c', 201))),
            ("schedule without the installment list",
                () => ScheduleAsync(owner, world.DebtId, 2, new { direction = "borrow", firstDueDate = "2026-01-31" })),
            ("schedule without a first due date",
                () => ScheduleAsync(owner, world.DebtId, 2, ScheduleBody(Parts(2), firstDueDate: null))),
            ("schedule starting on the minimum day",
                () => ScheduleAsync(owner, world.DebtId, 2, ScheduleBody(Parts(2), firstDueDate: "0001-01-01"))),
            ("schedule with an unknown direction",
                () => ScheduleAsync(owner, world.DebtId, 2, ScheduleBody(Parts(1), direction: "sideways")))
        };
        var baseline = await TablesSnapshotAsync(world.Fixture);

        foreach (var (name, send) in cases)
        {
            // Act
            var reply = await send();

            // Assert
            ExpectError(reply, HttpStatusCode.BadRequest, CoreFinanceErrorCodes.InvalidRequest, name);
            reply.Json.GetProperty("message").GetString().Should().NotBeNullOrWhiteSpace(name);
            (await TablesSnapshotAsync(world.Fixture)).Should().Be(baseline, name);
        }
    }

    // ------------------------------------------------------------------ release

    /// <summary>
    ///     (EN) Release unlinks the transaction without deleting it and returns the installment to pending; repeating it,
    ///     releasing an unknown payment and releasing a payment of another debt behave as fixed, and a permanently locked
    ///     transaction answers 409 with nothing changed.<br />
    ///     (VI) Release gỡ liên kết mà không xóa giao dịch và đưa kỳ về chờ; lặp lại, release thanh toán không có và release
    ///     thanh toán của khoản khác cư xử đúng như đã chốt, và giao dịch khóa vĩnh viễn trả 409 và không đổi gì.
    /// </summary>
    [Fact]
    public async Task Release_Should_Unlink_Keep_The_Transaction_And_Reopen_The_Installment_When_The_Payment_Is_Recorded()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-release");
        var installmentId = (await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m)]))[0];
        var paymentId = Guid.NewGuid();
        var recorded = await RecordAsync(world.Owner, world.DebtId, paymentId,
            CreateBody(world.AccountId, installmentId: installmentId));
        ExpectOk(recorded, "record");
        var transactionId = recorded.Json.GetProperty("transactionId").GetGuid();
        var linked = await TablesSnapshotAsync(world.Fixture);

        // Act
        var wrongDebt = await ReleaseAsync(world.Owner, Guid.NewGuid(), paymentId);
        var wrongDebtSnapshot = await TablesSnapshotAsync(world.Fixture);
        var released = await ReleaseAsync(world.Owner, world.DebtId, paymentId);
        var afterRelease = await TablesSnapshotAsync(world.Fixture);
        var repeated = await ReleaseAsync(world.Owner, world.DebtId, paymentId);
        var unknown = await ReleaseAsync(world.Owner, world.DebtId, Guid.NewGuid());

        // Assert
        ExpectError(wrongDebt, HttpStatusCode.NotFound, CoreFinanceErrorCodes.DebtPaymentNotFound, "release of another debt");
        wrongDebtSnapshot.Should().Be(linked);
        ExpectOk(released, "release");
        var row = await TransactionAsync(world.Fixture, transactionId);
        row.IsDeleted.Should().BeNull("release never deletes the transaction");
        AssertUnlinked(row, "released transaction");
        row.DebtCreationRef.Should().Be(paymentId, "the creation reference is immutable");
        var period = await PeriodAsync(world.Fixture, installmentId);
        period.Status.Should().Be(ExpectedTransactionStatus.Pending);
        period.ActualTransactionId.Should().BeNull();
        period.ProcessedAt.Should().BeNull();
        ExpectOk(repeated, "release repeated");
        ExpectOk(unknown, "release of an unknown payment");
        (await TablesSnapshotAsync(world.Fixture)).Should().Be(afterRelease);
    }

    /// <summary>
    ///     (EN) A permanently locked payment transaction cannot be released: 409 with the lock code and both tables
    ///     byte-identical.<br />
    ///     (VI) Giao dịch thanh toán khóa vĩnh viễn không release được: 409 với mã khóa và hai bảng giống hệt từng byte.
    /// </summary>
    [Fact]
    public async Task Release_Should_Return_409_And_Change_Nothing_When_The_Link_Is_Permanent()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-release-locked");
        var paymentId = Guid.NewGuid();
        await SeedTransactionAsync(world.Fixture, world.Owner.UserId, world.AccountId, 850m, 0m, configure: row =>
        {
            row.DebtId = world.DebtId;
            row.DebtLinkId = paymentId;
            row.DebtLinkKind = DebtLinkKind.Payment;
            row.DebtLinkPermanent = true;
        });
        var before = await TablesSnapshotAsync(world.Fixture);

        // Act
        var reply = await ReleaseAsync(world.Owner, world.DebtId, paymentId);

        // Assert
        ExpectError(reply, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtLinkedTransactionLocked, "permanent release");
        (await TablesSnapshotAsync(world.Fixture)).Should().Be(before);
    }

    // ------------------------------------------------------------------ disbursement

    /// <summary>
    ///     (EN) A created disbursement of a borrowed debt receives money, carries the debt id as link id and creation
    ///     reference, answers the same row when repeated, and is read back with its date, account, amount and origin;
    ///     a debt without one answers 404.<br />
    ///     (VI) Giải ngân tạo mới của khoản đi vay là khoản thu, mang id khoản làm link id và tham chiếu tạo, trả cùng row khi
    ///     lặp lại, và đọc lại được với ngày, tài khoản, số tiền và nguồn gốc; khoản không có giải ngân trả 404.
    /// </summary>
    [Fact]
    public async Task Disbursement_Should_Create_One_Receiving_Transaction_And_Read_It_Back_When_Mode_Is_Create()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-disbursement-create");
        var body = DisbursementCreateBody(world.AccountId);

        // Act
        var first = await DisburseAsync(world.Owner, world.DebtId, body);
        var again = await DisburseAsync(world.Owner, world.DebtId, body);
        var read = await ReplyAsync(world.Owner.Http.GetAsync($"{Debt(world.DebtId)}/disbursement"));
        var missing = await ReplyAsync(world.Owner.Http.GetAsync($"{Debt(Guid.NewGuid())}/disbursement"));

        // Assert
        ExpectOk(first, "disbursement");
        ExpectOk(again, "disbursement repeated");
        first.Json.GetProperty("origin").GetString().Should().Be("created");
        again.Json.GetProperty("transactionId").GetGuid().Should().Be(first.Json.GetProperty("transactionId").GetGuid());
        var row = (await AllTransactionsAsync(world.Fixture)).Should().ContainSingle().Subject;
        row.RevenueAmount.Should().Be(5000m);
        row.SpentAmount.Should().Be(0m);
        row.CategoryType.Should().Be(CategoryType.Income);
        row.Balance.Should().BeNull();
        row.TransactionDate.Should().Be(new DateTime(2026, 11, 20));
        AssertLinked(row, world.DebtId, world.DebtId, DebtLinkKind.Disbursement, "disbursement");
        row.DebtCreationRef.Should().Be(world.DebtId);
        ExpectOk(read, "read disbursement");
        read.Json.GetProperty("transactionId").GetGuid().Should().Be(row.Id);
        read.Json.GetProperty("accountId").GetGuid().Should().Be(world.AccountId);
        read.Json.GetProperty("accountName").GetString().Should().Be("Debt account");
        read.Json.GetProperty("date").GetString().Should().Be("2026-11-20");
        read.Json.GetProperty("amount").GetDecimal().Should().Be(5000m);
        read.Json.GetProperty("origin").GetString().Should().Be("created");
        ExpectError(missing, HttpStatusCode.NotFound, CoreFinanceErrorCodes.DebtDisbursementNotFound, "no disbursement");
    }

    /// <summary>
    ///     (EN) Linking a disbursement takes the reverse side, reports the origin as linked and creates nothing; a transaction
    ///     on the wrong side is rejected with 400 and stays unlinked.<br />
    ///     (VI) Liên kết giải ngân nhận phía ngược lại, báo nguồn gốc là linked và không tạo gì; giao dịch sai phía bị từ chối
    ///     với 400 và vẫn chưa liên kết.
    /// </summary>
    [Fact]
    public async Task Disbursement_Should_Link_The_Reverse_Side_And_Report_Linked_When_Mode_Is_Link()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-disbursement-link");
        var receiving = await SeedTransactionAsync(world.Fixture, world.Owner.UserId, world.AccountId, 0m, 3000m);
        var spending = await SeedTransactionAsync(world.Fixture, world.Owner.UserId, world.AccountId, 3000m, 0m);

        // Act
        var wrong = await DisburseAsync(world.Owner, world.DebtId, DisbursementLinkBody(spending, 3000m));
        var right = await DisburseAsync(world.Owner, world.DebtId, DisbursementLinkBody(receiving, 3000m));
        var read = await ReplyAsync(world.Owner.Http.GetAsync($"{Debt(world.DebtId)}/disbursement"));

        // Assert
        ExpectError(wrong, HttpStatusCode.BadRequest, CoreFinanceErrorCodes.DebtTransactionDirectionMismatch, "wrong side");
        AssertUnlinked(await TransactionAsync(world.Fixture, spending), "rejected disbursement");
        ExpectOk(right, "link disbursement");
        right.Json.GetProperty("origin").GetString().Should().Be("linked");
        var linked = await TransactionAsync(world.Fixture, receiving);
        AssertLinked(linked, world.DebtId, world.DebtId, DebtLinkKind.Disbursement, "linked disbursement");
        linked.DebtCreationRef.Should().BeNull();
        ExpectOk(read, "read linked disbursement");
        read.Json.GetProperty("origin").GetString().Should().Be("linked");
        (await AllTransactionsAsync(world.Fixture)).Should().HaveCount(2, "linking creates no transaction");
    }

    // ------------------------------------------------------------------ delete and close

    /// <summary>
    ///     (EN) Deleting a debt soft deletes only the disbursement the system created for it; the payment transaction the
    ///     system created and the transaction the user already had are only unlinked and kept, with the creation reference;
    ///     pending installments are cancelled and processed ones stay; another debt's and ordinary transactions are not
    ///     touched; calling it again changes nothing.<br />
    ///     (VI) Xóa khoản chỉ xóa mềm giải ngân do hệ thống tạo cho chính khoản; giao dịch thanh toán do hệ thống tạo và
    ///     giao dịch người dùng đã có chỉ bị gỡ liên kết và được giữ, cùng tham chiếu tạo; kỳ chờ bị hủy và kỳ đã xử lý giữ
    ///     nguyên; giao dịch của khoản khác và giao dịch thường không bị đụng tới; gọi lần nữa không đổi gì.
    /// </summary>
    [Fact]
    public async Task Delete_Should_Soft_Delete_Only_The_System_Disbursement_And_Unlink_The_Rest_When_Called_Twice()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-delete");
        var fixture = world.Fixture;
        var owner = world.Owner;
        var debtB = Guid.NewGuid();
        var installments = await CreateScheduleAsync(owner, world.DebtId, 1, [(800m, 50m), (800m, 50m), (800m, 50m)]);
        var disbursement = await DisburseAsync(owner, world.DebtId, DisbursementCreateBody(world.AccountId));
        ExpectOk(disbursement, "disbursement");
        var disbursementId = disbursement.Json.GetProperty("transactionId").GetGuid();
        var systemPaymentRef = Guid.NewGuid();
        var systemPayment = await RecordAsync(owner, world.DebtId, systemPaymentRef,
            CreateBody(world.AccountId, installmentId: installments[0]));
        ExpectOk(systemPayment, "system payment");
        var systemPaymentId = systemPayment.Json.GetProperty("transactionId").GetGuid();
        var ownTransaction = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 850m, 0m);
        ExpectOk(await RecordAsync(owner, world.DebtId, Guid.NewGuid(), LinkBody(ownTransaction)), "linked payment");
        var ordinary = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 100m, 0m);
        var bPayment = await RecordAsync(owner, debtB, Guid.NewGuid(), CreateBody(world.AccountId));
        ExpectOk(bPayment, "payment of another debt");
        var bPaymentId = bPayment.Json.GetProperty("transactionId").GetGuid();
        var bDisbursementTx = await SeedTransactionAsync(fixture, owner.UserId, world.AccountId, 0m, 3000m);
        ExpectOk(await DisburseAsync(owner, debtB, DisbursementLinkBody(bDisbursementTx, 3000m)), "linked disbursement of B");
        var untouchedBefore = new[]
        {
            await RowSnapshotAsync(fixture, "transactions", ordinary),
            await RowSnapshotAsync(fixture, "transactions", bPaymentId)
        };

        // Act
        var first = await DeleteDebtAsync(owner, world.DebtId);
        var afterFirst = await TablesSnapshotAsync(fixture);
        var second = await DeleteDebtAsync(owner, world.DebtId);

        // Assert
        ExpectOk(first, "delete");
        ExpectOk(second, "delete repeated");
        (await TablesSnapshotAsync(fixture)).Should().Be(afterFirst);
        var deletedDisbursement = await TransactionAsync(fixture, disbursementId);
        deletedDisbursement.IsDeleted.Should().NotBeNullOrEmpty("the system created this disbursement");
        AssertUnlinked(deletedDisbursement, "deleted disbursement");
        foreach (var kept in new[] { systemPaymentId, ownTransaction })
        {
            var row = await TransactionAsync(fixture, kept);
            row.IsDeleted.Should().BeNull("a payment transaction is never deleted with the debt");
            AssertUnlinked(row, "payment transaction");
        }

        (await TransactionAsync(fixture, systemPaymentId)).DebtCreationRef.Should().Be(systemPaymentRef);
        (await PeriodAsync(fixture, installments[0])).Status.Should().Be(ExpectedTransactionStatus.Confirmed);
        (await PeriodAsync(fixture, installments[1])).Status.Should().Be(ExpectedTransactionStatus.Cancelled);
        (await PeriodAsync(fixture, installments[2])).Status.Should().Be(ExpectedTransactionStatus.Cancelled);
        (await RowSnapshotAsync(fixture, "transactions", ordinary)).Should().Be(untouchedBefore[0]);
        (await RowSnapshotAsync(fixture, "transactions", bPaymentId)).Should().Be(untouchedBefore[1]);
        AssertLinked(await TransactionAsync(fixture, bDisbursementTx), debtB, debtB, DebtLinkKind.Disbursement, "debt B");

        var deleteB = await DeleteDebtAsync(owner, debtB);
        ExpectOk(deleteB, "delete of the debt with a linked disbursement");
        var keptDisbursement = await TransactionAsync(fixture, bDisbursementTx);
        keptDisbursement.IsDeleted.Should().BeNull("a transaction the user already had is kept");
        AssertUnlinked(keptDisbursement, "unlinked disbursement");
    }

    /// <summary>
    ///     (EN) Closing a debt that has only a disbursement locks nothing and cancels the pending installments; repeating it
    ///     changes nothing, and the debt can still be deleted, which soft deletes the system disbursement.<br />
    ///     (VI) Đóng khoản chỉ có giải ngân không khóa gì và hủy các kỳ chờ; lặp lại không đổi gì, và khoản vẫn xóa được,
    ///     việc đó xóa mềm giải ngân do hệ thống tạo.
    /// </summary>
    [Fact]
    public async Task Close_Should_Lock_Nothing_And_Still_Allow_Delete_When_The_Debt_Has_Only_A_Disbursement()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-close-open");
        var installments = await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m), (800m, 50m)]);
        var disbursement = await DisburseAsync(world.Owner, world.DebtId, DisbursementCreateBody(world.AccountId));
        ExpectOk(disbursement, "disbursement");
        var disbursementId = disbursement.Json.GetProperty("transactionId").GetGuid();

        // Act
        var first = await CloseAsync(world.Owner, world.DebtId);
        var afterFirst = await TablesSnapshotAsync(world.Fixture);
        var second = await CloseAsync(world.Owner, world.DebtId);
        var afterSecond = await TablesSnapshotAsync(world.Fixture);
        var deleted = await DeleteDebtAsync(world.Owner, world.DebtId);

        // Assert
        ExpectOk(first, "close");
        ExpectOk(second, "close repeated");
        afterSecond.Should().Be(afterFirst);
        foreach (var installmentId in installments)
            (await PeriodAsync(world.Fixture, installmentId)).Status.Should().Be(ExpectedTransactionStatus.Cancelled);
        ExpectOk(deleted, "delete after close");
        var row = await TransactionAsync(world.Fixture, disbursementId);
        row.DebtLinkPermanent.Should().BeFalse();
        row.IsDeleted.Should().NotBeNullOrEmpty();
        AssertUnlinked(row, "deleted disbursement");
    }

    /// <summary>
    ///     (EN) Closing a debt that still has a payment transaction locks every linked transaction permanently, the
    ///     disbursement included; delete and release then answer 409 and change nothing, and closing again changes nothing.<br />
    ///     (VI) Đóng khoản còn giao dịch thanh toán khóa vĩnh viễn mọi giao dịch đang gắn, gồm cả giải ngân; sau đó xóa và
    ///     release trả 409 và không đổi gì, và đóng lần nữa không đổi gì.
    /// </summary>
    [Fact]
    public async Task Close_Should_Lock_Every_Linked_Transaction_And_Block_Delete_And_Release_When_A_Payment_Is_Linked()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-close-locked");
        var installments = await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m), (800m, 50m)]);
        var disbursement = await DisburseAsync(world.Owner, world.DebtId, DisbursementCreateBody(world.AccountId));
        ExpectOk(disbursement, "disbursement");
        var paymentId = Guid.NewGuid();
        var payment = await RecordAsync(world.Owner, world.DebtId, paymentId,
            CreateBody(world.AccountId, installmentId: installments[0]));
        ExpectOk(payment, "payment");

        // Act
        var first = await CloseAsync(world.Owner, world.DebtId);
        var afterClose = await TablesSnapshotAsync(world.Fixture);
        var second = await CloseAsync(world.Owner, world.DebtId);
        var delete = await DeleteDebtAsync(world.Owner, world.DebtId);
        var release = await ReleaseAsync(world.Owner, world.DebtId, paymentId);

        // Assert
        ExpectOk(first, "close");
        ExpectOk(second, "close repeated");
        (await AllTransactionsAsync(world.Fixture)).Should().HaveCount(2).And.OnlyContain(row => row.DebtLinkPermanent);
        (await PeriodAsync(world.Fixture, installments[1])).Status.Should().Be(ExpectedTransactionStatus.Cancelled);
        ExpectError(delete, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtLinkedTransactionLocked, "delete after close");
        ExpectError(release, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtLinkedTransactionLocked, "release after close");
        (await TablesSnapshotAsync(world.Fixture)).Should().Be(afterClose);
    }

    // ------------------------------------------------------------------ settle, restore, labels

    /// <summary>
    ///     (EN) Settling cancels the pending installments with the settlement mark and keeps their reasons; restoring puts
    ///     them back to pending without the mark or the processed time and with their amounts; processed and ordinary
    ///     cancelled installments stay; each call repeated gives the same tables.<br />
    ///     (VI) Tất toán hủy các kỳ chờ kèm dấu tất toán và giữ lý do; khôi phục đưa chúng về chờ không còn dấu và thời điểm
    ///     xử lý, giữ số tiền; kỳ đã xử lý và kỳ hủy thường giữ nguyên; mỗi lời gọi lặp lại cho cùng các bảng.
    /// </summary>
    [Fact]
    public async Task Settle_And_Restore_Should_Cancel_And_Reopen_Only_The_Marked_Installments_When_Called_Twice()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-settle");
        var fixture = world.Fixture;
        var owner = world.Owner;
        var ids = await CreateScheduleAsync(owner, world.DebtId, 1, [(800m, 50m), (800m, 50m), (800m, 50m), (800m, 50m)]);
        ExpectOk(await AdjustAsync(owner, world.DebtId, ids[1], AdjustBody(150m, 20m, "Rate change")), "adjust");
        ExpectOk(await RecordAsync(owner, world.DebtId, Guid.NewGuid(), CreateBody(world.AccountId, installmentId: ids[0])),
            "confirm the first installment");
        var ordinaryCancelled = await SeedPeriodAsync(fixture, owner.UserId, row =>
        {
            AsDebtInstallment(row, world.DebtId, 1, 9);
            row.Status = ExpectedTransactionStatus.Cancelled;
            row.AdjustmentReason = "Entered by mistake";
        });
        var confirmedBefore = await RowSnapshotAsync(fixture, "expected_transactions", ids[0]);
        var ordinaryBefore = await RowSnapshotAsync(fixture, "expected_transactions", ordinaryCancelled);

        // Act
        var settle = await SettleAsync(owner, world.DebtId);
        var afterSettle = await TablesSnapshotAsync(fixture);
        var settleAgain = await SettleAsync(owner, world.DebtId);
        var afterSettleAgain = await TablesSnapshotAsync(fixture);
        var settledRows = await PeriodsOfAsync(fixture, world.DebtId, owner.UserId);
        var restore = await RestoreAsync(owner, world.DebtId);
        var afterRestore = await TablesSnapshotAsync(fixture);
        var restoreAgain = await RestoreAsync(owner, world.DebtId);
        var afterRestoreAgain = await TablesSnapshotAsync(fixture);
        var restoredRows = await PeriodsOfAsync(fixture, world.DebtId, owner.UserId);

        // Assert
        ExpectOk(settle, "settle");
        ExpectOk(settleAgain, "settle repeated");
        afterSettleAgain.Should().Be(afterSettle);
        foreach (var id in ids.Skip(1))
        {
            var row = settledRows.Single(period => period.Id == id);
            row.Status.Should().Be(ExpectedTransactionStatus.Cancelled);
            row.CancelledBySettlement.Should().BeTrue();
        }

        settledRows.Single(period => period.Id == ids[1]).AdjustmentReason.Should().Be("Rate change");
        settledRows.Single(period => period.Id == ids[2]).AdjustmentReason.Should().BeNull();
        ExpectOk(restore, "restore");
        ExpectOk(restoreAgain, "restore repeated");
        afterRestoreAgain.Should().Be(afterRestore);
        foreach (var id in ids.Skip(1))
        {
            var row = restoredRows.Single(period => period.Id == id);
            row.Status.Should().Be(ExpectedTransactionStatus.Pending);
            row.CancelledBySettlement.Should().BeFalse();
            row.ProcessedAt.Should().BeNull();
        }

        var adjusted = restoredRows.Single(period => period.Id == ids[1]);
        adjusted.PrincipalAmount.Should().Be(150m);
        adjusted.InterestAmount.Should().Be(20m);
        adjusted.ExpectedAmount.Should().Be(170m);
        adjusted.AdjustmentReason.Should().Be("Rate change");
        (await RowSnapshotAsync(fixture, "expected_transactions", ids[0])).Should().Be(confirmedBefore);
        (await RowSnapshotAsync(fixture, "expected_transactions", ordinaryCancelled)).Should().Be(ordinaryBefore);
    }

    /// <summary>
    ///     (EN) Labels reach the pending installments and the ones cancelled by settlement, never a processed one; an
    ///     installment restored afterwards carries the new label; sending the labels again changes nothing.<br />
    ///     (VI) Nhãn chạm tới các kỳ chờ và kỳ bị hủy do tất toán, không bao giờ chạm kỳ đã xử lý; kỳ được khôi phục sau đó
    ///     mang nhãn mới; gửi lại nhãn không đổi gì.
    /// </summary>
    [Fact]
    public async Task Labels_Should_Reach_Pending_And_Settlement_Cancelled_Installments_And_Survive_A_Restore()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-labels");
        var fixture = world.Fixture;
        var owner = world.Owner;
        var first = await CreateScheduleAsync(owner, world.DebtId, 1, [(800m, 50m), (800m, 50m), (800m, 50m), (800m, 50m)]);
        ExpectOk(await RecordAsync(owner, world.DebtId, Guid.NewGuid(), CreateBody(world.AccountId, installmentId: first[0])),
            "confirm the first installment");
        ExpectOk(await SettleAsync(owner, world.DebtId), "settle");
        var second = await CreateScheduleAsync(owner, world.DebtId, 2, [(500m, 25m), (500m, 25m)]);
        var confirmedBefore = await RowSnapshotAsync(fixture, "expected_transactions", first[0]);

        // Act
        var labels = await LabelsAsync(owner, world.DebtId, "Renamed loan", "Another bank");
        var afterLabels = await TablesSnapshotAsync(fixture);
        var again = await LabelsAsync(owner, world.DebtId, "Renamed loan", "Another bank");
        var afterAgain = await TablesSnapshotAsync(fixture);
        var restore = await RestoreAsync(owner, world.DebtId);
        var rows = await PeriodsOfAsync(fixture, world.DebtId, owner.UserId);

        // Assert
        ExpectOk(labels, "labels");
        ExpectOk(again, "labels repeated");
        afterAgain.Should().Be(afterLabels);
        ExpectOk(restore, "restore");
        (await RowSnapshotAsync(fixture, "expected_transactions", first[0])).Should().Be(confirmedBefore);
        foreach (var id in first.Skip(1).Concat(second))
        {
            var row = rows.Single(period => period.Id == id);
            row.DebtName.Should().Be("Renamed loan");
            row.DebtCounterparty.Should().Be("Another bank");
        }

        rows.Single(period => period.Id == first[0]).DebtName.Should().Be("Car loan");
        first.Skip(1).Should().OnlyContain(id =>
            rows.Single(period => period.Id == id).Status == ExpectedTransactionStatus.Pending);
    }

    // ------------------------------------------------------------------ schedule

    /// <summary>
    ///     (EN) A twelve-month schedule that starts on the 31st lands on each month end without drifting, writes pending
    ///     installments of the debt on the side of the direction, and is read back by the installments endpoint; a lend
    ///     schedule over a leap day keeps the 29th and uses the income side.<br />
    ///     (VI) Lịch mười hai tháng bắt đầu ngày 31 rơi đúng cuối mỗi tháng mà không trôi, ghi các kỳ chờ của khoản đúng phía
    ///     của chiều, và đọc lại được qua endpoint kỳ; lịch cho vay qua ngày nhuận giữ ngày 29 và dùng phía thu.
    /// </summary>
    [Fact]
    public async Task Schedule_Should_Anchor_On_The_31st_Over_12_Months_And_Keep_The_Leap_Day()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-schedule-anchor");
        var lentDebt = Guid.NewGuid();

        // Act
        var borrowed = await ScheduleAsync(world.Owner, world.DebtId, 1, ScheduleBody(Parts(12)));
        var lent = await ScheduleAsync(world.Owner, lentDebt, 1,
            ScheduleBody(Parts(3), direction: "lend", firstDueDate: "2027-12-31"));
        var read = await InstallmentsAsync(world.Owner, world.DebtId);

        // Assert
        ExpectOk(borrowed, "borrow schedule");
        ExpectOk(lent, "lend schedule");
        ExpectOk(read, "read installments");
        borrowed.Json.GetProperty("version").GetInt32().Should().Be(1);
        borrowed.Json.GetProperty("installments").EnumerateArray()
            .Select(item => item.GetProperty("dueDate").GetString()).Should().Equal(MonthEnds);
        var rows = await PeriodsOfAsync(world.Fixture, world.DebtId, world.Owner.UserId);
        rows.OrderBy(row => row.DebtInstallmentNo).Select(row => row.ExpectedDate.Date)
            .Should().Equal(MonthEnds.Select(date => DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)));
        rows.Select(row => row.DebtInstallmentNo).Should().Equal(Enumerable.Range(1, 12).Cast<int?>());
        rows.Should().OnlyContain(row =>
            row.TransactionType == RecurringTransactionType.Expense && row.Status == ExpectedTransactionStatus.Pending &&
            row.Category == "Debt" && row.AccountId == null && row.DebtScheduleVersion == 1 &&
            row.PrincipalAmount == 100m && row.InterestAmount == 10m && row.ExpectedAmount == 110m);
        read.Json.EnumerateArray().Select(item => item.GetProperty("id").GetGuid())
            .Should().BeEquivalentTo(rows.Select(row => row.Id));
        var lentRows = await PeriodsOfAsync(world.Fixture, lentDebt, world.Owner.UserId);
        lentRows.OrderBy(row => row.DebtInstallmentNo).Select(row => row.ExpectedDate.Date).Should().Equal(
            new DateTime(2027, 12, 31), new DateTime(2028, 1, 31), new DateTime(2028, 2, 29));
        lentRows.Should().OnlyContain(row => row.TransactionType == RecurringTransactionType.Income);
    }

    /// <summary>
    ///     (EN) Sending a version again with the same installments, first date and amounts answers the stored schedule; a
    ///     different label or counterparty still does; a different amount, first date or count is 409; an adjusted
    ///     installment is compared by its original amounts; a version below the highest without rows is 409; and none of
    ///     it changes a row.<br />
    ///     (VI) Gửi lại version với cùng số kỳ, ngày đầu và số tiền trả lịch đã lưu; nhãn hay đối tác khác vẫn như vậy; số
    ///     tiền, ngày đầu hay số kỳ khác là 409; kỳ đã chỉnh được so theo số tiền gốc; version thấp hơn cao nhất mà không có
    ///     row là 409; và không điều nào đổi row nào.
    /// </summary>
    [Fact]
    public async Task Schedule_Should_Replay_The_Same_Version_And_Return_409_When_The_Payload_Differs()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-schedule-replay");
        var fixture = world.Fixture;
        var owner = world.Owner;
        (decimal Principal, decimal Interest)[] parts = [(100m, 10m), (200m, 20m), (300m, 30m)];
        var ids = await CreateScheduleAsync(owner, world.DebtId, 1, parts);
        var stored = await TablesSnapshotAsync(fixture);

        // Act
        var same = await ScheduleAsync(owner, world.DebtId, 1, ScheduleBody(parts));
        var relabelled = await ScheduleAsync(owner, world.DebtId, 1,
            ScheduleBody(parts, debtName: "Renamed loan", counterparty: "Another bank"));
        var differentAmount = await ScheduleAsync(owner, world.DebtId, 1,
            ScheduleBody([(100m, 10m), (201m, 20m), (300m, 30m)]));
        var differentDate = await ScheduleAsync(owner, world.DebtId, 1, ScheduleBody(parts, firstDueDate: "2026-01-30"));
        var differentCount = await ScheduleAsync(owner, world.DebtId, 1, ScheduleBody([(100m, 10m), (200m, 20m)]));
        var afterReplays = await TablesSnapshotAsync(fixture);
        ExpectOk(await AdjustAsync(owner, world.DebtId, ids[1], AdjustBody(250m, 25m, "Rate change")), "adjust");
        var original = await ScheduleAsync(owner, world.DebtId, 1, ScheduleBody(parts));
        var adjustedPayload = await ScheduleAsync(owner, world.DebtId, 1,
            ScheduleBody([(100m, 10m), (250m, 25m), (300m, 30m)]));
        ExpectOk(await ScheduleAsync(owner, world.DebtId, 3, ScheduleBody([(500m, 25m), (500m, 25m)])), "version 3");
        var belowHighest = await ScheduleAsync(owner, world.DebtId, 2, ScheduleBody([(500m, 25m), (500m, 25m)]));

        // Assert
        ExpectOk(same, "same payload");
        InstallmentIds(same).Should().BeEquivalentTo(ids);
        ExpectOk(relabelled, "different labels");
        InstallmentIds(relabelled).Should().BeEquivalentTo(ids);
        foreach (var (name, reply) in new[]
                 {
                     ("different amount", differentAmount), ("different first date", differentDate),
                     ("different count", differentCount)
                 })
            ExpectError(reply, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtScheduleVersionConflict, name);
        afterReplays.Should().Be(stored, "a replay or a conflict writes nothing, not even the labels");
        ExpectOk(original, "original amounts of an adjusted installment");
        ExpectError(adjustedPayload, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtScheduleVersionConflict,
            "adjusted amounts");
        ExpectError(belowHighest, HttpStatusCode.Conflict, CoreFinanceErrorCodes.DebtScheduleVersionConflict,
            "version below the highest");
    }

    /// <summary>
    ///     (EN) A rejected schedule leaves the previous one alone: one bad installment out of twelve answers 400 with a
    ///     message and no installment of the new version. A valid replacement then removes only the pending installments,
    ///     numbers the new ones after the processed one, and leaves the confirmed installment untouched; an empty list
    ///     removes only the pending ones, answers an empty schedule, and is accepted twice.<br />
    ///     (VI) Lịch bị từ chối không đụng tới lịch trước: một kỳ sai trong mười hai kỳ trả 400 kèm message và không kỳ nào
    ///     của version mới. Lịch thay thế hợp lệ sau đó chỉ gỡ các kỳ chờ, đánh số kỳ mới sau kỳ đã xử lý, và để nguyên kỳ đã
    ///     xác nhận; danh sách rỗng chỉ gỡ các kỳ chờ, trả lịch rỗng, và được nhận hai lần.
    /// </summary>
    [Fact]
    public async Task Schedule_Should_Replace_Only_Pending_Installments_And_Continue_The_Numbering_After_Processed_Ones()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-schedule-replace");
        var fixture = world.Fixture;
        var owner = world.Owner;
        var first = await CreateScheduleAsync(owner, world.DebtId, 1, [(100m, 10m), (100m, 10m), (100m, 10m)]);
        ExpectOk(await RecordAsync(owner, world.DebtId, Guid.NewGuid(), CreateBody(world.AccountId, installmentId: first[0],
            principal: 100m, interest: 10m)), "confirm the first installment");
        var confirmedBefore = await RowSnapshotAsync(fixture, "expected_transactions", first[0]);
        var badParts = Parts(12)
            .Select((part, index) => index == 7 ? (Principal: part.Principal, Interest: -1m) : part).ToArray();
        var beforeBad = await TablesSnapshotAsync(fixture);

        // Act
        var bad = await ScheduleAsync(owner, world.DebtId, 2, ScheduleBody(badParts));
        var afterBad = await TablesSnapshotAsync(fixture);
        var replaced = await ScheduleAsync(owner, world.DebtId, 2, ScheduleBody(Parts(3)));
        var rowsAfterReplace = await PeriodsOfAsync(fixture, world.DebtId, owner.UserId);
        var empty = await ScheduleAsync(owner, world.DebtId, 3, ScheduleBody([], firstDueDate: null));
        var emptyAgain = await ScheduleAsync(owner, world.DebtId, 3, ScheduleBody([], firstDueDate: null));
        var rowsAfterEmpty = await PeriodsOfAsync(fixture, world.DebtId, owner.UserId);

        // Assert
        ExpectError(bad, HttpStatusCode.BadRequest, CoreFinanceErrorCodes.InvalidRequest, "one bad installment");
        bad.Json.GetProperty("message").GetString().Should().NotBeNullOrWhiteSpace();
        afterBad.Should().Be(beforeBad, "one bad installment rejects the whole schedule");
        ExpectOk(replaced, "replacement");
        rowsAfterReplace.Where(row => row.DebtScheduleVersion == 2).Select(row => row.DebtInstallmentNo)
            .Should().Equal(2, 3, 4);
        rowsAfterReplace.Where(row => row.DebtScheduleVersion == 1 && row.Id != first[0]).Should()
            .OnlyContain(row => row.IsDeleted != null);
        rowsAfterReplace.Single(row => row.Id == first[0]).Status.Should().Be(ExpectedTransactionStatus.Confirmed);
        ExpectOk(empty, "empty schedule");
        ExpectOk(emptyAgain, "empty schedule repeated");
        empty.Json.GetProperty("installments").GetArrayLength().Should().Be(0);
        rowsAfterEmpty.Where(row => row.DebtScheduleVersion == 2).Should().OnlyContain(row => row.IsDeleted != null);
        rowsAfterEmpty.Should().NotContain(row => row.DebtScheduleVersion == 3);
        (await RowSnapshotAsync(fixture, "expected_transactions", first[0])).Should().Be(confirmedBefore);
    }

    /// <summary>
    ///     (EN) One installment and 2400 installments are accepted and stored whole, while 2401 answers 400 and writes
    ///     nothing.<br />
    ///     (VI) Một kỳ và 2400 kỳ được nhận và lưu đủ, còn 2401 kỳ trả 400 và không ghi gì.
    /// </summary>
    [Fact]
    public async Task Schedule_Should_Accept_1_And_2400_Installments_And_Reject_2401_Without_Writing()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-schedule-limits");
        var largeDebt = Guid.NewGuid();
        var rejectedDebt = Guid.NewGuid();

        // Act
        var one = await ScheduleAsync(world.Owner, world.DebtId, 1, ScheduleBody(Parts(1)));
        var large = await ScheduleAsync(world.Owner, largeDebt, 1, ScheduleBody(Parts(2400)));
        var tooMany = await ScheduleAsync(world.Owner, rejectedDebt, 1, ScheduleBody(Parts(2401)));
        var read = await InstallmentsAsync(world.Owner, largeDebt);

        // Assert
        ExpectOk(one, "one installment");
        ExpectOk(large, "2400 installments");
        (await PeriodsOfAsync(world.Fixture, largeDebt, world.Owner.UserId)).Should().HaveCount(2400);
        ExpectOk(read, "read 2400 installments");
        read.Json.GetArrayLength().Should().Be(2400);
        ExpectError(tooMany, HttpStatusCode.BadRequest, CoreFinanceErrorCodes.InvalidRequest, "2401 installments");
        (await PeriodsOfAsync(world.Fixture, rejectedDebt, world.Owner.UserId)).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ adjustment

    /// <summary>
    ///     (EN) An adjustment needs a reason of 1 to 500 characters and a positive total, answers 404 for an installment
    ///     of another debt or owner even with a bad body, 409 for one that is no longer pending, and writes nothing in
    ///     any of those cases; a good adjustment keeps the amounts of before the first adjustment through the next one.<br />
    ///     (VI) Chỉnh kỳ cần lý do từ 1 đến 500 ký tự và tổng dương, trả 404 với kỳ của khoản hay owner khác kể cả khi body
    ///     sai, 409 với kỳ không còn chờ, và không ghi gì ở mọi trường hợp đó; lần chỉnh tốt giữ số trước lần chỉnh đầu qua
    ///     lần chỉnh sau.
    /// </summary>
    [Fact]
    public async Task Adjust_Should_Check_The_Installment_Before_The_Body_And_Keep_The_Original_Amounts()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-adjust");
        var fixture = world.Fixture;
        var owner = world.Owner;
        var other = await world.OtherOwnerAsync("debt-adjust-other");
        var otherDebt = Guid.NewGuid();
        var ids = await CreateScheduleAsync(owner, world.DebtId, 1, [(800m, 50m), (800m, 50m)]);
        var ofOtherDebt = (await CreateScheduleAsync(owner, otherDebt, 1, [(800m, 50m)]))[0];
        var ofOtherOwner = (await CreateScheduleAsync(other, world.DebtId, 1, [(800m, 50m)]))[0];
        ExpectOk(await RecordAsync(owner, world.DebtId, Guid.NewGuid(), CreateBody(world.AccountId, installmentId: ids[1])),
            "confirm the second installment");
        var baseline = await TablesSnapshotAsync(fixture);
        var rejections = new List<(string Name, Guid Installment, object Body, HttpStatusCode Status, string Code)>
        {
            ("no reason", ids[0], AdjustBody(700m, 150m, null), HttpStatusCode.BadRequest, CoreFinanceErrorCodes.InvalidRequest),
            ("blank reason", ids[0], AdjustBody(700m, 150m, "   "), HttpStatusCode.BadRequest,
                CoreFinanceErrorCodes.InvalidRequest),
            ("reason of 501 characters", ids[0], AdjustBody(700m, 150m, new string('r', 501)), HttpStatusCode.BadRequest,
                CoreFinanceErrorCodes.InvalidRequest),
            ("both parts zero", ids[0], AdjustBody(0m, 0m, "Rate change"), HttpStatusCode.BadRequest,
                CoreFinanceErrorCodes.InvalidRequest),
            ("another debt with a bad body", ofOtherDebt, AdjustBody(0m, 0m, "Rate change"), HttpStatusCode.NotFound,
                CoreFinanceErrorCodes.DebtInstallmentNotFound),
            ("another owner with a bad body", ofOtherOwner, AdjustBody(0m, 0m, "Rate change"), HttpStatusCode.NotFound,
                CoreFinanceErrorCodes.DebtInstallmentNotFound),
            ("not pending", ids[1], AdjustBody(700m, 150m, "Rate change"), HttpStatusCode.Conflict,
                CoreFinanceErrorCodes.DebtInstallmentNotPending)
        };

        foreach (var (name, installmentId, body, status, code) in rejections)
        {
            // Act
            var rejected = await AdjustAsync(owner, world.DebtId, installmentId, body);

            // Assert
            ExpectError(rejected, status, code, name);
            (await TablesSnapshotAsync(fixture)).Should().Be(baseline, name);
        }

        var first = await AdjustAsync(owner, world.DebtId, ids[0], AdjustBody(700m, 200m, "Rate change"));
        var second = await AdjustAsync(owner, world.DebtId, ids[0], AdjustBody(650m, 300m, "Second change"));

        ExpectOk(first, "first adjustment");
        first.Json.GetProperty("principal").GetDecimal().Should().Be(700m);
        first.Json.GetProperty("interest").GetDecimal().Should().Be(200m);
        first.Json.GetProperty("amount").GetDecimal().Should().Be(900m);
        first.Json.GetProperty("isAdjusted").GetBoolean().Should().BeTrue();
        first.Json.GetProperty("adjustmentReason").GetString().Should().Be("Rate change");
        first.Json.GetProperty("originalPrincipal").GetDecimal().Should().Be(800m);
        first.Json.GetProperty("originalInterest").GetDecimal().Should().Be(50m);
        ExpectOk(second, "second adjustment");
        var row = await PeriodAsync(fixture, ids[0]);
        row.PrincipalAmount.Should().Be(650m);
        row.InterestAmount.Should().Be(300m);
        row.ExpectedAmount.Should().Be(950m);
        row.OriginalPrincipalAmount.Should().Be(800m);
        row.OriginalInterestAmount.Should().Be(50m);
        row.AdjustmentReason.Should().Be("Second change");
        row.Status.Should().Be(ExpectedTransactionStatus.Pending);
    }

    /// <summary>
    ///     (EN) An adjustment that loses a race with another writer of the same installment answers 409 with the
    ///     concurrency code and changes nothing of the installment: the other writer's change stays and the original
    ///     amounts are untouched.<br />
    ///     (VI) Chỉnh kỳ thua cuộc đua với bên ghi khác cùng kỳ trả 409 với mã đồng thời và không đổi gì của kỳ: thay đổi của
    ///     bên kia còn nguyên và số tiền gốc không đổi.
    /// </summary>
    [Fact]
    public async Task Adjust_Should_Return_409_And_Keep_The_Other_Writers_Change_When_The_Row_Version_Is_Stale()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-adjust-xmin");
        var installmentId = (await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m)]))[0];
        await using var barrier = await RowBarrier.HoldAsync(world.Fixture, "expected_transactions", installmentId);
        Task<Reply>? request = null;
        Reply reply;

        // Act
        try
        {
            request = AdjustAsync(world.Owner, world.DebtId, installmentId, AdjustBody(700m, 200m, "Rate change"));
            await WaitForBlockedUpdateAsync(world.Fixture, "expected_transactions", barrier.ProcessId, request);
            await barrier.ChangeAndCommitAsync(
                "UPDATE expected_transactions SET notes = 'Changed by another writer' WHERE id = @id", installmentId);
            reply = await request.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch
        {
            await barrier.ReleaseAsync();
            if (request != null)
            {
                try
                {
                    await request.WaitAsync(TimeSpan.FromSeconds(30));
                }
                catch
                {
                    // Keep the barrier or assertion failure after giving the real request a chance to unwind.
                }
            }

            throw;
        }

        // Assert
        ExpectError(reply, HttpStatusCode.Conflict, CoreFinanceErrorCodes.ConcurrencyConflict, "stale adjustment");
        var row = await PeriodAsync(world.Fixture, installmentId);
        row.Notes.Should().Be("Changed by another writer");
        row.PrincipalAmount.Should().Be(800m);
        row.InterestAmount.Should().Be(50m);
        row.IsAdjusted.Should().BeFalse();
        row.AdjustmentReason.Should().BeNull();
    }

    // ------------------------------------------------------------------ reminders, forecast and the worker

    /// <summary>
    ///     (EN) A debt installment due within the week appears in the reminders with the debt name and counterparty and
    ///     in the cash flow forecast; it disappears after settle, close and delete, and reappears after restore.<br />
    ///     (VI) Kỳ nợ đến hạn trong tuần hiện trong nhắc hạn kèm tên khoản và đối tác và trong dự báo dòng tiền; nó biến mất
    ///     sau tất toán, đóng và xóa, và hiện lại sau khôi phục.
    /// </summary>
    [Fact]
    public async Task Reminders_And_Forecast_Should_Show_Debt_Installments_Until_They_Are_Settled_Closed_Or_Deleted()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-reminders");
        var owner = world.Owner;
        var today = world.Fixture.Today;
        var due = Iso(today.AddDays(1));
        var debts = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var amounts = new[] { 100m, 200m, 400m };
        for (var index = 0; index < debts.Length; index++)
            ExpectOk(await ScheduleAsync(owner, debts[index], 1, ScheduleBody([(amounts[index] - 10m, 10m)],
                firstDueDate: due, debtName: $"Loan {index}", counterparty: $"Bank {index}")), $"schedule {index}");

        // Act
        var initial = await ReminderRowsAsync(owner);
        var initialForecast = await ForecastAsync(owner, today, today.AddDays(7));
        ExpectOk(await SettleAsync(owner, debts[0]), "settle");
        var afterSettle = (await ReminderRowsAsync(owner), await ForecastAsync(owner, today, today.AddDays(7)));
        ExpectOk(await CloseAsync(owner, debts[1]), "close");
        var afterClose = (await ReminderRowsAsync(owner), await ForecastAsync(owner, today, today.AddDays(7)));
        ExpectOk(await DeleteDebtAsync(owner, debts[2]), "delete");
        var afterDelete = (await ReminderRowsAsync(owner), await ForecastAsync(owner, today, today.AddDays(7)));
        ExpectOk(await RestoreAsync(owner, debts[0]), "restore");
        var afterRestore = (await ReminderRowsAsync(owner), await ForecastAsync(owner, today, today.AddDays(7)));

        // Assert
        initial.Should().HaveCount(3);
        for (var index = 0; index < debts.Length; index++)
        {
            var row = initial.Single(item => item.GetProperty("debtId").GetGuid() == debts[index]);
            row.GetProperty("debtName").GetString().Should().Be($"Loan {index}");
            row.GetProperty("debtCounterparty").GetString().Should().Be($"Bank {index}");
            row.GetProperty("expectedAmount").GetDecimal().Should().Be(amounts[index]);
        }

        initialForecast.Should().Be(-700m);
        afterSettle.Item1.Should().HaveCount(2);
        afterSettle.Item2.Should().Be(-600m);
        afterClose.Item1.Should().HaveCount(1);
        afterClose.Item2.Should().Be(-400m);
        afterDelete.Item1.Should().BeEmpty();
        afterDelete.Item2.Should().Be(0m);
        afterRestore.Item1.Should().ContainSingle().Which.GetProperty("debtId").GetGuid().Should().Be(debts[0]);
        afterRestore.Item2.Should().Be(-100m);
    }

    /// <summary>
    ///     (EN) The recurring generation worker creates the periods of an ordinary template and leaves debt installments
    ///     created through the API untouched, xmin included.<br />
    ///     (VI) Worker sinh định kỳ tạo các kỳ của mẫu thường và để nguyên các kỳ nợ tạo qua API, kể cả xmin.
    /// </summary>
    [Fact]
    public async Task Generation_Worker_Should_Not_Touch_Debt_Installments_Created_Through_The_Api()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-worker");
        var ids = await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m), (800m, 50m)],
            firstDueDate: Iso(world.Fixture.Today));
        var template = Template(world.Owner.UserId, world.Fixture.Today.AddDays(-2));
        await world.Fixture.WithOwnerAsync(world.Owner.UserId, async services =>
        {
            var database = services.GetRequiredService<CoreFinanceDbContext>();
            database.RecurringTransactionTemplates.Add(template);
            await database.SaveChangesAsync();
        });
        var before = new List<string?>();
        foreach (var id in ids) before.Add(await RowSnapshotAsync(world.Fixture, "expected_transactions", id));
        var worker = world.Fixture.Factory.Services.GetServices<IHostedService>()
            .OfType<RecurringTransactionGenerationService>().Single();

        // Act
        await worker.RunOnceAsync(CancellationToken.None);

        // Assert
        var generated = await world.Fixture.ReadAsync(db => db.ExpectedTransactions.IgnoreQueryFilters().AsNoTracking()
            .Where(period => period.RecurringTransactionTemplateId == template.Id).ToListAsync());
        generated.Should().NotBeEmpty("the worker ran for the ordinary template");
        generated.Should().OnlyContain(period => period.DebtId == null);
        for (var index = 0; index < ids.Count; index++)
            (await RowSnapshotAsync(world.Fixture, "expected_transactions", ids[index])).Should().Be(before[index]);
    }

    // ------------------------------------------------------------------ owner isolation, 401, log, calendar day

    /// <summary>
    ///     (EN) Two owners that use the same debt id and the same payment id each get their own rows: their schedules and
    ///     transactions stay apart, an adjustment of the other owner's installment answers 404, and settling or deleting
    ///     one owner's debt leaves the other's rows byte-identical.<br />
    ///     (VI) Hai owner dùng cùng id khoản và cùng id thanh toán mỗi người có row riêng: lịch và giao dịch tách biệt, chỉnh
    ///     kỳ của owner khác trả 404, và tất toán hay xóa khoản của một owner giữ các row của owner kia giống hệt từng byte.
    /// </summary>
    [Fact]
    public async Task Two_Owners_Should_Never_See_Each_Others_Rows_When_They_Use_The_Same_Debt_And_Payment_Ids()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-isolation-a");
        var fixture = world.Fixture;
        var ownerA = world.Owner;
        var ownerB = await world.OtherOwnerAsync("debt-isolation-b");
        var accountB = await CreateAccountAsync(ownerB, "Owner B account");
        var paymentId = Guid.NewGuid();
        var idsA = await CreateScheduleAsync(ownerA, world.DebtId, 1, [(800m, 50m), (800m, 50m), (800m, 50m)]);
        var idsB = await CreateScheduleAsync(ownerB, world.DebtId, 1, [(300m, 30m), (300m, 30m)]);
        var paymentA = await RecordAsync(ownerA, world.DebtId, paymentId, CreateBody(world.AccountId));
        var paymentB = await RecordAsync(ownerB, world.DebtId, paymentId, CreateBody(accountB, principal: 300m, interest: 30m));
        var rowsOfBBefore = await OwnerSnapshotAsync(fixture, ownerB.UserId);

        // Act
        var readA = await InstallmentsAsync(ownerA, world.DebtId);
        var readB = await InstallmentsAsync(ownerB, world.DebtId);
        var crossAdjust = await AdjustAsync(ownerB, world.DebtId, idsA[0], AdjustBody(700m, 150m, "Not mine"));
        ExpectOk(await SettleAsync(ownerA, world.DebtId), "settle by A");
        ExpectOk(await DeleteDebtAsync(ownerA, world.DebtId), "delete by A");

        // Assert
        ExpectOk(paymentA, "payment of A");
        ExpectOk(paymentB, "payment of B");
        paymentA.Json.GetProperty("transactionId").GetGuid().Should()
            .NotBe(paymentB.Json.GetProperty("transactionId").GetGuid());
        readA.Json.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Should().BeEquivalentTo(idsA);
        readB.Json.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Should().BeEquivalentTo(idsB);
        ExpectError(crossAdjust, HttpStatusCode.NotFound, CoreFinanceErrorCodes.DebtInstallmentNotFound, "cross adjust");
        (await OwnerSnapshotAsync(fixture, ownerB.UserId)).Should().Be(rowsOfBBefore);
        (await AllTransactionsAsync(fixture)).Count(row => row.DebtCreationRef == paymentId).Should().Be(2);
    }

    /// <summary>
    ///     (EN) Another owner that calls the read and write routes with the ids of a debt, its payment and its installments
    ///     reads nothing of it (404 for the disbursement and an installment, an empty list for the installments), finds
    ///     nothing to change on the write routes, and leaves every row of the first owner byte-identical, so a close by the
    ///     intruder locks no transaction.<br />
    ///     (VI) Owner khác gọi các route đọc và ghi với id của một khoản, thanh toán và kỳ của nó không đọc được gì (404 với
    ///     giải ngân và với kỳ, danh sách rỗng với các kỳ), không có gì để đổi ở các route ghi, và giữ mọi row của owner đầu
    ///     tiên giống hệt từng byte, nên đóng khoản bởi kẻ lạ không khóa giao dịch nào.
    /// </summary>
    [Fact]
    public async Task Another_Owner_Should_Read_Nothing_And_Change_Nothing_When_It_Calls_The_Routes_With_The_Ids_Of_A_Debt()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-foreign-routes-owner");
        var fixture = world.Fixture;
        var intruder = await world.OtherOwnerAsync("debt-foreign-routes-intruder");
        var installments = await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m), (800m, 50m)]);
        ExpectOk(await DisburseAsync(world.Owner, world.DebtId, DisbursementCreateBody(world.AccountId)), "disbursement");
        var paymentId = Guid.NewGuid();
        ExpectOk(await RecordAsync(world.Owner, world.DebtId, paymentId,
            CreateBody(world.AccountId, installmentId: installments[0])), "payment");
        var before = await OwnerSnapshotAsync(fixture, world.Owner.UserId);

        // Act
        var readDisbursement = await ReplyAsync(intruder.Http.GetAsync($"{Debt(world.DebtId)}/disbursement"));
        var readInstallments = await InstallmentsAsync(intruder, world.DebtId);
        var adjust = await AdjustAsync(intruder, world.DebtId, installments[1], AdjustBody(700m, 150m, "Not mine"));
        var writes = new[]
        {
            ("release", await ReleaseAsync(intruder, world.DebtId, paymentId)),
            ("close", await CloseAsync(intruder, world.DebtId)),
            ("settle", await SettleAsync(intruder, world.DebtId)),
            ("restore", await RestoreAsync(intruder, world.DebtId)),
            ("labels", await LabelsAsync(intruder, world.DebtId, "Hijacked", "Hijacker")),
            ("delete", await DeleteDebtAsync(intruder, world.DebtId))
        };
        var ownerReads = await InstallmentsAsync(world.Owner, world.DebtId);

        // Assert
        ExpectError(readDisbursement, HttpStatusCode.NotFound, CoreFinanceErrorCodes.DebtDisbursementNotFound,
            "foreign read of the disbursement");
        ExpectOk(readInstallments, "foreign read of the installments");
        readInstallments.Json.ValueKind.Should().Be(JsonValueKind.Array);
        readInstallments.Json.GetArrayLength().Should().Be(0);
        ExpectError(adjust, HttpStatusCode.NotFound, CoreFinanceErrorCodes.DebtInstallmentNotFound, "foreign adjustment");
        foreach (var (name, reply) in writes) ExpectOk(reply, $"foreign {name} finds nothing of its own to change");
        (await OwnerSnapshotAsync(fixture, world.Owner.UserId)).Should().Be(before);
        ownerReads.Json.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Should()
            .BeEquivalentTo(installments, "the owner still reads its own installments");
    }

    /// <summary>
    ///     (EN) The payment and installment routes of one debt answer 404 and change nothing when they are given the id of
    ///     a payment or installment that belongs to another debt of the same owner: recording or releasing the payment and
    ///     adjusting the installment through the wrong debt.<br />
    ///     (VI) Các route thanh toán và kỳ của một khoản trả 404 và không đổi gì khi nhận id thanh toán hay kỳ thuộc khoản khác
    ///     của cùng owner: ghi nhận hay release thanh toán và chỉnh kỳ qua sai khoản.
    /// </summary>
    [Fact]
    public async Task Payment_And_Installment_Routes_Should_Return_404_And_Change_Nothing_When_The_Ids_Belong_To_Another_Debt()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-wrong-debt-routes");
        var otherDebt = Guid.NewGuid();
        var installmentId = (await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m)]))[0];
        var paymentId = Guid.NewGuid();
        ExpectOk(await RecordAsync(world.Owner, world.DebtId, paymentId,
            CreateBody(world.AccountId, installmentId: installmentId)), "payment");
        var before = await TablesSnapshotAsync(world.Fixture);

        // Act
        var record = await RecordAsync(world.Owner, otherDebt, paymentId, CreateBody(world.AccountId));
        var release = await ReleaseAsync(world.Owner, otherDebt, paymentId);
        var adjust = await AdjustAsync(world.Owner, otherDebt, installmentId, AdjustBody(700m, 150m, "Wrong debt"));

        // Assert
        ExpectError(record, HttpStatusCode.NotFound, CoreFinanceErrorCodes.DebtPaymentNotFound, "record through another debt");
        ExpectError(release, HttpStatusCode.NotFound, CoreFinanceErrorCodes.DebtPaymentNotFound, "release through another debt");
        ExpectError(adjust, HttpStatusCode.NotFound, CoreFinanceErrorCodes.DebtInstallmentNotFound,
            "adjustment through another debt");
        (await TablesSnapshotAsync(world.Fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) Every route answers 401 without a token, whatever the ids, and changes no row of the owner whose ids are
    ///     used.<br />
    ///     (VI) Mọi route trả 401 khi không có token, dù id là gì, và không đổi row nào của owner có các id được dùng.
    /// </summary>
    [Fact]
    public async Task Every_Route_Should_Return_401_And_Change_Nothing_When_No_Token_Is_Sent()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-anonymous");
        var installmentId = (await CreateScheduleAsync(world.Owner, world.DebtId, 1, [(800m, 50m)]))[0];
        var paymentId = Guid.NewGuid();
        ExpectOk(await RecordAsync(world.Owner, world.DebtId, paymentId,
            CreateBody(world.AccountId, installmentId: installmentId)), "record");
        var before = await TablesSnapshotAsync(world.Fixture);
        using var anonymous = NewClient(world.Fixture);
        var debt = Debt(world.DebtId);
        var calls = new (string Name, Func<Task<HttpResponseMessage>> Send)[]
        {
            ("record", () => PostJsonAsync(anonymous, $"{debt}/payments/{paymentId}/record", CreateBody(world.AccountId))),
            ("release", () => PostJsonAsync(anonymous, $"{debt}/payments/{paymentId}/release")),
            ("disbursement", () => PostJsonAsync(anonymous, $"{debt}/disbursement", DisbursementCreateBody(world.AccountId))),
            ("read disbursement", () => anonymous.GetAsync($"{debt}/disbursement")),
            ("delete", () => anonymous.DeleteAsync(debt)),
            ("close", () => PostJsonAsync(anonymous, $"{debt}/close")),
            ("settle", () => PostJsonAsync(anonymous, $"{debt}/settle")),
            ("restore", () => PostJsonAsync(anonymous, $"{debt}/restore")),
            ("labels", () => anonymous.PutAsync($"{debt}/labels", JsonBody(new { debtName = "Hijacked", debtCounterparty = "X" }))),
            ("schedule", () => PostJsonAsync(anonymous, $"{debt}/schedules/2", ScheduleBody([]))),
            ("adjust", () => anonymous.PutAsync($"{debt}/installments/{installmentId}",
                JsonBody(AdjustBody(1m, 1m, "Hijacked")))),
            ("read installments", () => anonymous.GetAsync($"{debt}/installments"))
        };

        foreach (var (name, send) in calls)
        {
            // Act
            var reply = await ReplyAsync(send());

            // Assert
            reply.Status.Should().Be(HttpStatusCode.Unauthorized, name);
        }

        (await TablesSnapshotAsync(world.Fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) The host log of a request never contains the bearer value: a host whose every log line is captured, whatever
    ///     its category and level, writes lines of that very request and of its authentication, and none of them carries the
    ///     token or its signature.<br />
    ///     (VI) Log host của một request không bao giờ chứa giá trị bearer: host được bắt mọi dòng log, bất kể category và mức,
    ///     ghi các dòng của chính request đó và của bước xác thực, và không dòng nào mang token hay chữ ký của nó.
    /// </summary>
    [Fact]
    public async Task Host_Log_Should_Never_Contain_The_Bearer_Value_When_A_Debt_Request_Is_Served()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var token = await fixture.LoginTokenAsync("debt-log");
        var requestPath = $"{Debt(Guid.NewGuid())}/installments";
        var capture = new LogCapture();

        // Act: the production logger is process-wide, so hosts of other tests would write into it and close it. This host
        // gets its own factory, and nothing it logs reaches the console.
        await using (var logged = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                         services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(_ => LoggerFactory.Create(logging =>
                             logging.SetMinimumLevel(LogLevel.Trace).AddProvider(capture)))))))
        {
            using var http = logged.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
            using var caller = new Caller(http, BackendFinanceClient.Authenticate(http, token));
            var reply = await ReplyAsync(caller.Http.GetAsync(requestPath));
            // The status itself is not the subject: a validated token and a served route is all the capture needs.
            reply.Status.Should().NotBe(HttpStatusCode.Unauthorized, "the bearer must be accepted for the request to be logged");
            ((int)reply.Status).Should().BeLessThan(500);
        }

        // Assert: the comparison is a boolean so a failure never prints the log or the token.
        var log = capture.Text;
        log.Contains(requestPath, StringComparison.Ordinal).Should()
            .BeTrue("the capture must hold a line of the request it is checking");
        log.Contains("JwtBearerEvents", StringComparison.Ordinal).Should()
            .BeTrue("the capture must hold a line of the authentication that reads the bearer");
        log.Contains(token, StringComparison.Ordinal).Should().BeFalse("the bearer value must never be logged");
        log.Contains(token.Split('.')[^1], StringComparison.Ordinal).Should()
            .BeFalse("the token signature must never be logged");
    }

    /// <summary>
    ///     (EN) The payment date is a calendar day in UTC+7 that survives the round trip: a created payment is stored at
    ///     midnight of its day and reads back the same day, and a linked transaction at 23:30 or at 00:30 of the next
    ///     day reports its own day, for a payment and for a disbursement.<br />
    ///     (VI) Ngày thanh toán là ngày lịch UTC+7 giữ nguyên qua vòng ghi rồi đọc: thanh toán tạo mới được lưu lúc nửa đêm
    ///     của ngày đó và đọc lại đúng ngày, và giao dịch liên kết lúc 23:30 hoặc 00:30 ngày hôm sau báo đúng ngày của nó, cho
    ///     cả thanh toán lẫn giải ngân.
    /// </summary>
    [Fact]
    public async Task Payment_Date_Should_Round_Trip_As_The_Calendar_Day_Around_Midnight()
    {
        // Arrange
        await using var world = await World.StartAsync("debt-calendar");
        var late = await SeedTransactionAsync(world.Fixture, world.Owner.UserId, world.AccountId, 850m, 0m,
            new DateTime(2026, 11, 23, 23, 30, 0));
        var early = await SeedTransactionAsync(world.Fixture, world.Owner.UserId, world.AccountId, 850m, 0m,
            new DateTime(2026, 11, 24, 0, 30, 0));
        var lateReceipt = await SeedTransactionAsync(world.Fixture, world.Owner.UserId, world.AccountId, 0m, 5000m,
            new DateTime(2026, 11, 23, 23, 30, 0));
        var earlyReceipt = await SeedTransactionAsync(world.Fixture, world.Owner.UserId, world.AccountId, 0m, 5000m,
            new DateTime(2026, 11, 24, 0, 30, 0));
        var lateDebt = Guid.NewGuid();
        var earlyDebt = Guid.NewGuid();

        // Act
        var created = new List<(string Day, Reply Reply)>();
        foreach (var day in new[] { "2026-11-23", "2026-12-31", "2027-01-01" })
            created.Add((day, await RecordAsync(world.Owner, world.DebtId, Guid.NewGuid(),
                CreateBody(world.AccountId, paymentDate: day))));
        var linkedLate = await RecordAsync(world.Owner, world.DebtId, Guid.NewGuid(), LinkBody(late));
        var linkedEarly = await RecordAsync(world.Owner, world.DebtId, Guid.NewGuid(), LinkBody(early));
        ExpectOk(await DisburseAsync(world.Owner, lateDebt, DisbursementLinkBody(lateReceipt, 5000m)), "late receipt");
        ExpectOk(await DisburseAsync(world.Owner, earlyDebt, DisbursementLinkBody(earlyReceipt, 5000m)), "early receipt");
        var readLate = await ReplyAsync(world.Owner.Http.GetAsync($"{Debt(lateDebt)}/disbursement"));
        var readEarly = await ReplyAsync(world.Owner.Http.GetAsync($"{Debt(earlyDebt)}/disbursement"));

        // Assert
        foreach (var (day, reply) in created)
        {
            ExpectOk(reply, $"create on {day}");
            reply.Json.GetProperty("paymentDate").GetString().Should().Be(day);
            var stored = await TransactionAsync(world.Fixture, reply.Json.GetProperty("transactionId").GetGuid());
            stored.TransactionDate.Should().Be(DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        ExpectOk(linkedLate, "link at 23:30");
        linkedLate.Json.GetProperty("paymentDate").GetString().Should().Be("2026-11-23");
        ExpectOk(linkedEarly, "link at 00:30");
        linkedEarly.Json.GetProperty("paymentDate").GetString().Should().Be("2026-11-24");
        readLate.Json.GetProperty("date").GetString().Should().Be("2026-11-23");
        readEarly.Json.GetProperty("date").GetString().Should().Be("2026-11-24");
    }

    // ------------------------------------------------------------------ calls

    private static string Debt(Guid debtId) => $"{InternalRoute}/{debtId}";

    private static Task<Reply> RecordAsync(Caller caller, Guid debtId, Guid paymentId, object body) =>
        ReplyAsync(PostJsonAsync(caller.Http, $"{Debt(debtId)}/payments/{paymentId}/record", body));

    private static Task<Reply> ReleaseAsync(Caller caller, Guid debtId, Guid paymentId) =>
        ReplyAsync(PostJsonAsync(caller.Http, $"{Debt(debtId)}/payments/{paymentId}/release"));

    private static Task<Reply> DisburseAsync(Caller caller, Guid debtId, object body) =>
        ReplyAsync(PostJsonAsync(caller.Http, $"{Debt(debtId)}/disbursement", body));

    private static Task<Reply> DeleteDebtAsync(Caller caller, Guid debtId) => ReplyAsync(caller.Http.DeleteAsync(Debt(debtId)));

    private static Task<Reply> CloseAsync(Caller caller, Guid debtId) =>
        ReplyAsync(PostJsonAsync(caller.Http, $"{Debt(debtId)}/close"));

    private static Task<Reply> SettleAsync(Caller caller, Guid debtId) =>
        ReplyAsync(PostJsonAsync(caller.Http, $"{Debt(debtId)}/settle"));

    private static Task<Reply> RestoreAsync(Caller caller, Guid debtId) =>
        ReplyAsync(PostJsonAsync(caller.Http, $"{Debt(debtId)}/restore"));

    private static Task<Reply> LabelsAsync(Caller caller, Guid debtId, string debtName, string? debtCounterparty) =>
        ReplyAsync(caller.Http.PutAsync($"{Debt(debtId)}/labels", JsonBody(new { debtName, debtCounterparty })));

    private static Task<Reply> ScheduleAsync(Caller caller, Guid debtId, int version, object body) =>
        ReplyAsync(PostJsonAsync(caller.Http, $"{Debt(debtId)}/schedules/{version}", body));

    private static Task<Reply> AdjustAsync(Caller caller, Guid debtId, Guid installmentId, object body) =>
        ReplyAsync(caller.Http.PutAsync($"{Debt(debtId)}/installments/{installmentId}", JsonBody(body)));

    private static Task<Reply> InstallmentsAsync(Caller caller, Guid debtId) =>
        ReplyAsync(caller.Http.GetAsync($"{Debt(debtId)}/installments"));

    private static async Task<List<Guid>> CreateScheduleAsync(Caller caller, Guid debtId, int version,
        IEnumerable<(decimal Principal, decimal Interest)> parts, string direction = "borrow",
        string firstDueDate = "2026-01-31")
    {
        var reply = await ScheduleAsync(caller, debtId, version, ScheduleBody(parts, direction, firstDueDate));
        ExpectOk(reply, $"schedule {version}");
        return InstallmentIds(reply);
    }

    private static List<Guid> InstallmentIds(Reply reply) => reply.Json.GetProperty("installments").EnumerateArray()
        .Select(item => item.GetProperty("id").GetGuid()).ToList();

    private static async Task<List<JsonElement>> ReminderRowsAsync(Caller caller)
    {
        var reply = await ReplyAsync(caller.Http.GetAsync("/api/ExpectedTransaction/reminders"));
        ExpectOk(reply, "reminders");
        return reply.Json.GetProperty("data").EnumerateArray().ToList();
    }

    private static async Task<decimal> ForecastAsync(Caller caller, DateTime from, DateTime to)
    {
        var reply = await ReplyAsync(caller.Http.GetAsync(
            $"/api/ExpectedTransaction/cash-flow-forecast/{caller.UserId}?startDate={Iso(from)}&endDate={Iso(to)}"));
        ExpectOk(reply, "forecast");
        return reply.Json.GetProperty("cashFlowForecast").GetDecimal();
    }

    // ------------------------------------------------------------------ bodies

    private static object CreateBody(Guid accountId, string direction = "borrow", decimal principal = 800m,
        decimal interest = 50m, string paymentDate = "2026-11-23", Guid? installmentId = null) => new
    {
        mode = "create", direction, principal, interest, accountId, paymentDate, installmentId, debtName = "Car loan"
    };

    private static object LinkBody(Guid transactionId, string direction = "borrow", decimal principal = 800m,
        decimal interest = 50m, Guid? installmentId = null, string mode = "link") => new
    {
        mode, direction, principal, interest, transactionId, installmentId
    };

    private static object DisbursementCreateBody(Guid accountId, string direction = "borrow", decimal amount = 5000m,
        string date = "2026-11-20") => new { mode = "create", direction, amount, accountId, date, debtName = "Car loan" };

    private static object DisbursementLinkBody(Guid transactionId, decimal amount, string direction = "borrow") => new
    {
        mode = "link", direction, amount, transactionId
    };

    private static object ScheduleBody(IEnumerable<(decimal Principal, decimal Interest)> parts,
        string direction = "borrow", string? firstDueDate = "2026-01-31", string debtName = "Car loan",
        string? counterparty = "Bank A") => new
    {
        direction,
        firstDueDate,
        debtName,
        debtCounterparty = counterparty,
        installments = parts.Select(part => new { principal = part.Principal, interest = part.Interest }).ToArray()
    };

    private static object AdjustBody(decimal principal, decimal interest, string? reason) =>
        new { principal, interest, reason };

    private static (decimal Principal, decimal Interest)[] Parts(int count) =>
        [.. Enumerable.Range(0, count).Select(_ => (100m, 10m))];

    private static string Iso(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ http

    private static StringContent JsonBody(object body) =>
        new(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");

    private static Task<HttpResponseMessage> PostJsonAsync(HttpClient http, string path, object? body = null) =>
        http.PostAsync(path, body is null ? null : JsonBody(body));

    private sealed record Reply(HttpStatusCode Status, string Raw, JsonElement Json)
    {
        public string? Code => Json.ValueKind == JsonValueKind.Object && Json.TryGetProperty("code", out var code) &&
                               code.ValueKind == JsonValueKind.String
            ? code.GetString()
            : null;
    }

    private static async Task<Reply> ReplyAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var raw = await response.Content.ReadAsStringAsync();
        JsonElement json = default;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                using var document = JsonDocument.Parse(raw);
                json = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                // A body that is not JSON leaves Json undefined; the status assertions report the raw text.
            }
        }

        return new Reply(response.StatusCode, raw, json);
    }

    private static void ExpectOk(Reply reply, string because) =>
        reply.Status.Should().Be(HttpStatusCode.OK, $"{because}: {Abbreviate(reply.Raw)}");

    private static void ExpectError(Reply reply, HttpStatusCode status, string code, string because)
    {
        reply.Status.Should().Be(status, $"{because}: {Abbreviate(reply.Raw)}");
        reply.Code.Should().Be(code, $"{because}: {Abbreviate(reply.Raw)}");
    }

    private static string Abbreviate(string raw) => raw.Length <= 300 ? raw : raw[..300] + "...";

    /// <summary>
    ///     (EN) A caller with its bearer token and the plain client the JSON requests need; disposing it disposes the
    ///     client.<br />
    ///     (VI) Người gọi có bearer token và client thuần mà request JSON cần; dispose nó sẽ dispose client.
    /// </summary>
    /// <summary>
    ///     (EN) The log of one host in memory: every line and scope with its structured values.<br />
    ///     (VI) Log của một host trong bộ nhớ: mọi dòng và scope kèm giá trị có cấu trúc.
    /// </summary>
    private sealed class LogCapture : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public string Text => string.Join('\n', _lines);

        public ILogger CreateLogger(string categoryName) => new Writer(categoryName, _lines);

        public void Dispose()
        {
        }

        private sealed class Writer(string category, ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull
            {
                lines.Enqueue($"{category}: scope {Values(state)} {state}");
                return null;
            }

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                lines.Enqueue($"{category}: {formatter(state, exception)} {Values(state)} {exception}");

            private static string Values(object? state) => state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join(' ', pairs.Select(pair => $"{pair.Key}={pair.Value}"))
                : string.Empty;
        }
    }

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

    // The fixture hands out two gateway actors per instance: take one token per actor and build the clients from it.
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

    /// <summary>
    ///     (EN) One migrated database with its host, a first owner with a VND account, and a debt id; a second owner is
    ///     taken on demand from the second gateway actor.<br />
    ///     (VI) Một database đã migrate cùng host, owner đầu tiên có tài khoản VND, và một id khoản; owner thứ hai được lấy
    ///     theo yêu cầu từ gateway actor thứ hai.
    /// </summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly List<Caller> _others = [];

        private World(Thm3PostgresFixture fixture, Caller owner, Guid accountId)
        {
            Fixture = fixture;
            Owner = owner;
            AccountId = accountId;
        }

        public Thm3PostgresFixture Fixture { get; }
        public Caller Owner { get; }
        public Guid AccountId { get; }
        public Guid DebtId { get; } = Guid.NewGuid();

        public static async Task<World> StartAsync(string prefix)
        {
            var fixture = await Thm3PostgresFixture.CreateAsync();
            try
            {
                var owner = Connect(fixture, await fixture.LoginTokenAsync(prefix));
                var accountId = await CreateAccountAsync(owner, "Debt account");
                return new World(fixture, owner, accountId);
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public async Task<Caller> OtherOwnerAsync(string prefix)
        {
            var caller = Connect(Fixture, await Fixture.LoginTokenAsync(prefix));
            _others.Add(caller);
            return caller;
        }

        public async ValueTask DisposeAsync()
        {
            Owner.Dispose();
            foreach (var other in _others) other.Dispose();
            await Fixture.DisposeAsync();
        }
    }

    private static async Task<Guid> CreateAccountAsync(Caller caller, string name)
    {
        using var response = await caller.Api.PostFormAsync("/api/Account", new Dictionary<string, string>
        {
            ["Name"] = name, ["Type"] = "Bank", ["Currency"] = "VND", ["InitialBalance"] = "1000000",
            ["InitDate"] = BackendFinanceClient.PastInitDate
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BackendFinanceClient.IdOf(response);
    }

    // ------------------------------------------------------------------ seeded rows

    private static async Task<Guid> SeedAccountAsync(Thm3PostgresFixture fixture, Guid owner, string name, string currency)
    {
        var account = new Account
        {
            Id = Guid.NewGuid(),
            UserId = owner,
            Name = name,
            Type = AccountType.Bank,
            Currency = currency,
            InitialBalance = 0m,
            CurrentBalance = 0m,
            IsActive = true,
            CreatedAt = new DateTime(2026, 1, 1),
            UpdatedAt = new DateTime(2026, 1, 1),
            CreateBy = owner.ToString()
        };
        await fixture.WithOwnerAsync(owner, async services =>
        {
            var database = services.GetRequiredService<CoreFinanceDbContext>();
            database.Accounts.Add(account);
            await database.SaveChangesAsync();
        });
        return account.Id;
    }

    private static async Task<Guid> SeedTransactionAsync(Thm3PostgresFixture fixture, Guid owner, Guid accountId,
        decimal spent, decimal revenue, DateTime? date = null, Action<Transaction>? configure = null)
    {
        var row = new Transaction
        {
            Id = Guid.NewGuid(),
            UserId = owner,
            AccountId = accountId,
            TransactionDate = date ?? SeededDate,
            SpentAmount = spent,
            RevenueAmount = revenue,
            Balance = 0m,
            Description = "Seeded transaction",
            CategoryType = spent > 0 ? CategoryType.Expense : CategoryType.Income,
            CreatedAt = new DateTime(2026, 1, 1),
            UpdatedAt = new DateTime(2026, 1, 1),
            CreateBy = owner.ToString()
        };
        configure?.Invoke(row);
        await fixture.WithOwnerAsync(owner, async services =>
        {
            var database = services.GetRequiredService<CoreFinanceDbContext>();
            database.Transactions.Add(row);
            await database.SaveChangesAsync();
        });
        return row.Id;
    }

    private static async Task<Guid> SeedPeriodAsync(Thm3PostgresFixture fixture, Guid owner,
        Action<ExpectedTransaction> configure)
    {
        var row = new ExpectedTransaction
        {
            Id = Guid.NewGuid(),
            UserId = owner,
            ExpectedDate = SeededDate.Date,
            ExpectedAmount = 100m,
            TransactionType = RecurringTransactionType.Expense,
            Status = ExpectedTransactionStatus.Pending,
            Description = "Seeded period",
            GeneratedAt = new DateTime(2026, 1, 1),
            CreatedAt = new DateTime(2026, 1, 1),
            UpdatedAt = new DateTime(2026, 1, 1),
            CreateBy = owner.ToString()
        };
        configure(row);
        await fixture.WithOwnerAsync(owner, async services =>
        {
            var database = services.GetRequiredService<CoreFinanceDbContext>();
            database.ExpectedTransactions.Add(row);
            await database.SaveChangesAsync();
        });
        return row.Id;
    }

    private static void AsDebtInstallment(ExpectedTransaction row, Guid debtId, int version, int number)
    {
        row.Category = "Debt";
        row.DebtId = debtId;
        row.DebtScheduleVersion = version;
        row.DebtInstallmentNo = number;
        row.PrincipalAmount = 80m;
        row.InterestAmount = 20m;
        row.OriginalPrincipalAmount = 80m;
        row.OriginalInterestAmount = 20m;
        row.DebtName = "Car loan";
        row.DebtCounterparty = "Bank A";
    }

    private static RecurringTransactionTemplate Template(Guid owner, DateTime start) => new()
    {
        Id = Guid.NewGuid(),
        UserId = owner,
        AccountId = null,
        Name = "Debt integration generation template",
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

    // ------------------------------------------------------------------ database

    private static Task<List<Transaction>> AllTransactionsAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(db => db.Transactions.IgnoreQueryFilters().AsNoTracking().OrderBy(row => row.Id).ToListAsync());

    private static Task<Transaction> TransactionAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ReadAsync(db => db.Transactions.IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == id));

    private static Task<ExpectedTransaction> PeriodAsync(Thm3PostgresFixture fixture, Guid id) =>
        fixture.ReadAsync(db => db.ExpectedTransactions.IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == id));

    private static Task<List<ExpectedTransaction>> PeriodsOfAsync(Thm3PostgresFixture fixture, Guid debtId, Guid owner) =>
        fixture.ReadAsync(db => db.ExpectedTransactions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.DebtId == debtId && row.UserId == owner).OrderBy(row => row.DebtScheduleVersion)
            .ThenBy(row => row.DebtInstallmentNo).ToListAsync());

    private static void AssertLinked(Transaction row, Guid debtId, Guid linkId, DebtLinkKind kind, string because)
    {
        row.DebtId.Should().Be(debtId, because);
        row.DebtLinkId.Should().Be(linkId, because);
        row.DebtLinkKind.Should().Be(kind, because);
    }

    private static void AssertUnlinked(Transaction row, string because)
    {
        row.DebtId.Should().BeNull(because);
        row.DebtLinkId.Should().BeNull(because);
        row.DebtLinkKind.Should().BeNull(because);
        row.DebtLinkPermanent.Should().BeFalse(because);
    }

    // Every transaction and period as JSON plus its xmin: any write, even one that stores the same values, changes it.
    private static async Task<string> TablesSnapshotAsync(Thm3PostgresFixture fixture)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("""
            SELECT (SELECT coalesce(string_agg(to_jsonb(t)::text || ':' || t.xmin::text, '|' ORDER BY t.id), '')
                      FROM transactions t)
                   || '#' ||
                   (SELECT coalesce(string_agg(to_jsonb(e)::text || ':' || e.xmin::text, '|' ORDER BY e.id), '')
                      FROM expected_transactions e)
            """, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> OwnerSnapshotAsync(Thm3PostgresFixture fixture, Guid owner)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("""
            SELECT (SELECT coalesce(string_agg(to_jsonb(t)::text || ':' || t.xmin::text, '|' ORDER BY t.id), '')
                      FROM transactions t WHERE t.user_id = @owner)
                   || '#' ||
                   (SELECT coalesce(string_agg(to_jsonb(e)::text || ':' || e.xmin::text, '|' ORDER BY e.id), '')
                      FROM expected_transactions e WHERE e.user_id = @owner)
            """, connection);
        command.Parameters.AddWithValue("owner", owner);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string?> RowSnapshotAsync(Thm3PostgresFixture fixture, string table, Guid id)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            $"SELECT to_jsonb(row_state)::text || ':' || row_state.xmin::text FROM {table} AS row_state WHERE id = @id",
            connection);
        command.Parameters.AddWithValue("id", id);
        return (string?)await command.ExecuteScalarAsync();
    }

    // ------------------------------------------------------------------ concurrency barrier

    private static async Task WaitForBlockedUpdateAsync(Thm3PostgresFixture fixture, string table, int blockerProcessId,
        Task request)
    {
        await using var observer = await fixture.OpenConnectionAsync();
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(20))
        {
            await using (var command = new NpgsqlCommand($"""
                SELECT count(*)
                FROM pg_stat_activity
                WHERE datname = current_database() AND pid <> pg_backend_pid()
                  AND state = 'active' AND wait_event_type = 'Lock'
                  AND @blocker = ANY(pg_blocking_pids(pid))
                  AND (query ILIKE '%UPDATE {table}%' OR query ILIKE '%UPDATE "{table}"%')
                """, observer))
            {
                command.CommandTimeout = 5;
                command.Parameters.AddWithValue("blocker", blockerProcessId);
                if ((long)(await command.ExecuteScalarAsync())! > 0) return;
            }

            if (request.IsCompleted)
                throw new InvalidOperationException("The request completed before reaching the relational write barrier.");
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        throw new TimeoutException("The expected PostgreSQL lock waiter did not reach the deterministic barrier.");
    }

    /// <summary>
    ///     (EN) Holds the row lock of one row from a separate connection, so a writer that reads the row still reaches its
    ///     UPDATE and queues there with the version it read; the barrier then changes the row and commits.<br />
    ///     (VI) Giữ khóa row của một row từ một connection riêng, để bên ghi đã đọc row vẫn tới được UPDATE và xếp hàng ở đó
    ///     với phiên bản đã đọc; sau đó barrier đổi row và commit.
    /// </summary>
    private sealed class RowBarrier(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        private bool _released;
        public int ProcessId => connection.ProcessID;

        public static async Task<RowBarrier> HoldAsync(Thm3PostgresFixture fixture, string table, Guid id)
        {
            var connection = await fixture.OpenConnectionAsync();
            NpgsqlTransaction? transaction = null;
            try
            {
                transaction = await connection.BeginTransactionAsync();
                await using var command = new NpgsqlCommand($"SELECT id FROM {table} WHERE id = @id FOR UPDATE",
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

        public async Task ChangeAndCommitAsync(string sql, Guid id)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("id", id);
            await command.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
            _released = true;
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
