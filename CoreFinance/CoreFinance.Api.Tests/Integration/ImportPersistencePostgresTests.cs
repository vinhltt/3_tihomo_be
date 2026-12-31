using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoreFinance.Api.Consumers;
using CoreFinance.Api.Tests.Helpers;
using CoreFinance.Application.Interfaces;
using CoreFinance.Application.Services;
using CoreFinance.Contracts.Messages;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Migrations;
using FluentAssertions.Execution;
using MassTransit;
using MassTransit.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using OpenTelemetry.Trace;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Tests.Shared.Helpers;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real host + RabbitMQ + PostgreSQL proof of the import consumer: a complete upload message is written once as a
///     whole batch, a resend or redelivery writes nothing more, a rejected batch writes nothing and reaches the error queue
///     with its code, and only transient errors are retried. Every host consumes its own queue.<br />
///     (VI) Bằng chứng host + RabbitMQ + PostgreSQL thật cho consumer import: message đủ trường được ghi một lần trọn gói,
///     gửi lại hay giao lại không ghi thêm, lô bị từ chối không ghi gì và vào hàng lỗi kèm mã, chỉ lỗi tạm thời được thử
///     lại. Mỗi host đọc queue riêng của nó.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class ImportPersistencePostgresTests(
    ImportPersistencePostgresTests.ImportDatabase database,
    ITestOutputHelper output) : IClassFixture<ImportPersistencePostgresTests.ImportDatabase>
{
    private const string AmountMarker = "7351209.19";
    private const string TextMarker = "rowtextmarker";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // ------------------------------------------------------------------ success

    /// <summary>
    ///     (EN) Every row of a complete message becomes a transaction of the owner and account of the message, in row order:
    ///     amounts come from RevenueAmount and SpentAmount, a date without a zone is UTC+7 clock time, No continues per
    ///     business day, one mark starts at the earliest date, the key is recorded with source Message and one result
    ///     answers the sender.<br />
    ///     (VI) Mọi dòng của message đủ trường thành giao dịch của owner và account trong message, đúng thứ tự dòng: tiền lấy
    ///     từ RevenueAmount và SpentAmount, ngày không múi giờ là giờ UTC+7, No nối theo từng ngày nghiệp vụ, một dấu tính
    ///     lại từ ngày sớm nhất, key được ghi với nguồn Message và một kết quả trả cho bên gửi.
    /// </summary>
    [Fact]
    public async Task Import_ShouldWriteEveryRowInOrder_WhenTheMessageIsComplete()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        await database.AddTransactionAsync(owner, account, new DateTime(2026, 3, 10, 18, 0, 0), 5);
        var message = Upload(owner, account,
            new TransactionDataRow
            {
                TransactionDate = new DateTime(2026, 3, 10, 23, 30, 0), Description = "late evening",
                Amount = -999, SpentAmount = 10.50m, Reference = "REF-001"
            },
            new TransactionDataRow
            {
                TransactionDate = new DateTime(2026, 3, 11, 0, 30, 0), Description = "after midnight",
                Amount = -200, RevenueAmount = 200m
            },
            new TransactionDataRow
            {
                TransactionDate = new DateTime(2026, 3, 11, 0, 30, 0), Description = "both amounts",
                RevenueAmount = 5m, SpentAmount = 7m
            },
            new TransactionDataRow
            {
                TransactionDate = new DateTime(2026, 3, 9, 12, 0, 0, DateTimeKind.Utc), Description = "utc",
                RevenueAmount = 0m, SpentAmount = 3m
            },
            new TransactionDataRow
            {
                // Sent with the offset of this machine, so it names the same instant everywhere.
                TransactionDate = new DateTime(2026, 3, 9, 5, 0, 0, DateTimeKind.Utc).ToLocalTime(),
                Description = "offset", SpentAmount = 4m
            });

        // Act
        await host.SendAsync(message);
        var result = await host.ResultAsync(message);

        // Assert
        AssertSucceeded(result, message, 5);
        var record = (await database.RecordsAsync(account)).Should().ContainSingle().Subject;
        record.UserId.Should().Be(owner);
        record.Source.Should().Be(IdempotencySource.Message);
        record.IdempotencyKey.Should().Be(message.BatchId!.Value.ToString());
        var stored = (await database.TransactionsAsync(account)).ToDictionary(row => row.Id);
        var rows = record.TransactionIds.Select(id => stored[id]).ToList();
        rows.Select(row => (row.Description, row.TransactionDate, row.No, row.RevenueAmount, row.SpentAmount,
                row.CategoryType))
            .Should().Equal(
                ("late evening", new DateTime(2026, 3, 10, 16, 30, 0), 1d, 0m, 10.50m, CategoryType.Expense),
                ("after midnight", new DateTime(2026, 3, 10, 17, 30, 0), 6d, 200m, 0m, CategoryType.Income),
                ("both amounts", new DateTime(2026, 3, 10, 17, 30, 0), 7d, 5m, 7m, CategoryType.Income),
                ("utc", new DateTime(2026, 3, 9, 12, 0, 0), 1d, 0m, 3m, CategoryType.Expense),
                ("offset", new DateTime(2026, 3, 9, 5, 0, 0), 2d, 0m, 4m, CategoryType.Expense));
        rows.Should().OnlyContain(row => row.UserId == owner);
        rows[0].TransactionCode.Should().Be("REF-001");
        rows.Select(row => row.ImportFrom).Distinct().Should().ContainSingle()
            .Which.Should().NotBeNullOrWhiteSpace().And.NotContain(message.FileName);
        (await database.MarksAsync(account)).Should().ContainSingle()
            .Which.RecalculateFrom.Should().Be(new DateTime(2026, 3, 9, 5, 0, 0));
        host.Calls.Of(message).Should().ContainSingle().Which.Owner.Should().Be(owner);
        (await host.SettledResultsAsync(message)).Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) A message of 500 rows is written and answered in under 10 seconds.<br />
    ///     (VI) Message 500 dòng được ghi và trả kết quả dưới 10 giây.
    /// </summary>
    [Fact]
    public async Task Import_ShouldWriteFiveHundredRowsInUnderTenSeconds()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var message = Upload(owner, account, Enumerable.Range(0, 500).Select(index => Row($"row {index}")).ToArray());
        var watch = Stopwatch.StartNew();

        // Act
        await host.SendAsync(message);
        var result = await host.ResultAsync(message);
        watch.Stop();

        // Assert
        output.WriteLine($"500 rows: {watch.ElapsedMilliseconds} ms from send to result");
        AssertSucceeded(result, message, 500);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        (await database.TransactionsAsync(account)).Should().HaveCount(500);
    }

    // ------------------------------------------------------------------ resend and redelivery

    /// <summary>
    ///     (EN) Five copies sent at once, then the same batch run again with another file name, run and correlation id, keep
    ///     one set of transactions; every copy is answered as a success with the row count.<br />
    ///     (VI) Năm bản gửi cùng lúc, rồi cùng lô chạy lại với tên file, mã run và correlation id khác, chỉ giữ một bộ giao
    ///     dịch; bản nào cũng được trả kết quả thành công với số dòng.
    /// </summary>
    [Fact]
    public async Task Import_ShouldWriteOnce_WhenTheBatchIsSentAgain()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var message = Upload(owner, account, Row("first"), Row("second"), Row("third"));
        var rerun = Copy(message);
        rerun.CorrelationId = Guid.CreateVersion7();
        rerun.RunId = Guid.CreateVersion7();
        rerun.FileName = "renamed.xlsx";
        rerun.UploadedAt = message.UploadedAt.AddDays(1);

        // Act
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => host.SendAsync(message)));
        await WaitUntilAsync(() => host.Results(message).Count >= 5, Wait, "five results");
        await host.SendAsync(rerun);
        var again = await host.ResultAsync(rerun);

        // Assert
        host.Results(message).Should().HaveCount(5).And
            .OnlyContain(result => result.Success && result.ProcessedCount == 3);
        AssertSucceeded(again, rerun, 3);
        (await database.TransactionsAsync(account)).Should().HaveCount(3);
        (await database.RecordsAsync(account)).Should().ContainSingle();
        (await host.DeadLettersAsync(0)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) The broker connection is lost after the batch was committed and before the message was acknowledged: the
    ///     redelivered message writes nothing more and is answered as a success.<br />
    ///     (VI) Mất kết nối broker sau khi lô đã commit và trước khi xác nhận message: message được giao lại không ghi thêm
    ///     và được trả kết quả thành công.
    /// </summary>
    [Fact]
    public async Task Import_ShouldWriteOnce_WhenTheBrokerRedeliversAfterTheCommit()
    {
        // Arrange
        await using var relay = TcpRelay.ToRabbitMq();
        await using var host = await ImportHost.StartAsync(database, brokerRelay: relay);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var message = Upload(owner, account, Row("first"), Row("second"));
        var cut = 0;
        host.Calls.AfterCommit = async () =>
        {
            if (Interlocked.Exchange(ref cut, 1) != 0) return;
            relay.Cut();
            await Task.Delay(1000);
            relay.Restore();
        };

        // Act
        await host.SendAsync(message);
        await WaitUntilAsync(() => host.Redelivered.Contains(message.CorrelationId)
                                   && host.Calls.Of(message).Count(call => call.Ended != 0) >= 2
                                   && host.Results(message).Count > 0, TimeSpan.FromSeconds(60), "a redelivery");

        // Assert
        (await host.SettledResultsAsync(message)).Should()
            .OnlyContain(result => result.Success && result.ProcessedCount == 2);
        (await database.TransactionsAsync(account)).Should().HaveCount(2);
        (await database.RecordsAsync(account)).Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) Publishing the result fails after the commit: the sender is never told that the written batch failed, and the
    ///     message, sent back from the error queue if it went there, is answered as a success without a second set.<br />
    ///     (VI) Phát kết quả lỗi sau khi đã commit: bên gửi không bao giờ được báo lô đã ghi là thất bại, và message, được
    ///     chuyển lại từ hàng lỗi nếu đã vào đó, được trả thành công mà không tạo bộ thứ hai.
    /// </summary>
    [Fact]
    public async Task Import_ShouldAnswerSuccessWithoutASecondSet_WhenPublishingTheResultFailsAfterTheCommit()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var message = Upload(owner, account, Row("first"), Row("second"));
        host.FailNextResult(message);

        // Act
        await host.SendAsync(message);
        var deadline = Stopwatch.StartNew();
        while (host.Results(message).Count == 0)
        {
            deadline.Elapsed.Should().BeLessThan(Wait, "the batch must still be answered");
            foreach (var letter in await host.DeadLettersAsync(0))
                await host.SendBackAsync(letter);
            await Task.Delay(200);
        }

        // Assert
        host.PublishFailures.Should().Be(1, "otherwise nothing was proven");
        (await host.SettledResultsAsync(message)).Should()
            .OnlyContain(result => result.Success && result.ProcessedCount == 2);
        (await database.TransactionsAsync(account)).Should().HaveCount(2);
    }

    /// <summary>
    ///     (EN) A BatchId that was used is refused for other content and for another account: nothing more is written, the
    ///     result and the error queue name the reused key.<br />
    ///     (VI) BatchId đã dùng bị từ chối khi nội dung khác hoặc account khác: không ghi thêm, kết quả và hàng lỗi nêu mã
    ///     key đã dùng.
    /// </summary>
    [Fact]
    public async Task Import_ShouldRefuseAUsedBatchId_WhenContentOrAccountDiffers()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var otherAccount = await database.AddAccountAsync(owner);
        var first = Upload(owner, account, Row("first"));
        await host.SendAsync(first);
        AssertSucceeded(await host.ResultAsync(first), first, 1);
        var otherContent = Copy(first);
        otherContent.CorrelationId = Guid.CreateVersion7();
        otherContent.TransactionData[0].SpentAmount = 11m;
        var movedAccount = Copy(first);
        movedAccount.CorrelationId = Guid.CreateVersion7();
        movedAccount.AccountId = otherAccount;

        foreach (var refused in new[] { otherContent, movedAccount })
        {
            // Act
            await host.SendAsync(refused);
            var result = await host.ResultAsync(refused);

            // Assert
            AssertRefused(result, refused, "idempotency_key_reused");
            AssertDeadLetter(await host.DeadLetterAsync(refused), "idempotency_key_reused");
        }

        (await database.TransactionsAsync(account)).Should().ContainSingle();
        (await database.TransactionsAsync(otherAccount)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) A refused batch leaves no key behind: after the cause is fixed, the message moved back from the error queue
    ///     is written as a new batch.<br />
    ///     (VI) Lô bị từ chối không để lại key: sau khi sửa nguyên nhân, message chuyển lại từ hàng lỗi được ghi như lô mới.
    /// </summary>
    [Fact]
    public async Task Import_ShouldWriteTheBatch_WhenItIsSentBackAfterTheCauseIsFixed()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner, new DateOnly(2026, 4, 1));
        var message = Upload(owner, account, Row("first"), Row("second"));
        await host.SendAsync(message);
        AssertRefused(await host.ResultAsync(message), message, "transaction_before_init_date", 0, 1);
        var letter = await host.DeadLetterAsync(message);
        await database.ExecuteAsync($"UPDATE accounts SET init_date = DATE '2026-01-01' WHERE id = '{account}'");

        // Act
        await host.SendBackAsync(letter);
        await WaitUntilAsync(() => host.Results(message).Count >= 2, Wait, "the second result");

        // Assert
        AssertSucceeded(host.Results(message)[1], message, 2);
        (await database.TransactionsAsync(account)).Should().HaveCount(2);
    }

    // ------------------------------------------------------------------ rejections

    /// <summary>
    ///     (EN) A message with only one of AccountId and BatchId, with both and no OwnerId, or with an empty id writes
    ///     nothing, is answered with invalid_request and reaches the error queue without a retry.<br />
    ///     (VI) Message chỉ có một trong AccountId và BatchId, có cả hai mà thiếu OwnerId, hoặc có id rỗng thì không ghi gì,
    ///     được trả invalid_request và vào hàng lỗi không qua thử lại.
    /// </summary>
    [Fact]
    public async Task Import_ShouldRefuseTheMessage_WhenImportFieldsAreMissingOrEmpty()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        (string Case, Action<UploadTransactionDataMessage> Break)[] cases =
        [
            ("account without batch", message => message.BatchId = null),
            ("batch without account", message => message.AccountId = null),
            ("no owner", message => message.OwnerId = null),
            ("account only", message => (message.BatchId, message.OwnerId) = (null, null)),
            ("batch only", message => (message.AccountId, message.OwnerId) = (null, null)),
            ("empty owner", message => message.OwnerId = Guid.Empty),
            ("empty account", message => message.AccountId = Guid.Empty),
            ("empty batch", message => message.BatchId = Guid.Empty),
            ("empty account without batch", message => (message.AccountId, message.BatchId) = (Guid.Empty, null))
        ];

        foreach (var (name, breakIt) in cases)
        {
            var message = Upload(owner, account, Row(TextMarker));
            breakIt(message);

            // Act
            await host.SendAsync(message);
            var result = await host.ResultAsync(message);

            // Assert
            using var scope = new AssertionScope(name);
            AssertRefused(result, message, "invalid_request");
            AssertDeadLetter(await host.DeadLetterAsync(message), "invalid_request");
            (await host.SettledResultsAsync(message)).Should().ContainSingle();
        }

        (await database.TransactionsAsync(account)).Should().BeEmpty();
        (await database.RecordsAsync(account)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) A message whose JSON says "transactionData": null is refused at once: one result with invalid_request and no
    ///     failed row, and it reaches the error queue without a retry.<br />
    ///     (VI) Message có JSON ghi "transactionData": null bị từ chối ngay: một kết quả invalid_request với không dòng lỗi
    ///     nào, và vào hàng lỗi không qua thử lại.
    /// </summary>
    [Fact]
    public async Task Import_ShouldRefuseTheMessageAtOnce_WhenTransactionDataIsNull()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var message = Upload(owner, await database.AddAccountAsync(owner));
        // A typed send may leave nulls out, so the body is written by hand.
        var body = JsonSerializer.SerializeToNode(message, JsonSerializerOptions.Web)!.AsObject();
        body["transactionData"] = null;

        // Act
        await host.SendRawAsync(body);
        var result = await host.ResultAsync(message);

        // Assert
        AssertRefused(result, message, "invalid_request");
        result.FailedCount.Should().Be(0);
        AssertDeadLetter(await host.DeadLetterAsync(message), "invalid_request");
        host.Calls.All.Should().BeEmpty();
        (await host.SettledResultsAsync(message)).Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) A batch that the rules refuse writes no transaction, key or mark, is tried once, and both the one result and
    ///     the error queue name its code and every failed row, without any row content.<br />
    ///     (VI) Lô bị quy tắc từ chối không ghi giao dịch, key hay dấu nào, chỉ thử một lần, và kết quả duy nhất cùng hàng
    ///     lỗi đều nêu mã và mọi dòng lỗi, không kèm nội dung dòng.
    /// </summary>
    [Fact]
    public async Task Import_ShouldRefuseTheWholeBatchAtOnce_WhenTheBatchBreaksARule()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var dated = await database.AddAccountAsync(owner, new DateOnly(2026, 3, 10));
        var foreign = await database.AddAccountAsync(Guid.CreateVersion7());
        var deleted = await database.AddAccountAsync(owner);
        await database.ExecuteAsync($"UPDATE accounts SET is_deleted = 'deleted' WHERE id = '{deleted}'");
        var missing = Guid.CreateVersion7();

        var negative = Row(TextMarker);
        negative.RevenueAmount = -5m;
        negative.SpentAmount = null;
        var undated = Row(TextMarker);
        undated.TransactionDate = null;
        var noAmount = Row(TextMarker);
        noAmount.SpentAmount = null;
        var zeroAmounts = Row(TextMarker);
        (zeroAmounts.RevenueAmount, zeroAmounts.SpentAmount) = (0m, 0m);
        var negativeSpent = Row(TextMarker);
        negativeSpent.SpentAmount = -1m;
        var longReference = Row(TextMarker);
        longReference.Reference = new string('r', 51);
        TransactionDataRow At(int month, int day, int hour, int minute)
        {
            var row = Row(TextMarker);
            row.TransactionDate = new DateTime(2026, month, day, hour, minute, 0);
            return row;
        }

        (string Case, Guid Account, TransactionDataRow[] Rows, string Code, int[] Indexes)[] cases =
        [
            ("no rows", account, [], "invalid_request", []),
            ("501 rows", account, Enumerable.Range(0, 501).Select(_ => Row(TextMarker)).ToArray(), "invalid_request",
                []),
            ("negative amount", account, [Row(TextMarker), negative], "invalid_request", [1]),
            ("bad rows together", account,
                [Row(TextMarker), undated, noAmount, zeroAmounts, negativeSpent, longReference, Row(TextMarker)],
                "invalid_request", [1, 2, 3, 4, 5]),
            ("before InitDate", dated, [At(3, 10, 0, 30), At(3, 9, 23, 30), At(3, 12, 9, 0), At(3, 1, 9, 0)],
                "transaction_before_init_date", [1, 3]),
            ("account of another owner", foreign, [Row(TextMarker)], "account_not_found", []),
            ("missing account", missing, [Row(TextMarker)], "account_not_found", []),
            ("deleted account", deleted, [Row(TextMarker)], "account_not_found", [])
        ];

        foreach (var (name, target, rows, code, indexes) in cases)
        {
            var message = Upload(owner, target, rows);

            // Act
            await host.SendAsync(message);
            var result = await host.ResultAsync(message);

            // Assert
            using var scope = new AssertionScope(name);
            AssertRefused(result, message, code, indexes);
            var letter = await host.DeadLetterAsync(message);
            AssertDeadLetter(letter, code, indexes);
            string.Join('\n', letter.Headers.Values).Should().NotContain(TextMarker).And.NotContain(AmountMarker);
            JsonSerializer.Serialize(result).Should().NotContain(TextMarker).And.NotContain(AmountMarker);
            host.Calls.Of(message).Count.Should().BeLessThanOrEqualTo(1, "a refused batch is not tried again");
            (await host.SettledResultsAsync(message)).Should().ContainSingle();
        }

        foreach (var target in new[] { account, dated, foreign, deleted, missing })
        {
            (await database.TransactionsAsync(target)).Should().BeEmpty();
            (await database.RecordsAsync(target)).Should().BeEmpty();
            (await database.MarksAsync(target)).Should().BeEmpty();
        }
    }

    /// <summary>
    ///     (EN) A database error that is not a lost connection is tried once and answered with persistence_error; the error
    ///     queue does not carry the database message, which here repeats the row.<br />
    ///     (VI) Lỗi database không phải mất kết nối chỉ thử một lần và được trả persistence_error; hàng lỗi không mang
    ///     message của database, ở đây lặp lại nội dung dòng.
    /// </summary>
    [Fact]
    public async Task Import_ShouldDeadLetterAtOnceWithoutTheDatabaseMessage_WhenTheDatabaseRefusesTheWrite()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        await database.RefuseInsertsAsync(account);
        var message = Upload(owner, account, Row(TextMarker));

        // Act
        await host.SendAsync(message);
        var result = await host.ResultAsync(message);
        var letter = await host.DeadLetterAsync(message);

        // Assert
        AssertRefused(result, message, "persistence_error");
        AssertDeadLetter(letter, "persistence_error");
        string.Join('\n', letter.Headers.Values).Should().NotContain(TextMarker);
        host.Calls.Of(message).Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) Twenty refused batches, half of them for the same account, do not stop the good batch that follows.<br />
    ///     (VI) Hai mươi lô bị từ chối, một nửa cùng account, không chặn lô tốt đến sau.
    /// </summary>
    [Fact]
    public async Task Import_ShouldStillWriteAGoodBatch_WhenTwentyBadBatchesCameBefore()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var bad = Enumerable.Range(0, 20).Select(index =>
        {
            var row = Row("bad");
            if (index % 2 == 0) row.SpentAmount = -1m;
            return Upload(owner, index % 2 == 0 ? account : Guid.CreateVersion7(), row);
        }).ToList();
        foreach (var message in bad) await host.SendAsync(message);
        await WaitUntilAsync(() => bad.All(message => host.Results(message).Count > 0), Wait, "20 refusals");
        var good = Upload(owner, account, Row("good"));

        // Act
        await host.SendAsync(good);
        var result = await host.ResultAsync(good);

        // Assert
        AssertSucceeded(result, good, 1);
        (await host.DeadLettersAsync(20)).Should().HaveCount(20);
    }

    // ------------------------------------------------------------------ balance lock

    /// <summary>
    ///     (EN) A batch with rows in the locked region writes nothing and is tried once; the result and the error queue name
    ///     transaction_balance_locked and exactly those rows, without the locked date. After the unlock, the message sent
    ///     back from the error queue is written under the same BatchId.<br />
    ///     (VI) Lô có dòng trong đoạn khóa không ghi gì và chỉ thử một lần; kết quả và hàng lỗi nêu
    ///     transaction_balance_locked và đúng các dòng đó, không kèm ngày khóa. Sau khi mở khóa, message chuyển lại từ hàng
    ///     lỗi được ghi với cùng BatchId.
    /// </summary>
    [Fact]
    public async Task Import_ShouldRefuseTheBatchUntilUnlocked_WhenRowsAreInTheLockedRegion()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        // Stored as UTC: 03:00 of 10 March in UTC+7.
        var marker = await database.AddTransactionAsync(owner, account, new DateTime(2026, 3, 9, 20, 0, 0), 3, 0m);
        await host.LockThroughAsync(owner, account, marker);
        TransactionDataRow At(int day, int hour, int minute = 0, int second = 0)
        {
            var row = Row("locked region");
            row.TransactionDate = new DateTime(2026, 3, day, hour, minute, second);
            return row;
        }

        // The row at the instant of the marker gets a higher No, so it is after it.
        var message = Upload(owner, account, At(20, 9), At(5, 9), At(10, 2, 59, 59), At(10, 3), At(9, 23));

        // Act
        await host.SendAsync(message);
        var result = await host.ResultAsync(message);
        var letter = await host.DeadLetterAsync(message);

        // Assert
        AssertRefused(result, message, "transaction_balance_locked", 1, 2, 4);
        AssertDeadLetter(letter, "transaction_balance_locked");
        Regex.Matches(letter.Header("MT-Fault-Message")!, @"\d+").Select(match => match.Value)
            .Should().Equal("1", "2", "4");
        string.Join('\n', letter.Headers.Values).Should().NotContain("2026-03-10");
        host.Calls.Of(message).Should().ContainSingle();
        (await host.SettledResultsAsync(message)).Should().ContainSingle();
        (await database.TransactionsAsync(account)).Should().BeEmpty();
        (await database.RecordsAsync(account)).Should().BeEmpty();

        // Act
        await host.UnlockAsync(owner, account);
        await host.SendBackAsync(letter);
        await WaitUntilAsync(() => host.Results(message).Count >= 2, Wait, "the second result");

        // Assert
        AssertSucceeded(host.Results(message)[1], message, 5);
        (await database.TransactionsAsync(account)).Should().HaveCount(5);
        (await database.RecordsAsync(account)).Should().ContainSingle()
            .Which.IdempotencyKey.Should().Be(message.BatchId.ToString());
    }

    /// <summary>
    ///     (EN) A batch that was written and locked afterwards is still answered with its success when it comes again, and
    ///     writes nothing more, while the same rows under a new BatchId are refused.<br />
    ///     (VI) Lô đã ghi rồi mới bị khóa vẫn được trả thành công khi đến lại và không ghi thêm, còn cùng các dòng với
    ///     BatchId mới thì bị từ chối.
    /// </summary>
    [Fact]
    public async Task Import_ShouldAnswerTheOldSuccess_WhenTheRowsWereLockedAfterTheWrite()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var later = Row("later");
        later.TransactionDate = new DateTime(2026, 3, 11, 9, 0, 0);
        var message = Upload(owner, account, Row("earlier"), later);
        await host.SendAsync(message);
        AssertSucceeded(await host.ResultAsync(message), message, 2);
        // A lock needs the balances of the rows.
        await host.RecalculateAsync(owner, account);
        var marker = (await database.TransactionsAsync(account)).Single(row => row.Description == "later");
        await host.LockThroughAsync(owner, account, marker.Id);
        var resent = Copy(message);
        resent.CorrelationId = Guid.CreateVersion7();
        var newBatch = Copy(message);
        (newBatch.CorrelationId, newBatch.BatchId) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        // Act
        await host.SendAsync(resent);
        var again = await host.ResultAsync(resent);
        await host.SendAsync(newBatch);
        var refused = await host.ResultAsync(newBatch);

        // Assert
        AssertSucceeded(again, resent, 2);
        // The later row would go after the marker, which has its instant and a lower No.
        AssertRefused(refused, newBatch, "transaction_balance_locked", 0);
        (await database.TransactionsAsync(account)).Should().HaveCount(2);
        (await database.RecordsAsync(account)).Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) When the service accepts the rows and the lock trigger of the database refuses them, the code is kept, no row
    ///     is named and the batch is tried once.<br />
    ///     (VI) Khi service nhận các dòng còn trigger khóa của database từ chối, mã được giữ, không dòng nào được nêu và lô
    ///     chỉ thử một lần.
    /// </summary>
    [Fact]
    public async Task Import_ShouldRefuseWithoutRowIndexes_WhenTheLockTriggerRefusesTheWrite()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var marker = await database.AddTransactionAsync(owner, account, new DateTime(2026, 3, 1, 9, 0, 0), 1, 0m);
        await host.LockThroughAsync(owner, account, marker);
        await database.BackdateInsertsAsync(account);
        var message = Upload(owner, account, Row("after the marker"));

        // Act
        await host.SendAsync(message);
        var result = await host.ResultAsync(message);
        var letter = await host.DeadLetterAsync(message);

        // Assert
        AssertRefused(result, message, "transaction_balance_locked");
        AssertDeadLetter(letter, "transaction_balance_locked");
        letter.Header("MT-Fault-Message").Should().Be("transaction_balance_locked");
        host.Calls.Of(message).Should().ContainSingle();
        (await host.SettledResultsAsync(message)).Should().ContainSingle();
        (await database.TransactionsAsync(account)).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ switch off and extract only

    /// <summary>
    ///     (EN) Without ImportPersistence:Enabled nothing is written and every message keeps today's count of valid rows, even
    ///     a complete one or one with a missing field.<br />
    ///     (VI) Không có ImportPersistence:Enabled thì không ghi gì và mọi message giữ cách kiểm đếm hiện nay, kể cả message
    ///     đủ trường hay thiếu trường.
    /// </summary>
    [Fact]
    public async Task Import_ShouldOnlyCountRows_WhenTheSwitchIsNotSet()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database, enabled: null);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var complete = Upload(owner, account, CountedRow(), CountedRow());
        var partial = Upload(owner, account, CountedRow(), Row("zero amount"));
        partial.BatchId = null;

        foreach (var (message, processed) in new[] { (complete, 2), (partial, 1) })
        {
            // Act
            await host.SendAsync(message);
            var result = await host.ResultAsync(message);

            // Assert
            AssertCounted(result, processed, 2 - processed);
        }

        host.Calls.All.Should().BeEmpty();
        (await database.TransactionsAsync(account)).Should().BeEmpty();
        (await host.DeadLettersAsync(0)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) With the switch on, a message with neither AccountId nor BatchId is extract only, with or without OwnerId: it
    ///     is counted as today, writes nothing and reaches no error queue.<br />
    ///     (VI) Khi công tắc bật, message không có AccountId lẫn BatchId là chỉ trích xuất, có hay không có OwnerId: được đếm
    ///     như hiện nay, không ghi và không vào hàng lỗi.
    /// </summary>
    [Fact]
    public async Task Import_ShouldOnlyCountRows_WhenTheMessageIsExtractOnly()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);

        foreach (var owner in new Guid?[] { null, Guid.CreateVersion7() })
        {
            var message = Upload(Guid.Empty, Guid.Empty, CountedRow(), Row("zero amount"));
            (message.OwnerId, message.AccountId, message.BatchId) = (owner, null, null);

            // Act
            await host.SendAsync(message);
            var result = await host.ResultAsync(message);

            // Assert
            AssertCounted(result, 1, 1);
        }

        host.Calls.All.Should().BeEmpty();
        (await host.DeadLettersAsync(0)).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ retry and order

    /// <summary>
    ///     (EN) With the shipped retry delays, a busy account is tried again after a few seconds and succeeds; the next
    ///     message of that account waits until then, and only success results are published.<br />
    ///     (VI) Với độ trễ thử lại đang phát hành, account bận được thử lại sau vài giây và thành công; message sau của account
    ///     đó chờ tới lúc ấy, và chỉ có kết quả thành công.
    /// </summary>
    [Fact]
    public async Task Import_ShouldRetryABusyAccountBeforeItsNextMessage_WhenTheLockIsReleased()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var first = Upload(owner, account, Row("first"));
        var second = Upload(owner, account, Row("second"));
        await using var held = await database.LockAccountAsync(owner, account);

        // Act
        await host.SendAsync(first);
        await WaitUntilAsync(() => host.Calls.Of(first).Count == 1, Wait, "the first attempt");
        await host.SendAsync(second);
        await WaitUntilAsync(() => host.Calls.Of(first)[0].Ended != 0, Wait, "the end of the first attempt");
        await held.DisposeAsync();
        await WaitUntilAsync(() => host.Results(first).Count > 0 && host.Results(second).Count > 0, Wait,
            "both results");

        // Assert
        host.Calls.All.Select(call => call.Key).Should().Equal(first.BatchId.ToString(), first.BatchId.ToString(),
            second.BatchId.ToString());
        var attempts = host.Calls.Of(first);
        Stopwatch.GetElapsedTime(attempts[0].Ended, attempts[1].Started).Should()
            .BeGreaterThan(TimeSpan.FromSeconds(3)).And.BeLessThan(TimeSpan.FromSeconds(20));
        AssertSucceeded((await host.SettledResultsAsync(first)).Should().ContainSingle().Subject, first, 1);
        AssertSucceeded((await host.SettledResultsAsync(second)).Should().ContainSingle().Subject, second, 1);
        (await host.DeadLettersAsync(0)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) An account that stays busy is tried six times, each in its own scope of the owner, then reaches the error
    ///     queue with one account_busy result, while batches of other accounts are written in the meantime.<br />
    ///     (VI) Account bận mãi được thử sáu lần, mỗi lần một scope riêng của owner, rồi vào hàng lỗi với một kết quả
    ///     account_busy, còn lô của account khác vẫn được ghi trong lúc đó.
    /// </summary>
    [Fact]
    public async Task Import_ShouldDeadLetterAfterFiveRetriesWithoutBlockingOthers_WhenAnAccountStaysBusy()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database, fastRetry: true);
        var owner = Guid.CreateVersion7();
        var busyAccount = await database.AddAccountAsync(owner);
        var busy = Upload(owner, busyAccount, Row("busy"));
        var others = new List<UploadTransactionDataMessage>();
        for (var index = 0; index < 3; index++)
            others.Add(Upload(owner, await database.AddAccountAsync(owner), Row("other")));
        await using var held = await database.LockAccountAsync(owner, busyAccount);

        // Act
        await host.SendAsync(busy);
        await WaitUntilAsync(() => host.Calls.Of(busy).Count == 1, Wait, "the first attempt");
        foreach (var other in others) await host.SendAsync(other);
        // Two of three, so that one account sharing the partition of the busy one does not fail the case.
        await WaitUntilAsync(() => others.Count(other => host.Results(other).Any(result => result.Success)) >= 2,
            TimeSpan.FromSeconds(10), "the other accounts");
        var busyWasPending = host.Results(busy).Count == 0;
        var result = await host.ResultAsync(busy, TimeSpan.FromSeconds(100));
        var letter = await host.DeadLetterAsync(busy);

        // Assert
        busyWasPending.Should().BeTrue();
        AssertRefused(result, busy, "account_busy");
        var attempts = host.Calls.Of(busy);
        attempts.Should().HaveCount(6);
        attempts.Select(call => call.Scope).Distinct().Should().HaveCount(6);
        attempts.Should().OnlyContain(call => call.Owner == owner);
        AssertDeadLetter(letter, "account_busy", retries: 5);
        (await host.SettledResultsAsync(busy)).Should().ContainSingle();
        (await database.TransactionsAsync(busyAccount)).Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) With the database unreachable, each of 21 messages is tried six times and answered once with
    ///     persistence_error: no failure of one message stops the attempts of another.<br />
    ///     (VI) Khi mất database, mỗi message trong 21 message được thử sáu lần và trả một lần persistence_error: lỗi của
    ///     message này không chặn lượt thử của message khác.
    /// </summary>
    [Fact]
    public async Task Import_ShouldTryEveryMessageSixTimes_WhenTheDatabaseIsLost()
    {
        // Arrange
        await using var relay = TcpRelay.To(database.Server.Host!, database.Server.Port);
        await using var host = await ImportHost.StartAsync(database, fastRetry: true, databaseRelay: relay);
        var owner = Guid.CreateVersion7();
        var messages = new List<UploadTransactionDataMessage>();
        for (var index = 0; index < 21; index++)
            messages.Add(Upload(owner, await database.AddAccountAsync(owner), Row(TextMarker)));
        relay.Cut();

        // Act
        foreach (var message in messages) await host.SendAsync(message);
        await WaitUntilAsync(() => messages.All(message => host.Results(message).Count > 0),
            TimeSpan.FromSeconds(100), "21 results");
        var letters = await host.DeadLettersAsync(21);

        // Assert
        using var scope = new AssertionScope();
        foreach (var message in messages)
        {
            host.Calls.Of(message).Should().HaveCount(6);
            AssertRefused(host.Results(message)[0], message, "persistence_error");
            host.Results(message).Should().ContainSingle();
        }

        letters.Should().HaveCount(21);
        foreach (var letter in letters) AssertDeadLetter(letter, "persistence_error", retries: 5);
    }

    /// <summary>
    ///     (EN) A connection lost in the middle of the insert, where the error arrives wrapped in another exception, is
    ///     retried and the batch is written once.<br />
    ///     (VI) Mất kết nối giữa lúc insert, khi lỗi đến trong một exception bọc ngoài, được thử lại và lô được ghi một lần.
    /// </summary>
    [Fact]
    public async Task Import_ShouldRetryAndWriteOnce_WhenTheConnectionIsLostDuringTheWrite()
    {
        // Arrange
        await using var relay = TcpRelay.To(database.Server.Host!, database.Server.Port);
        await using var host = await ImportHost.StartAsync(database, fastRetry: true, databaseRelay: relay);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        await database.StallFirstInsertAsync(account);
        var message = Upload(owner, account, Row("stalled"));

        // Act
        await host.SendAsync(message);
        var watch = Stopwatch.StartNew();
        while (!await database.IsStalledAsync())
        {
            watch.Elapsed.Should().BeLessThan(Wait, "the insert must be running when the connection is cut");
            await Task.Delay(20);
        }

        relay.Cut();
        relay.Restore();
        var result = await host.ResultAsync(message);

        // Assert
        AssertSucceeded(result, message, 1);
        host.Calls.Of(message).Should().HaveCount(2);
        (await host.SettledResultsAsync(message)).Should().ContainSingle();
        (await database.TransactionsAsync(account)).Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) Messages of one account never run at the same time, and every one of them is written.<br />
    ///     (VI) Message cùng account không bao giờ chạy chồng nhau, và message nào cũng được ghi.
    /// </summary>
    [Fact]
    public async Task Import_ShouldRunOneMessageAtATime_WhenMessagesShareAnAccount()
    {
        // Arrange
        await using var host = await ImportHost.StartAsync(database);
        var owner = Guid.CreateVersion7();
        var account = await database.AddAccountAsync(owner);
        var messages = Enumerable.Range(0, 6).Select(index => Upload(owner, account, Row($"row {index}"))).ToList();
        host.Calls.Delay = TimeSpan.FromMilliseconds(300);

        // Act
        await Task.WhenAll(messages.Select(host.SendAsync));
        await WaitUntilAsync(() => messages.All(message => host.Results(message).Count > 0), Wait, "six results");

        // Assert
        host.Calls.MostAtOnce.Should().Be(1);
        (await database.TransactionsAsync(account)).Select(row => row.No).Should()
            .BeEquivalentTo(new double?[] { 1, 2, 3, 4, 5, 6 });
    }

    // ------------------------------------------------------------------ helpers

    private static TransactionDataRow Row(string description) => new()
    {
        TransactionDate = new DateTime(2026, 3, 10, 9, 0, 0), Description = description,
        SpentAmount = decimal.Parse(AmountMarker, System.Globalization.CultureInfo.InvariantCulture)
    };

    // A row that today's counting accepts: it has a description, a date and a non-zero Amount.
    private static TransactionDataRow CountedRow()
    {
        var row = Row("counted");
        row.Amount = 10;
        return row;
    }

    private static UploadTransactionDataMessage Upload(Guid owner, Guid account, params TransactionDataRow[] rows) =>
        new()
        {
            CorrelationId = Guid.CreateVersion7(), FileName = "statement.xlsx", UploadedAt = DateTime.UtcNow,
            OwnerId = owner, RunId = Guid.CreateVersion7(), AccountId = account, BatchId = Guid.CreateVersion7(),
            TransactionData = [.. rows]
        };

    private static UploadTransactionDataMessage Copy(UploadTransactionDataMessage message) =>
        JsonSerializer.Deserialize<UploadTransactionDataMessage>(JsonSerializer.Serialize(message))!;

    private static void AssertSucceeded(TransactionProcessedMessage result, UploadTransactionDataMessage message,
        int rows)
    {
        using var scope = new AssertionScope();
        result.Success.Should().BeTrue();
        result.ProcessedCount.Should().Be(rows);
        result.FailedCount.Should().Be(0);
        result.Errors.Should().BeEmpty();
        result.ErrorCode.Should().BeNull();
        (result.FailedRowIndexes ?? []).Should().BeEmpty();
        result.BatchId.Should().Be(message.BatchId);
        result.RunId.Should().Be(message.RunId);
    }

    private static void AssertRefused(TransactionProcessedMessage result, UploadTransactionDataMessage message,
        string code, params int[] rowIndexes)
    {
        using var scope = new AssertionScope();
        result.Success.Should().BeFalse();
        result.ProcessedCount.Should().Be(0);
        result.ErrorCode.Should().Be(code);
        result.Errors.Should().Equal(code);
        (result.FailedRowIndexes ?? []).Should().BeEquivalentTo(rowIndexes);
        result.BatchId.Should().Be(message.BatchId);
        result.RunId.Should().Be(message.RunId);
    }

    private static void AssertCounted(TransactionProcessedMessage result, int processed, int failed)
    {
        using var scope = new AssertionScope();
        result.Success.Should().Be(failed == 0);
        result.ProcessedCount.Should().Be(processed);
        result.FailedCount.Should().Be(failed);
        result.Errors.Should().HaveCount(failed);
        result.Errors.Where(error => !error.Contains("Transaction amount cannot be zero")).Should().BeEmpty();
        result.ErrorCode.Should().BeNull();
    }

    private static void AssertDeadLetter(DeadLetter letter, string code, int[]? rowIndexes = null, int retries = 0)
    {
        using var scope = new AssertionScope();
        letter.Header("MT-Fault-ExceptionType").Should().Contain("ImportBatchException");
        var reason = letter.Header("MT-Fault-Message");
        reason.Should().Contain(code);
        foreach (var index in rowIndexes ?? []) reason.Should().MatchRegex($@"\b{index}\b");
        letter.Header("MT-Fault-RetryCount").Should().Be(retries == 0 ? null : retries.ToString());
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > timeout) throw new TimeoutException($"Timed out waiting for {what}.");
            await Task.Delay(50);
        }
    }

    // ------------------------------------------------------------------ fixtures

    /// <summary>
    ///     (EN) One migrated database for the class; every case uses its own owners and accounts.<br />
    ///     (VI) Một database đã migrate cho cả lớp; mỗi ca dùng owner và account riêng.
    /// </summary>
    public sealed class ImportDatabase : IAsyncLifetime
    {
        private readonly string _name = $"thm34_import_{Guid.NewGuid():N}";

        internal NpgsqlConnectionStringBuilder Server { get; private set; } = null!;

        internal string ConnectionString { get; private set; } = string.Empty;

        /// <inheritdoc />
        public async Task InitializeAsync()
        {
            var configured = ExternalBackend.Require("TIHOMO_TEST_PG");
            Thm3PostgresFixture.EnsureLoopbackHost(configured);
            AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
            Server = new NpgsqlConnectionStringBuilder(configured);
            ConnectionString = new NpgsqlConnectionStringBuilder(configured) { Database = _name }.ConnectionString;
            await ExecuteOnServerAsync($"CREATE DATABASE \"{_name}\"");
            await using var context =
                new CoreFinanceDbContext(DesignTimeDbContextFactory.CreateOptions(ConnectionString), null!);
            await context.GetService<IMigrator>().MigrateAsync();
        }

        /// <inheritdoc />
        public async Task DisposeAsync()
        {
            await using (var own = new NpgsqlConnection(ConnectionString))
                NpgsqlConnection.ClearPool(own);
            await ExecuteOnServerAsync($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
        }

        internal async Task<Guid> AddAccountAsync(Guid owner, DateOnly? initDate = null)
        {
            await using var context = NewContext();
            var account = new Account
            {
                Id = Guid.CreateVersion7(), UserId = owner, Name = "Import account", Type = AccountType.Bank,
                Currency = "VND", InitDate = initDate
            };
            context.Accounts.Add(account);
            await context.SaveChangesAsync();
            return account.Id;
        }

        internal async Task<Guid> AddTransactionAsync(Guid owner, Guid account, DateTime date, double no,
            decimal? balance = null)
        {
            await using var context = NewContext();
            var transaction = new Transaction
            {
                Id = Guid.CreateVersion7(), UserId = owner, AccountId = account, TransactionDate = date, No = no,
                Balance = balance
            };
            context.Transactions.Add(transaction);
            await context.SaveChangesAsync();
            return transaction.Id;
        }

        internal async Task<List<Transaction>> TransactionsAsync(Guid account)
        {
            await using var context = NewContext();
            // The row added by a case itself has no description and is not part of an import.
            return await context.Transactions.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.AccountId == account && row.Description != null).ToListAsync();
        }

        internal async Task<List<IdempotencyRecord>> RecordsAsync(Guid account)
        {
            await using var context = NewContext();
            return await context.IdempotencyRecords.IgnoreQueryFilters().AsNoTracking()
                .Where(record => record.AccountId == account).ToListAsync();
        }

        internal async Task<List<AccountBalanceState>> MarksAsync(Guid account)
        {
            await using var context = NewContext();
            return await context.AccountBalanceStates.IgnoreQueryFilters().AsNoTracking()
                .Where(mark => mark.AccountId == account).ToListAsync();
        }

        internal async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        // The message of the database error repeats the row, as a constraint or trigger error can.
        internal Task RefuseInsertsAsync(Guid account) => ExecuteAsync($"""
            CREATE FUNCTION refuse_import() RETURNS trigger LANGUAGE plpgsql AS
            'BEGIN RAISE EXCEPTION ''refused %'', NEW.description; END';
            CREATE TRIGGER refuse_import BEFORE INSERT ON transactions FOR EACH ROW
            WHEN (NEW.account_id = '{account}') EXECUTE FUNCTION refuse_import();
            """);

        // Moves every insert on the account into its locked region after the service accepted it. Triggers of one event run
        // in the order of their names, so this one runs before the lock trigger.
        internal Task BackdateInsertsAsync(Guid account) => ExecuteAsync($"""
            CREATE FUNCTION backdate_import() RETURNS trigger LANGUAGE plpgsql AS
            'BEGIN NEW.transaction_date := timestamp ''2026-01-01''; RETURN NEW; END';
            CREATE TRIGGER a_backdate_import BEFORE INSERT ON transactions FOR EACH ROW
            WHEN (NEW.account_id = '{account}') EXECUTE FUNCTION backdate_import();
            """);

        // The first insert on the account stays busy for a while; a sequence is not rolled back, so later ones are not.
        internal Task StallFirstInsertAsync(Guid account) => ExecuteAsync($"""
            CREATE SEQUENCE stall_import_attempts;
            CREATE FUNCTION stall_import() RETURNS trigger LANGUAGE plpgsql AS
            'BEGIN IF nextval(''stall_import_attempts'') = 1 THEN PERFORM pg_sleep(3); END IF; RETURN NEW; END';
            CREATE TRIGGER stall_import BEFORE INSERT ON transactions FOR EACH ROW
            WHEN (NEW.account_id = '{account}') EXECUTE FUNCTION stall_import();
            """);

        internal async Task<bool> IsStalledAsync()
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'PgSleep'",
                connection);
            return (long)(await command.ExecuteScalarAsync())! > 0;
        }

        // Holds the same advisory lock as a write on this account, until disposed.
        internal async Task<NpgsqlConnection> LockAccountAsync(Guid owner, Guid account)
        {
            var connection = new NpgsqlConnection(
                new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false }.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT pg_advisory_lock(hashtextextended(@key, 0))", connection);
            command.Parameters.AddWithValue("key", $"account:{owner:N}:{account:N}");
            await command.ExecuteNonQueryAsync();
            return connection;
        }

        private CoreFinanceDbContext NewContext() => new(new DbContextOptionsBuilder<CoreFinanceDbContext>()
            .UseNpgsql(ConnectionString).UseSnakeCaseNamingConvention().Options, null!);

        private async Task ExecuteOnServerAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Server.ConnectionString)
                { Database = "postgres", Pooling = false }.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    private sealed record DeadLetter(
        Guid CorrelationId,
        IReadOnlyDictionary<string, string> Headers,
        BasicProperties Properties,
        byte[] Body)
    {
        public string? Header(string name) => Headers.GetValueOrDefault(name);
    }

    // One attempt to write a batch, as the real bulk service saw it.
    private sealed class BulkCall
    {
        public required string Key { get; init; }
        public required Guid AccountId { get; init; }
        public required Guid Owner { get; init; }
        public required object Scope { get; init; }
        public required long Started { get; init; }
        public long Ended { get; set; }
    }

    private sealed class CallRecorder
    {
        private readonly ConcurrentQueue<BulkCall> _calls = new();
        private readonly ConcurrentDictionary<Guid, int> _running = new();
        private int _mostAtOnce;

        public TimeSpan Delay { get; set; }
        public Func<Task>? AfterCommit { get; set; }
        public int MostAtOnce => _mostAtOnce;
        public IReadOnlyList<BulkCall> All => _calls.ToArray();

        public IReadOnlyList<BulkCall> Of(UploadTransactionDataMessage message) =>
            _calls.Where(call => call.Key == message.BatchId.ToString()).ToList();

        public async Task<T> RecordAsync<T>(BulkCall call, Func<Task<T>> write)
        {
            _calls.Enqueue(call);
            var running = _running.AddOrUpdate(call.AccountId, 1, (_, count) => count + 1);
            InterlockedMax(ref _mostAtOnce, running);
            try
            {
                await Task.Delay(Delay);
                var response = await write();
                if (AfterCommit is { } hook) await hook();
                return response;
            }
            finally
            {
                _running.AddOrUpdate(call.AccountId, 0, (_, count) => count - 1);
                call.Ended = Stopwatch.GetTimestamp();
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while (value > (seen = target) && Interlocked.CompareExchange(ref target, value, seen) != seen)
            {
            }
        }
    }

    // The real bulk service, with each call recorded around it.
    private sealed class RecordingBulkService(
        ITransactionBulkService service,
        ICurrentUserContext user,
        CallRecorder recorder) : ITransactionBulkService
    {
        public Task<TransactionBulkCreateResponse> CreateAsync(TransactionBulkCreateRequest request) =>
            recorder.RecordAsync(new BulkCall
            {
                Key = request.IdempotencyKey!, AccountId = request.AccountId, Owner = user.UserId, Scope = this,
                Started = Stopwatch.GetTimestamp()
            }, () => service.CreateAsync(request));
    }

    private sealed class ResultObserver : IPublishObserver, IConsumeObserver
    {
        private int _publishFailures;

        public ConcurrentQueue<TransactionProcessedMessage> Published { get; } = new();
        public ConcurrentDictionary<Guid, bool> FailNext { get; } = new();
        public ConcurrentDictionary<Guid, bool> Redelivered { get; } = new();
        public int PublishFailures => _publishFailures;

        public Task PrePublish<T>(PublishContext<T> context) where T : class
        {
            if (context.Message is not TransactionProcessedMessage result
                || !FailNext.TryRemove(result.CorrelationId, out _)) return Task.CompletedTask;
            Interlocked.Increment(ref _publishFailures);
            return Task.FromException(new InvalidOperationException("The result could not be published."));
        }

        public Task PostPublish<T>(PublishContext<T> context) where T : class
        {
            if (context.Message is TransactionProcessedMessage result) Published.Enqueue(result);
            return Task.CompletedTask;
        }

        public Task PublishFault<T>(PublishContext<T> context, Exception exception) where T : class =>
            Task.CompletedTask;

        public Task PreConsume<T>(ConsumeContext<T> context) where T : class
        {
            if (context.ReceiveContext.Redelivered && context.Message is UploadTransactionDataMessage message)
                Redelivered[message.CorrelationId] = true;
            return Task.CompletedTask;
        }

        public Task PostConsume<T>(ConsumeContext<T> context) where T : class => Task.CompletedTask;

        public Task ConsumeFault<T>(ConsumeContext<T> context, Exception exception) where T : class =>
            Task.CompletedTask;
    }

    // Other hosts on the broker publish the same message type; this host must receive only what a case sends to it.
    private sealed class OwnQueueOnly : IConfigureReceiveEndpoint
    {
        public ConcurrentQueue<string> Names { get; } = new();

        public void Configure(string name, IReceiveEndpointConfigurator configurator)
        {
            Names.Enqueue(name);
            configurator.ConfigureConsumeTopology = false;
        }
    }

    private sealed class ImportHost : IAsyncDisposable
    {
        private readonly ResultObserver _observer = new();
        private readonly OwnQueueOnly _endpoints = new();
        private readonly List<DeadLetter> _deadLetters = [];
        private WebApplicationFactory<Program> _factory = null!;
        private IBusControl? _bus;
        private IConnection _broker = null!;
        private string _queue = string.Empty;

        public CallRecorder Calls { get; } = new();

        public IReadOnlyCollection<Guid> Redelivered => _observer.Redelivered.Keys.ToList();

        public int PublishFailures => _observer.PublishFailures;

        // fastRetry shortens only the growth of the retry delays; the number of retries and the filter stay shipped.
        public static async Task<ImportHost> StartAsync(ImportDatabase database, bool? enabled = true,
            bool fastRetry = false, TcpRelay? brokerRelay = null, TcpRelay? databaseRelay = null)
        {
            var host = new ImportHost();
            try
            {
                await host.StartCoreAsync(database, enabled, fastRetry, brokerRelay, databaseRelay);
                return host;
            }
            catch
            {
                await host.DisposeAsync();
                throw;
            }
        }

        public async Task SendAsync(UploadTransactionDataMessage message)
        {
            var endpoint = await _bus!.GetSendEndpoint(new Uri($"exchange:{_queue}"));
            using var timeout = new CancellationTokenSource(Wait);
            await endpoint.Send(message, timeout.Token);
        }

        // Puts a message body on the queue as it is, in the envelope of MassTransit.
        public async Task SendRawAsync(JsonNode message)
        {
            var envelope = new JsonObject
            {
                ["messageId"] = Guid.CreateVersion7(),
                ["messageType"] = new JsonArray(MessageUrn.ForTypeString<UploadTransactionDataMessage>()),
                ["message"] = message
            };
            await using var channel = await _broker.CreateChannelAsync();
            await channel.BasicPublishAsync(_queue, string.Empty, true,
                new BasicProperties { ContentType = "application/vnd.masstransit+json" },
                Encoding.UTF8.GetBytes(envelope.ToJsonString()));
        }

        public Task LockThroughAsync(Guid owner, Guid account, Guid transaction) =>
            AsOwnerAsync(owner, async services =>
            {
                var version = await services.GetRequiredService<CoreFinanceDbContext>().Transactions
                    .Where(row => row.Id == transaction).Select(row => row.Version).SingleAsync();
                await services.GetRequiredService<IBalanceLockService>()
                    .LockAsync(account, transaction, new BalanceLockRequest { Version = version });
            });

        public Task UnlockAsync(Guid owner, Guid account) => AsOwnerAsync(owner, services =>
            services.GetRequiredService<IBalanceLockService>().UnlockAsync(account, new BalanceUnlockRequest()));

        // What the recalculation worker, which is off in this host, does for the mark of the account.
        public Task RecalculateAsync(Guid owner, Guid account) => AsOwnerAsync(owner, async services =>
        {
            var dueAt = await services.GetRequiredService<CoreFinanceDbContext>().AccountBalanceStates
                .Where(mark => mark.AccountId == account).Select(mark => mark.DueAt).SingleAsync();
            await services.GetRequiredService<IBalanceRecalculationService>().RecalculateAsync(account, dueAt);
        });

        private async Task AsOwnerAsync(Guid owner, Func<IServiceProvider, Task> operation)
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<CurrentUserContext>().InitializeBackgroundOwner(owner);
            await operation(scope.ServiceProvider);
        }

        public void FailNextResult(UploadTransactionDataMessage message) =>
            _observer.FailNext[message.CorrelationId] = true;

        public IReadOnlyList<TransactionProcessedMessage> Results(UploadTransactionDataMessage message) =>
            _observer.Published.Where(result => result.CorrelationId == message.CorrelationId).ToList();

        public async Task<TransactionProcessedMessage> ResultAsync(UploadTransactionDataMessage message,
            TimeSpan? timeout = null)
        {
            await WaitUntilAsync(() => Results(message).Count > 0, timeout ?? Wait, "the result");
            return Results(message)[0];
        }

        // Gives a second result, which must not come, the time to show up.
        public async Task<IReadOnlyList<TransactionProcessedMessage>> SettledResultsAsync(
            UploadTransactionDataMessage message)
        {
            await Task.Delay(300);
            return Results(message);
        }

        // Takes what is in the error queue. With a count, waits until this host has seen that many letters and returns all
        // of them; with 0, gives a letter the time to arrive and returns only the new ones.
        public async Task<IReadOnlyList<DeadLetter>> DeadLettersAsync(int count)
        {
            if (count == 0) await Task.Delay(500);
            var taken = new List<DeadLetter>();
            var watch = Stopwatch.StartNew();
            while (true)
            {
                while (await TakeAsync() is { } letter) taken.Add(letter);
                if (count == 0) return taken;
                if (_deadLetters.Count + taken.Count >= count) break;
                if (watch.Elapsed > Wait) throw new TimeoutException($"Timed out waiting for {count} dead letters.");
                await Task.Delay(100);
            }

            _deadLetters.AddRange(taken);
            return _deadLetters.ToList();
        }

        public async Task<DeadLetter> DeadLetterAsync(UploadTransactionDataMessage message)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                while (await TakeAsync() is { } letter) _deadLetters.Add(letter);
                if (_deadLetters.LastOrDefault(letter => letter.CorrelationId == message.CorrelationId) is { } found)
                    return found;
                if (watch.Elapsed > Wait) throw new TimeoutException("Timed out waiting for the dead letter.");
                await Task.Delay(100);
            }
        }

        // The runbook step: the message goes back to the queue it came from.
        public async Task SendBackAsync(DeadLetter letter)
        {
            await using var channel = await _broker.CreateChannelAsync();
            await channel.BasicPublishAsync(_queue, string.Empty, true, letter.Properties, letter.Body);
        }

        public async ValueTask DisposeAsync()
        {
            if (_bus is not null)
            {
                using var timeout = new CancellationTokenSource(Wait);
                await _bus.StopAsync(timeout.Token);
            }

            if (_factory is not null) await _factory.DisposeAsync();
            if (_broker is null) return;

            await using (var channel = await _broker.CreateChannelAsync())
            {
                foreach (var name in _endpoints.Names.SelectMany(name => new[] { name, name + "_error", name + "_skipped" }))
                {
                    await channel.QueueDeleteAsync(name);
                    await channel.ExchangeDeleteAsync(name);
                }
            }

            await _broker.DisposeAsync();
        }

        private async Task<DeadLetter?> TakeAsync()
        {
            // A queue that does not exist yet closes the channel, so every read has its own.
            await using var channel = await _broker.CreateChannelAsync();
            try
            {
                var got = await channel.BasicGetAsync(_queue + "_error", true);
                if (got is null) return null;
                var body = got.Body.ToArray();
                using var envelope = JsonDocument.Parse(body);
                var headers = (got.BasicProperties.Headers ?? new Dictionary<string, object?>()).ToDictionary(
                    header => header.Key,
                    header => header.Value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : $"{header.Value}");
                return new DeadLetter(
                    envelope.RootElement.GetProperty("message").GetProperty("correlationId").GetGuid(), headers,
                    new BasicProperties(got.BasicProperties), body);
            }
            catch (OperationInterruptedException exception) when (exception.ShutdownReason?.ReplyCode == 404)
            {
                return null;
            }
        }

        private async Task StartCoreAsync(ImportDatabase database, bool? enabled, bool fastRetry,
            TcpRelay? brokerRelay, TcpRelay? databaseRelay)
        {
            var rabbit = new Uri(ExternalBackend.Require("TIHOMO_TEST_RABBITMQ"));
            var credentials = rabbit.UserInfo.Split(':', 2).Select(Uri.UnescapeDataString).ToArray();
            _broker = await new ConnectionFactory { Uri = rabbit }.CreateConnectionAsync();
            var connectionString = databaseRelay is null
                ? database.ConnectionString
                : new NpgsqlConnectionStringBuilder(database.ConnectionString)
                    { Host = databaseRelay.Host, Port = databaseRelay.Port }.ConnectionString;
            var prefix = $"thm34-{Guid.NewGuid():N}";
            // Program.cs reads JwtSettings before the factory overrides apply.
            TestJwt.Configure();

            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("RecurringGeneration:Enabled", "false");
                builder.UseSetting("BalanceRecalculation:Enabled", "false");
                if (enabled is { } value) builder.UseSetting("ImportPersistence:Enabled", value.ToString());
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["RabbitMQ:Host"] = brokerRelay?.Host ?? rabbit.Host,
                        ["RabbitMQ:Username"] = credentials[0],
                        ["RabbitMQ:Password"] = credentials[1],
                        ["Serilog:MinimumLevel:Default"] = "Fatal",
                        ["Serilog:MinimumLevel:Override:Microsoft"] = "Fatal",
                        ["Serilog:MinimumLevel:Override:System"] = "Fatal"
                    }));
                builder.ConfigureTestServices(services =>
                {
                    services.AddDbContext<CoreFinanceDbContext>(options => options
                        .UseNpgsql(connectionString).UseSnakeCaseNamingConvention());
                    // The test starts and stops the bus once, see BrokerReleaseGateTests.
                    services.RemoveMassTransitHostedService();
                    // See Thm3PostgresFixture.
                    services.RemoveAll<TracerProvider>();
                    services.Replace(ServiceDescriptor.Singleton<IEndpointNameFormatter>(
                        new KebabCaseEndpointNameFormatter(prefix, false)));
                    services.AddSingleton<IConfigureReceiveEndpoint>(_endpoints);
                    services.AddSingleton(Calls);
                    services.Replace(ServiceDescriptor.Scoped<ITransactionBulkService>(provider =>
                        new RecordingBulkService(provider.GetRequiredService<TransactionBulkService>(),
                            provider.GetRequiredService<ICurrentUserContext>(), Calls)));
                    if (fastRetry)
                        services.Replace(ServiceDescriptor.Singleton<IConsumerDefinition<TransactionDataConsumer>>(
                            new TransactionDataConsumerDefinition { RetryDelta = TimeSpan.Zero }));
                });
            });

            var bus = _factory.Services.GetRequiredService<IBusControl>();
            // Never consume the shared queue: a host elsewhere on this broker may be publishing to it.
            _queue = _endpoints.Names.Should().ContainSingle().Subject;
            _queue.Should().StartWith(prefix);
            bus.ConnectPublishObserver(_observer);
            bus.ConnectConsumeObserver(_observer);
            _bus = bus;
            using var timeout = new CancellationTokenSource(Wait);
            await bus.StartAsync(timeout.Token);
        }
    }

    // A loopback TCP relay, so that a case can lose a connection for real.
    private sealed class TcpRelay : IAsyncDisposable
    {
        private readonly string _targetHost;
        private readonly int _targetPort;
        private readonly ConcurrentDictionary<TcpClient, bool> _clients = new();
        private TcpListener? _listener;

        private TcpRelay(IPAddress address, int port, string targetHost, int targetPort)
        {
            (_targetHost, _targetPort) = (targetHost, targetPort);
            Host = address.ToString();
            Port = port;
            Restore();
        }

        public string Host { get; }
        public int Port { get; private set; }

        public static TcpRelay To(string host, int port) => new(IPAddress.Loopback, 0, host, port);

        // The API takes only a broker host name, so the relay listens on port 5672 of a loopback address of its own.
        public static TcpRelay ToRabbitMq()
        {
            var rabbit = new Uri(ExternalBackend.Require("TIHOMO_TEST_RABBITMQ"));
            var address = new IPAddress([127, 34, (byte)Random.Shared.Next(1, 255), (byte)Random.Shared.Next(1, 255)]);
            return new TcpRelay(address, 5672, rabbit.Host, rabbit.Port < 0 ? 5672 : rabbit.Port);
        }

        public void Restore()
        {
            var listener = new TcpListener(IPAddress.Parse(Host), Port);
            listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _listener = listener;
            _ = AcceptAsync(listener);
        }

        public void Cut()
        {
            _listener?.Stop();
            _listener = null;
            foreach (var client in _clients.Keys) client.Dispose();
            _clients.Clear();
        }

        public ValueTask DisposeAsync()
        {
            Cut();
            return ValueTask.CompletedTask;
        }

        private async Task AcceptAsync(TcpListener listener)
        {
            try
            {
                while (true) _ = PipeAsync(await listener.AcceptTcpClientAsync());
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException
                                                  or InvalidOperationException)
            {
                // The listener was stopped.
            }
        }

        private async Task PipeAsync(TcpClient client)
        {
            var server = new TcpClient();
            _clients[client] = true;
            _clients[server] = true;
            try
            {
                await server.ConnectAsync(_targetHost, _targetPort);
                await Task.WhenAny(client.GetStream().CopyToAsync(server.GetStream()),
                    server.GetStream().CopyToAsync(client.GetStream()));
            }
            catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException
                                                  or InvalidOperationException)
            {
                // The relay was cut.
            }
            finally
            {
                client.Dispose();
                server.Dispose();
            }
        }
    }
}
