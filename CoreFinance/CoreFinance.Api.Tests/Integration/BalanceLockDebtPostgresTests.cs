using System.Globalization;
using System.Net;
using System.Text.Json;
using CoreFinance.Domain.Constants;
using FluentAssertions.Execution;
using Npgsql;
using static CoreFinance.Api.Tests.Integration.BalanceLockWritePathPostgresTests;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real HTTP + PostgreSQL proof of the internal debt API against a locked account: a write that would add or
///     remove a row of the region answers 409 transaction_balance_locked and changes nothing, with and without the balance
///     lock triggers, while linking, releasing, closing and unlinking locked rows still works. Linking, releasing, closing
///     and deleting queue behind the account lock of the transactions they write.<br />
///     (VI) Bằng chứng HTTP + PostgreSQL thật cho API nợ nội bộ với account đang khóa: thao tác thêm hoặc bỏ dòng của đoạn
///     khóa trả 409 transaction_balance_locked và không đổi gì, dù bật hay tắt trigger khóa số dư, còn gắn, hủy, đóng và gỡ
///     liên kết dòng khóa vẫn được. Gắn, hủy, đóng và xóa xếp hàng sau khóa account của các giao dịch mà chúng ghi.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class BalanceLockDebtPostgresTests
{
    private const string TransactionLocked = "transaction_balance_locked";

    // Date-only values are stored as midnight: Inside is before the marker, SameDay after it on its business day.
    private const string Inside = "2026-03-05";
    private const string SameDay = "2026-03-10";
    private const string TooEarly = "2026-01-15";

    /// <summary>
    ///     (EN) A payment or a disbursement that would create a transaction inside the region, and deleting a debt whose
    ///     system-created disbursement is locked, answer 409 {code,message}; transactions, installments, accounts and
    ///     marks stay as they were, with and without the triggers.<br />
    ///     (VI) Thanh toán hoặc giải ngân tạo giao dịch trong đoạn khóa, và xóa khoản nợ có giải ngân do hệ thống tạo đã
    ///     khóa, trả 409 {code,message}; giao dịch, kỳ, account và dấu giữ nguyên, dù bật hay tắt trigger.
    /// </summary>
    [Theory]
    [InlineData("payment", true)]
    [InlineData("payment", false)]
    [InlineData("disbursement", true)]
    [InlineData("disbursement", false)]
    [InlineData("delete-debt", true)]
    [InlineData("delete-debt", false)]
    public async Task DebtWrite_Should_Be_Refused_And_Change_Nothing(string write, bool triggers)
    {
        // Arrange
        await using var world = await World.CreateAsync("lock-debt-refused");
        var debtId = Guid.NewGuid();
        var installmentId = write == "disbursement" ? (Guid?)null : await world.ScheduleAsync(debtId);
        if (write == "delete-debt") await world.OkAsync(world.DisburseAsync(debtId, Inside));
        await world.LockAsync();
        if (!triggers) await DisableLockTriggersAsync(world.Fixture);
        var before = await SnapshotAsync(world.Fixture);

        // Act
        var reply = await SendAsync(write switch
        {
            "payment" => world.PayAsync(debtId, Inside, installmentId),
            "disbursement" => world.DisburseAsync(debtId, Inside),
            _ => world.Api.DeleteAsync(Debt(debtId))
        });

        // Assert
        AssertRefused(reply, TransactionLocked, write);
        (await SnapshotAsync(world.Fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) On locked rows a payment and a disbursement can be linked, a payment released, a debt closed and a debt
    ///     deleted that only unlinks; a disbursement created after the marker on its business day can be deleted with its
    ///     debt. The locked rows stay locked and are not deleted.<br />
    ///     (VI) Trên dòng khóa gắn được thanh toán và giải ngân, hủy được thanh toán, đóng được khoản nợ và xóa được khoản
    ///     nợ chỉ gỡ liên kết; giải ngân tạo sau mốc trong cùng ngày nghiệp vụ xóa được cùng khoản nợ. Dòng khóa vẫn khóa và
    ///     không bị xóa.
    /// </summary>
    [Fact]
    public async Task DebtWrite_Should_Succeed_When_The_Region_Is_Not_Changed()
    {
        // Arrange
        await using var world = await World.CreateAsync("lock-debt-allowed");
        var debtId = Guid.NewGuid();
        var installmentId = await world.ScheduleAsync(debtId);
        await world.LockAsync();
        var paymentId = Guid.NewGuid();
        var unlinked = Guid.NewGuid();
        var created = Guid.NewGuid();

        object PaymentLink() => new
        {
            mode = "link", direction = "borrow", principal = 800m, interest = 50m, transactionId = world.Marker,
            installmentId
        };

        // Act and assert: every call answers 200.
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(debtId)}/payments/{paymentId}/record", PaymentLink()));
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(debtId)}/payments/{paymentId}/release", new { }));
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(debtId)}/payments/{Guid.NewGuid()}/record",
            PaymentLink()));
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(debtId)}/close", new { }));
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(unlinked)}/disbursement",
            new { mode = "link", direction = "borrow", amount = 5000m, transactionId = world.First }));
        await world.OkAsync(world.Api.DeleteAsync(Debt(unlinked)));
        await world.OkAsync(world.DisburseAsync(created, SameDay));
        await world.OkAsync(world.Api.DeleteAsync(Debt(created)));

        // Assert
        var rows = await world.Fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters()
            .ToListAsync());
        rows.Single(row => row.Id == world.Marker).Should().Match<Transaction>(row =>
            row.IsBalanceLocked && row.IsDeleted == null && row.DebtId == debtId && row.DebtLinkPermanent);
        rows.Single(row => row.Id == world.First).Should().Match<Transaction>(row =>
            row.IsBalanceLocked && row.IsDeleted == null && row.DebtId == null);
        rows.Should().ContainSingle(row => row.DebtCreationRef == created).Which.IsDeleted.Should().NotBeNull();
    }

    /// <summary>
    ///     (EN) A debt write that also breaks a rule or starts before InitDate is answered for that before the lock, and
    ///     another owner's locked account or row is not found, without the locked date; nothing changes.<br />
    ///     (VI) Thao tác nợ còn sai dữ liệu hoặc trước InitDate được trả lời theo lỗi đó trước đoạn khóa, còn account hoặc
    ///     dòng đang khóa của người khác thì không tìm thấy và không lộ ngày khóa; không gì đổi.
    /// </summary>
    [Fact]
    public async Task DebtWrite_Should_Check_Data_InitDate_And_Owner_Before_The_Lock()
    {
        // Arrange
        await using var world = await World.CreateAsync("lock-debt-order");
        await world.LockAsync();
        using var caller = await world.Fixture.LoginAsync("lock-debt-caller");
        var debtId = Guid.NewGuid();
        var before = await SnapshotAsync(world.Fixture);

        // Act
        var earlyPayment = await SendAsync(world.PayAsync(debtId, TooEarly, null));
        var earlyDisbursement = await SendAsync(world.DisburseAsync(debtId, TooEarly));
        var invalidPayment = await SendAsync(world.PayAsync(debtId, Inside, null, principal: -1m));
        var invalidDisbursement = await SendAsync(world.DisburseAsync(debtId, Inside, amount: 0m));
        Reply[] foreign =
        [
            await SendAsync(caller.PostJsonAsync($"{Debt(debtId)}/payments/{Guid.NewGuid()}/record",
                PaymentBody(world.AccountId, Inside, null, 800m))),
            await SendAsync(caller.PostJsonAsync($"{Debt(debtId)}/disbursement",
                DisbursementBody(world.AccountId, Inside, 5000m))),
            await SendAsync(caller.PostJsonAsync($"{Debt(debtId)}/disbursement",
                new { mode = "link", direction = "borrow", amount = 5000m, transactionId = world.First }))
        ];

        // Assert
        AssertError(earlyPayment, HttpStatusCode.Conflict, "transaction_before_init_date", "payment");
        AssertError(earlyDisbursement, HttpStatusCode.Conflict, "transaction_before_init_date", "disbursement");
        invalidPayment.Status.Should().Be(HttpStatusCode.BadRequest, invalidPayment.Body);
        invalidDisbursement.Status.Should().Be(HttpStatusCode.BadRequest, invalidDisbursement.Body);
        foreach (var reply in foreign)
        {
            reply.Status.Should().Be(HttpStatusCode.NotFound, reply.Body);
            reply.Body.Should().NotContain(LockedThrough).And.NotContain(TransactionLocked);
        }

        (await SnapshotAsync(world.Fixture)).Should().Be(before);
    }

    /// <summary>
    ///     (EN) Closing or deleting a debt while a lock to or unlock of one of its accounts is half way through its rows
    ///     waits for it: both answer 200, on the row versions after the lock, for the account of the disbursement and for
    ///     the account with payments only. The locked account ends fully locked or unlocked with its marker, close makes
    ///     every linked row permanent and delete unlinks the payments and deletes the created disbursement.<br />
    ///     (VI) Đóng hoặc xóa khoản nợ khi lock to hoặc unlock một account của nó đang ghi dở thì chờ: cả hai trả 200, trên
    ///     version dòng sau khi khóa, với account có giải ngân và account chỉ có thanh toán. Account bị khóa kết thúc khóa
    ///     đủ hoặc mở đủ cùng mốc, đóng làm mọi dòng liên kết thành vĩnh viễn, còn xóa gỡ liên kết thanh toán và xóa giải
    ///     ngân do hệ thống tạo.
    /// </summary>
    [Theory]
    [InlineData("close", "unlock", false)]
    [InlineData("close", "unlock", true)]
    [InlineData("close", "lock-to", false)]
    [InlineData("close", "lock-to", true)]
    [InlineData("delete-debt", "unlock", false)]
    [InlineData("delete-debt", "unlock", true)]
    [InlineData("delete-debt", "lock-to", false)]
    [InlineData("delete-debt", "lock-to", true)]
    public async Task DebtEnd_Should_Finish_After_A_Running_Lock_Or_Unlock(string write, string operation,
        bool onDisbursementAccount)
    {
        // Arrange
        await using var world = await World.CreateAsync("lock-debt-race");
        var debt = await SeedDebtAsync(world);
        var raced = onDisbursementAccount ? debt.Disbursing : debt.Paying;
        if (operation == "unlock") await LockThroughAsync(world.Fixture, raced.Marker);

        // Act
        // Close and delete save the rows by id: SavedFirst, then SavedLast. So a writer that takes no account lock holds
        // SavedFirst and needs SavedLast, the other way round from lock to and unlock.
        var (lockReply, endReply) = await SendDuringLockOrUnlockAsync(world, raced, operation,
            () => EndAsync(world, write, debt.Id));

        // Assert
        using (new AssertionScope())
        {
            lockReply.Status.Should().Be(HttpStatusCode.OK, lockReply.Body);
            endReply.Status.Should().Be(HttpStatusCode.OK, endReply.Body);
        }

        var rows = await AssertLockOutcomeAsync(world, raced, operation);
        var linked = rows.Where(row => debt.Linked.Contains(row.Id)).ToList();
        linked.Should().HaveCount(5);
        if (write == "close")
        {
            linked.Should().OnlyContain(row =>
                row.DebtId == debt.Id && row.DebtLinkId != null && row.DebtLinkPermanent && row.IsDeleted == null);
        }
        else
        {
            linked.Should().OnlyContain(row => row.DebtId == null && row.DebtLinkId == null && !row.DebtLinkPermanent);
            linked.Where(row => row.IsDeleted != null).Should().ContainSingle()
                .Which.Id.Should().Be(debt.Disbursement);
        }

        var installment = await world.Fixture.ReadAsync(database => database.ExpectedTransactions.AsNoTracking()
            .SingleAsync(row => row.Id == debt.InstallmentId));
        installment.Status.Should().Be(ExpectedTransactionStatus.Cancelled);
    }

    /// <summary>
    ///     (EN) Releasing a payment, or linking a transaction as a payment or as a disbursement, while a lock to or unlock
    ///     of the account has written that row and not committed waits for it: both answer 200, the link and the installment
    ///     are as after the debt write alone, the other links stay, and the flags of the rows match the marker.<br />
    ///     (VI) Hủy thanh toán, hoặc gắn giao dịch làm thanh toán hay giải ngân, khi lock to hoặc unlock account đã ghi
    ///     dòng đó mà chưa commit thì chờ: cả hai trả 200, liên kết và kỳ đúng như khi chỉ có thao tác nợ, các liên kết
    ///     khác giữ nguyên, và cờ của các dòng khớp với mốc.
    /// </summary>
    [Theory]
    [InlineData("release", "unlock")]
    [InlineData("release", "lock-to")]
    [InlineData("link-payment", "unlock")]
    [InlineData("link-payment", "lock-to")]
    [InlineData("link-disbursement", "unlock")]
    [InlineData("link-disbursement", "lock-to")]
    public async Task DebtLink_Should_Finish_After_A_Running_Lock_Or_Unlock(string write, string operation)
    {
        // Arrange
        await using var world = await World.CreateAsync("lock-debt-link-race");
        var debt = await SeedDebtAsync(world);
        var raced = debt.Paying;
        // The row that lock to or unlock has written when the debt write arrives.
        var target = raced.SavedLast;
        var seededPayment = await world.Fixture.ReadAsync(database => database.Transactions.AsNoTracking()
            .Where(row => row.Id == target).Select(row => row.DebtLinkId).SingleAsync());
        var paymentId = Guid.NewGuid();
        var lentDebtId = Guid.NewGuid();
        var paymentLink = new
        {
            mode = "link", direction = "borrow", principal = 800m, interest = 50m, transactionId = target,
            installmentId = debt.InstallmentId
        };

        Task<HttpResponseMessage> Release(Guid? payment) =>
            world.Api.PostJsonAsync($"{Debt(debt.Id)}/payments/{payment}/release", new { });

        Task<HttpResponseMessage> LinkPayment() =>
            world.Api.PostJsonAsync($"{Debt(debt.Id)}/payments/{paymentId}/record", paymentLink);

        await world.OkAsync(Release(seededPayment));
        if (write == "release") await world.OkAsync(LinkPayment());
        // The balances count as calculated again. Rewriting the table in date order restores the scan order, which the
        // writes above changed.
        await world.Fixture.ExecuteSqlAsync("""
            DELETE FROM account_balance_states;
            CREATE INDEX raced_scan_order ON transactions (account_id, transaction_date);
            CLUSTER transactions USING raced_scan_order;
            DROP INDEX raced_scan_order
            """);

        // Act
        var (lockReply, writeReply) = await SendDuringLockOrUnlockAsync(world, raced, operation, () => write switch
        {
            "release" => Release(paymentId),
            "link-payment" => LinkPayment(),
            _ => world.Api.PostJsonAsync($"{Debt(lentDebtId)}/disbursement",
                new { mode = "link", direction = "lend", amount = 850m, transactionId = target })
        });

        // Assert
        using (new AssertionScope())
        {
            lockReply.Status.Should().Be(HttpStatusCode.OK, lockReply.Body);
            writeReply.Status.Should().Be(HttpStatusCode.OK, writeReply.Body);
        }

        var rows = await AssertLockOutcomeAsync(world, raced, operation);
        (Guid? DebtId, Guid? LinkId, DebtLinkKind? Kind) expected = write switch
        {
            "release" => (null, null, null),
            "link-payment" => (debt.Id, paymentId, DebtLinkKind.Payment),
            _ => (lentDebtId, lentDebtId, DebtLinkKind.Disbursement)
        };
        var written = rows.Single(row => row.Id == target);
        (written.DebtId, written.DebtLinkId, written.DebtLinkKind).Should().Be(expected);
        written.DebtLinkPermanent.Should().BeFalse();
        written.IsDeleted.Should().BeNull();
        rows.Where(row => debt.Linked.Contains(row.Id) && row.Id != target)
            .Should().HaveCount(4).And.OnlyContain(row => row.DebtId == debt.Id && row.DebtLinkId != null);

        var installment = await world.Fixture.ReadAsync(database => database.ExpectedTransactions.AsNoTracking()
            .SingleAsync(row => row.Id == debt.InstallmentId));
        (installment.Status, installment.ActualTransactionId).Should().Be(write == "link-payment"
            ? (ExpectedTransactionStatus.Confirmed, (Guid?)target)
            : (ExpectedTransactionStatus.Pending, null));
    }

    /// <summary>
    ///     (EN) While any account with a linked transaction stays locked by another writer past the lock timeout, closing
    ///     or deleting the debt answers 409 concurrency_conflict with the busy account message and changes nothing.<br />
    ///     (VI) Khi một account có giao dịch liên kết bị bên ghi khác giữ khóa quá thời hạn chờ, đóng hoặc xóa khoản nợ trả
    ///     409 concurrency_conflict kèm thông báo account đang bận và không đổi gì.
    /// </summary>
    [Theory]
    [InlineData("close", false)]
    [InlineData("close", true)]
    [InlineData("delete-debt", false)]
    [InlineData("delete-debt", true)]
    public async Task DebtEnd_Should_Answer_Conflict_And_Change_Nothing_When_An_Account_Stays_Busy(string write,
        bool onDisbursementAccount)
    {
        // Arrange
        await using var world = await World.CreateAsync("lock-debt-busy");
        var debt = await SeedDebtAsync(world);
        var busy = onDisbursementAccount ? debt.Disbursing : debt.Paying;
        var before = await SnapshotAsync(world.Fixture);
        Reply reply;

        // Act
        await using (var connection = await world.Fixture.OpenConnectionAsync())
        await using (var holder = await connection.BeginTransactionAsync())
        {
            await using var hold = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))",
                connection, holder);
            hold.Parameters.AddWithValue("key", $"account:{world.Api.UserId:N}:{busy.Id:N}");
            await hold.ExecuteNonQueryAsync();
            reply = await SendAsync(EndAsync(world, write, debt.Id));
        }

        // Assert
        AssertError(reply, HttpStatusCode.Conflict, CoreFinanceErrorCodes.ConcurrencyConflict, write)
            .Should().Be(CoreFinanceMessages.AccountBusy);
        (await SnapshotAsync(world.Fixture)).Should().Be(before);
    }

    // Sends the write while a lock to up to the marker, or an unlock of everything, has written SavedLast and is stopped
    // before Held, so it has not committed: the write has to queue behind it.
    private static async Task<(Reply Locking, Reply Writing)> SendDuringLockOrUnlockAsync(World world,
        RacedAccount raced, string operation, Func<Task<HttpResponseMessage>> write)
    {
        if (operation == "unlock") await LockThroughAsync(world.Fixture, raced.Marker);
        // The order in which lock to and unlock write the rows.
        (await world.Fixture.ReadAsync(database => database.Database.SqlQuery<Guid>(
                $"SELECT id AS \"Value\" FROM transactions WHERE account_id = {raced.Id} AND user_id = {world.Api.UserId} AND is_deleted IS NULL AND debt_creation_ref IS NULL")
            .ToListAsync())).Should().Equal(raced.SavedLast, raced.Held, raced.SavedFirst, raced.Marker);
        var version = (await world.Fixture.ReadAsync(database =>
            database.Transactions.AsNoTracking().SingleAsync(row => row.Id == raced.Marker))).Version;

        Task<Reply> locking;
        Task<Reply> writing;
        await using (var connection = await world.Fixture.OpenConnectionAsync())
        await using (var holder = await connection.BeginTransactionAsync())
        {
            // A row that no debt write touches stops lock to or unlock after its first row.
            await using var hold = new NpgsqlCommand("SELECT 1 FROM transactions WHERE id = @id FOR UPDATE",
                connection, holder);
            hold.Parameters.AddWithValue("id", raced.Held);
            await hold.ExecuteNonQueryAsync();
            locking = SendAsync(operation == "unlock"
                ? world.Api.PostFormAsync($"/api/Account/{raced.Id}/unlock-balance", new Dictionary<string, string>())
                : world.Api.PostFormAsync($"/api/Account/{raced.Id}/lock-balance/{raced.Marker}",
                    new Dictionary<string, string> { ["version"] = version.ToString(CultureInfo.InvariantCulture) }));
            await WaitForLockWaitersAsync(world.Fixture, 1, locking);
            writing = SendAsync(write());
            await WaitForLockWaitersAsync(world.Fixture, 2, locking, writing);
        }

        return (await locking, await writing);
    }

    // The raced account is locked through its marker or fully unlocked, the flags of the rows match it, and the other
    // accounts stay unlocked. Returns every transaction.
    private static async Task<List<Transaction>> AssertLockOutcomeAsync(World world, RacedAccount raced,
        string operation)
    {
        var accounts = await world.Fixture.ReadAsync(database => database.Accounts.AsNoTracking().ToListAsync());
        var rows = await world.Fixture.ReadAsync(database => database.Transactions.IgnoreQueryFilters()
            .AsNoTracking().ToListAsync());
        var locked = operation == "lock-to";
        accounts.Single(account => account.Id == raced.Id).LastLockedTransactionId
            .Should().Be(locked ? raced.Marker : null);
        accounts.Where(account => account.Id != raced.Id)
            .Should().OnlyContain(account => account.LastLockedTransactionId == null);
        rows.Where(row => row.IsBalanceLocked).Select(row => row.Id).Should().BeEquivalentTo(
            locked ? new[] { raced.SavedLast, raced.Held, raced.SavedFirst, raced.Marker } : Array.Empty<Guid>());
        return rows;
    }

    private static Task<HttpResponseMessage> EndAsync(World world, string write, Guid debtId) => write == "close"
        ? world.Api.PostJsonAsync($"{Debt(debtId)}/close", new { })
        : world.Api.DeleteAsync(Debt(debtId));

    // A debt with a pending installment, two linked payments in each of two accounts and a created disbursement after
    // the marker row of the second one. Nothing is locked and the balances count as calculated.
    private static async Task<RacedDebt> SeedDebtAsync(World world)
    {
        var debtId = Guid.NewGuid();
        var installmentId = await world.ScheduleAsync(debtId);
        var paying = await SeedRacedAccountAsync(world, debtId, 1);
        var disbursing = await SeedRacedAccountAsync(world, debtId, 2);
        await world.OkAsync(world.Api.PostJsonAsync($"{Debt(debtId)}/disbursement",
            DisbursementBody(disbursing.Id, "2026-03-20", 5000m)));
        var disbursement = await world.Fixture.ReadAsync(database => database.Transactions.AsNoTracking()
            .Where(row => row.DebtCreationRef == debtId).Select(row => row.Id).SingleAsync());

        // Stands for the recalculation worker, without which lock to is refused.
        await world.Fixture.ExecuteSqlAsync(
            "UPDATE transactions SET balance = 0; DELETE FROM account_balance_states");
        paying = await RenumberInScanOrderAsync(world, paying, 1);
        disbursing = await RenumberInScanOrderAsync(world, disbursing, 2);
        return new RacedDebt(debtId, installmentId, paying, disbursing, disbursement);
    }

    // Four rows with dates in the order SavedLast, Held, SavedFirst, Marker; SavedFirst and SavedLast are payments.
    private static async Task<RacedAccount> SeedRacedAccountAsync(World world, Guid debtId, int number)
    {
        var accountId = await world.Api.CreateAccountAsync($"Raced account {number}");
        var created = new List<Guid>();
        foreach (var day in new[] { "02", "03", "04", "09" })
            created.Add(await world.CreateRowAsync(accountId, $"2026-03-{day}T09:00:00", spent: "850", revenue: "0"));
        var account = new RacedAccount(accountId, created[0], created[1], created[2], created[3]);
        foreach (var transactionId in new[] { account.SavedLast, account.SavedFirst })
            await world.OkAsync(world.Api.PostJsonAsync($"{Debt(debtId)}/payments/{Guid.NewGuid()}/record",
                new { mode = "link", direction = "borrow", principal = 800m, interest = 50m, transactionId }));
        return account;
    }

    // Gives the rows ids in the order SavedFirst, Held, SavedLast. The id is indexed, so writing the rows one by one
    // also makes a scan of the account meet them as SavedLast, Held, SavedFirst, Marker.
    private static async Task<RacedAccount> RenumberInScanOrderAsync(World world, RacedAccount account, int number)
    {
        Guid Id(int position) => Guid.Parse($"00000000-0000-7000-8000-0000000000{number}{position}");
        var renumbered = new RacedAccount(account.Id, Id(3), Id(2), Id(1), Id(4));
        foreach (var (from, to) in new[]
                 {
                     (account.SavedLast, renumbered.SavedLast), (account.Held, renumbered.Held),
                     (account.SavedFirst, renumbered.SavedFirst), (account.Marker, renumbered.Marker)
                 })
            await world.Fixture.ExecuteSqlAsync("UPDATE transactions SET id = @to WHERE id = @from",
                new NpgsqlParameter("from", from), new NpgsqlParameter("to", to));
        return renumbered;
    }

    private static string Debt(Guid debtId) => $"/internal/debt/{debtId}";

    private static object PaymentBody(Guid accountId, string paymentDate, Guid? installmentId, decimal principal) =>
        new
        {
            mode = "create", direction = "borrow", principal, interest = 50m, accountId, paymentDate, installmentId,
            debtName = "Car loan"
        };

    private static object DisbursementBody(Guid accountId, string date, decimal amount) =>
        new { mode = "create", direction = "borrow", amount, accountId, date, debtName = "Car loan" };

    // The order of the dates and of a scan: SavedLast, Held, SavedFirst, Marker.
    private sealed record RacedAccount(Guid Id, Guid SavedLast, Guid Held, Guid SavedFirst, Guid Marker);

    private sealed record RacedDebt(Guid Id, Guid InstallmentId, RacedAccount Paying, RacedAccount Disbursing,
        Guid Disbursement)
    {
        public Guid[] Linked =>
        [
            Paying.SavedFirst, Paying.SavedLast, Disbursing.SavedFirst, Disbursing.SavedLast, Disbursement
        ];
    }

    // A VND account with a received and a spent row up to the marker, not locked until LockAsync.
    private sealed class World : IAsyncDisposable
    {
        private World(Thm3PostgresFixture fixture, BackendFinanceClient api)
        {
            Fixture = fixture;
            Api = api;
        }

        public Thm3PostgresFixture Fixture { get; }
        public BackendFinanceClient Api { get; }
        public Guid AccountId { get; private set; }
        public Guid First { get; private set; }
        public Guid Marker { get; private set; }

        public static async Task<World> CreateAsync(string prefix)
        {
            var fixture = await Thm3PostgresFixture.CreateAsync();
            try
            {
                var world = new World(fixture, await fixture.LoginAsync(prefix));
                world.AccountId = await world.Api.CreateAccountAsync("Debt account");
                // The amounts a linked disbursement and a linked payment of the tests need.
                world.First = await world.CreateRowAsync(world.AccountId, "2026-03-01T09:00:00", spent: "0",
                    revenue: "5000");
                world.Marker = await world.CreateRowAsync(world.AccountId, "2026-03-09T20:00:00", spent: "850",
                    revenue: "0");
                return world;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public Task LockAsync() => LockThroughAsync(Fixture, Marker);

        public async Task<Guid> ScheduleAsync(Guid debtId)
        {
            var reply = await OkAsync(Api.PostJsonAsync($"{Debt(debtId)}/schedules/1", new
            {
                direction = "borrow", firstDueDate = "2026-04-30", debtName = "Car loan",
                installments = new[] { new { principal = 800m, interest = 50m } }
            }));
            using var document = JsonDocument.Parse(reply.Body);
            return document.RootElement.GetProperty("installments")[0].GetProperty("id").GetGuid();
        }

        public Task<HttpResponseMessage> PayAsync(Guid debtId, string date, Guid? installmentId,
            decimal principal = 800m) =>
            Api.PostJsonAsync($"{Debt(debtId)}/payments/{Guid.NewGuid()}/record",
                PaymentBody(AccountId, date, installmentId, principal));

        public Task<HttpResponseMessage> DisburseAsync(Guid debtId, string date, decimal amount = 5000m) =>
            Api.PostJsonAsync($"{Debt(debtId)}/disbursement", DisbursementBody(AccountId, date, amount));

        public async Task<Reply> OkAsync(Task<HttpResponseMessage> request)
        {
            var reply = await SendAsync(request);
            reply.Status.Should().Be(HttpStatusCode.OK, reply.Body);
            return reply;
        }

        public async ValueTask DisposeAsync()
        {
            Api.Dispose();
            await Fixture.DisposeAsync();
        }

        public async Task<Guid> CreateRowAsync(Guid accountId, string date, string spent, string revenue)
        {
            using var response = await Api.PostFormAsync("/api/Transaction", new Dictionary<string, string>
            {
                ["AccountId"] = accountId.ToString(), ["TransactionDate"] = date, ["SpentAmount"] = spent,
                ["RevenueAmount"] = revenue,
                ["CategoryType"] = string.Equals(spent, "0", StringComparison.Ordinal) ? "Income" : "Expense"
            });
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return await BackendFinanceClient.IdOf(response);
        }
    }
}
