using System.Linq.Expressions;
using AutoMapper;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Services;
using CoreFinance.Application.Tests.Helpers;
using CoreFinance.Application.Validators;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MockQueryable;
using Moq;
using Npgsql;
using ValidationException = FluentValidation.ValidationException;

namespace CoreFinance.Application.Tests.TransactionBulkServiceTests;

/// <summary>
///     (EN) Tests CreateAsync of TransactionBulkService: order of the steps, errors by row and the No of each day.<br />
///     (VI) Kiểm thử CreateAsync của TransactionBulkService: thứ tự các bước, lỗi theo dòng và No của từng ngày.
/// </summary>
public partial class TransactionBulkServiceTests
{
    private readonly IMapper _mapper = TestHelpers.CreateMapper();

    /// <summary>
    ///     (EN) A valid batch locks the account before reading it, writes the list once, marks once from the earliest
    ///     date and commits.<br />
    ///     (VI) Lô hợp lệ khóa account trước khi đọc, ghi danh sách một lần, đánh dấu một lần từ ngày sớm nhất rồi commit.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldLockCheckWriteAndMarkOnce_WhenBatchIsValid()
    {
        // Arrange
        var harness = new Harness();
        var earliest = new DateTime(2026, 3, 8, 9, 0, 0);
        var request = harness.Batch(Row(new DateTime(2026, 3, 10, 9, 0, 0)), Row(earliest));

        // Act
        await harness.Service(_mapper).CreateAsync(request);

        // Assert
        harness.Steps.Should().Equal("begin", "lock", "account", "no", "no", "create", "mark", "commit");
        var mark = harness.CreatedMarks.Should().ContainSingle().Subject;
        mark.AccountId.Should().Be(harness.AccountId);
        mark.RecalculateFrom.Should().Be(earliest);
    }

    /// <summary>
    ///     (EN) No continues after the rows of each UTC+7 business day in row order, the day is asked once, the client No
    ///     and UserId are discarded, a row without account takes the batch account and the ids follow the rows.<br />
    ///     (VI) No nối sau các dòng của từng ngày nghiệp vụ UTC+7 theo thứ tự dòng, mỗi ngày chỉ hỏi một lần, No và UserId
    ///     của client bị bỏ, dòng không có account lấy account của lô và id theo đúng thứ tự dòng.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldAssignNoPerBusinessDayInRowOrder_WhenRowsSpanSeveralDays()
    {
        // Arrange
        var harness = new Harness();
        harness.Existing(new DateTime(2026, 3, 10, 2, 0, 0), 7);
        // 17:00 UTC is already the next business day.
        harness.Existing(new DateTime(2026, 3, 10, 17, 0, 0), 1000);
        var clientUserId = Guid.CreateVersion7();
        TransactionCreateRequest[] rows =
        [
            Row(new DateTime(2026, 3, 10, 9, 0, 0), "a"),
            Row(new DateTime(2026, 3, 8, 9, 0, 0), "b"),
            Row(new DateTime(2026, 3, 9, 17, 0, 0), "c"),
            Row(new DateTime(2026, 3, 8, 1, 0, 0), "d")
        ];
        rows[0].No = 999;
        rows[0].UserId = clientUserId;
        rows[1].AccountId = harness.AccountId;

        // Act
        var response = await harness.Service(_mapper).CreateAsync(harness.Batch(rows));

        // Assert
        harness.Created.Select(row => (row.Description, row.No)).Should()
            .Equal(("a", 8d), ("b", 1d), ("c", 9d), ("d", 2d));
        harness.Created.Should().OnlyContain(row => row.AccountId == harness.AccountId && row.UserId != clientUserId);
        response.Ids.Should().Equal(harness.Created.Select(row => row.Id));
        harness.Transactions.Verify(
            r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Transaction, object>>[]>()), Times.Exactly(2));
        harness.Transactions.Verify(r => r.CreateAsync(It.IsAny<List<Transaction>>()), Times.Once);
    }

    /// <summary>
    ///     (EN) Read errors, a null row, an invalid amount and another account are reported together by row and field; a
    ///     value that could not be read reports only its read error, and a row before InitDate does not win over them.<br />
    ///     (VI) Lỗi đọc, dòng null, số tiền sai và account khác được báo cùng lúc theo dòng và trường; giá trị không đọc
    ///     được chỉ báo lỗi đọc, và dòng trước InitDate không chen lên trước.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldReportEveryRowErrorOnce_WhenSeveralRowsAreWrong()
    {
        // Arrange
        var harness = new Harness(initDate: new DateOnly(2026, 3, 1));
        var date = new DateTime(2026, 3, 10, 9, 0, 0);
        var negative = Row(date);
        negative.SpentAmount = -1;
        var foreign = Row(date);
        foreign.AccountId = Guid.CreateVersion7();
        var request = harness.Batch(Row(date), Row(default), null, negative, foreign, null,
            Row(new DateTime(2026, 2, 1)));
        request.ReadErrors =
        [
            new ValidationFailure("Items[1].TransactionDate", "unreadable date"),
            new ValidationFailure("Items[5]", "unreadable row")
        ];

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        var errors = (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.ToList();
        errors.Select(error => error.PropertyName).Should().BeEquivalentTo("Items[1].TransactionDate", "Items[2]",
            "Items[3].SpentAmount", "Items[4].AccountId", "Items[5]");
        errors.Should().Contain(error => error.ErrorMessage == "unreadable date")
            .And.Contain(error => error.ErrorMessage == "unreadable row");
        harness.VerifyNothingWritten();
    }

    /// <summary>
    ///     (EN) Every row whose UTC+7 business day is before InitDate is listed by index in one exception.<br />
    ///     (VI) Mọi dòng có ngày nghiệp vụ UTC+7 trước InitDate được liệt kê theo chỉ số trong một exception.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldListEveryRowBeforeInitDate_WhenSomeRowsAreTooEarly()
    {
        // Arrange
        var harness = new Harness(initDate: new DateOnly(2026, 5, 10));
        var request = harness.Batch(
            Row(new DateTime(2026, 5, 9, 17, 0, 0)), Row(new DateTime(2026, 5, 9, 16, 59, 59)),
            Row(new DateTime(2026, 5, 12, 9, 0, 0)), Row(new DateTime(2026, 5, 1, 9, 0, 0)));

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        var failure = (await act.Should().ThrowAsync<TransactionBeforeInitDateException>()).Which;
        failure.RowIndexes.Should().Equal(1, 3);
        failure.Message.Should().Contain("2026-05-10");
        harness.VerifyNothingWritten();
    }

    /// <summary>
    ///     (EN) An account outside owner scope gives one error on AccountId, before any row is checked.<br />
    ///     (VI) Account ngoài phạm vi owner cho một lỗi trên AccountId, trước khi kiểm dòng nào.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldFailOnAccountOnly_WhenAccountIsNotOwned()
    {
        // Arrange
        var harness = new Harness();
        var request = harness.Batch(Row(default), null);
        request.AccountId = Guid.CreateVersion7();

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Should().ContainSingle()
            .Which.PropertyName.Should().Be(nameof(TransactionBulkCreateRequest.AccountId));
        harness.VerifyNothingWritten();
    }

    /// <summary>
    ///     (EN) An empty or too large batch is refused before a transaction, a lock or a read.<br />
    ///     (VI) Lô rỗng hoặc quá lớn bị từ chối trước khi mở transaction, lấy khóa hay đọc dữ liệu.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(501)]
    public async Task CreateAsync_ShouldRefuseBeforeAnyLock_WhenBatchSizeIsOutOfLimits(int count)
    {
        // Arrange
        var harness = new Harness();
        var request = harness.Batch(Enumerable.Range(0, count)
            .Select(_ => Row(new DateTime(2026, 3, 10))).ToArray());

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Should().ContainSingle()
            .Which.PropertyName.Should().Be(nameof(TransactionBulkCreateRequest.Items));
        harness.Steps.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ balance lock

    // Stored as UTC, so the marker is on the business day 2026-03-10.
    private static readonly DateTime MarkerDate = new(2026, 3, 9, 20, 0, 0);

    /// <summary>
    ///     (EN) Every row before the marker is listed by index in row order, with the code and the message naming the UTC+7
    ///     day of the marker; rows at the instant of the marker or later that day are after it, and nothing is written.<br />
    ///     (VI) Mọi dòng đứng trước mốc được liệt kê theo chỉ số theo thứ tự dòng, kèm mã và thông báo nêu ngày UTC+7 của
    ///     mốc; dòng cùng thời điểm với mốc hoặc muộn hơn trong ngày đó đứng sau mốc, và không ghi gì.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldListEveryRowInTheLockedRegion_WhenSomeRowsAreBeforeTheMarker()
    {
        // Arrange
        var harness = new Harness();
        harness.LockThrough(MarkerDate, 3);
        var request = harness.KeyedBatch(
            Row(new DateTime(2026, 3, 20, 9, 0, 0)), Row(MarkerDate.AddSeconds(-1)), Row(MarkerDate),
            Row(new DateTime(2026, 3, 5, 9, 0, 0)), Row(MarkerDate.AddHours(1)));

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        var failure = (await act.Should().ThrowAsync<BalanceLockException>()).Which;
        failure.Code.Should().Be(CoreFinanceErrorCodes.TransactionBalanceLocked);
        failure.Message.Should().Be(string.Format(CoreFinanceMessages.TransactionBalanceLockedFormat, "2026-03-10"));
        failure.RowIndexes.Should().Equal(1, 3);
        harness.Records.Should().BeEmpty();
        harness.VerifyNothingWritten();
    }

    /// <summary>
    ///     (EN) A marker without No is last among the rows of its instant, so a new row at that instant is in the locked
    ///     region and a later one is not.<br />
    ///     (VI) Mốc không có No đứng cuối trong các dòng cùng thời điểm, nên dòng mới đúng thời điểm đó nằm trong đoạn khóa
    ///     còn dòng muộn hơn thì không.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldRefuseARowAtTheInstantOfTheMarker_WhenTheMarkerHasNoNo()
    {
        // Arrange
        var harness = new Harness();
        harness.LockThrough(MarkerDate, null);
        var request = harness.Batch(Row(MarkerDate.AddSeconds(1)), Row(MarkerDate));

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        (await act.Should().ThrowAsync<BalanceLockException>()).Which.RowIndexes.Should().Equal(1);
        harness.VerifyNothingWritten();
    }

    /// <summary>
    ///     (EN) One day of rows after the marker is written with one query for its No and one for the marker, for one row
    ///     and for many, and every row has its own id before the write.<br />
    ///     (VI) Các dòng một ngày đứng sau mốc được ghi với một truy vấn cho No và một truy vấn cho mốc, dù một dòng hay
    ///     nhiều dòng, và dòng nào cũng có id riêng trước khi ghi.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public async Task CreateAsync_ShouldReadTheMarkerOnceAndSetIdsBeforeTheWrite_WhenRowsAreAfterTheMarker(int count)
    {
        // Arrange
        var harness = new Harness();
        harness.LockThrough(MarkerDate, 3);
        var request = harness.Batch(Enumerable.Range(0, count).Select(_ => Row(MarkerDate)).ToArray());

        // Act
        var response = await harness.Service(_mapper).CreateAsync(request);

        // Assert
        harness.Transactions.Verify(
            r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Transaction, object>>[]>()), Times.Exactly(2));
        harness.Steps.Count(step => step == "account").Should().BeLessThanOrEqualTo(2);
        harness.IdsAtWrite.Should().HaveCount(count).And.OnlyHaveUniqueItems().And.NotContain(Guid.Empty);
        response.Ids.Should().Equal(harness.IdsAtWrite);
    }

    /// <summary>
    ///     (EN) A row error is reported instead of the lock of another row.<br />
    ///     (VI) Lỗi dữ liệu của một dòng được báo thay vì khóa của dòng khác.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldReportRowErrorsBeforeTheLock_WhenBatchHasBoth()
    {
        // Arrange
        var harness = new Harness();
        harness.LockThrough(MarkerDate, 3);
        var negative = Row(new DateTime(2026, 3, 20, 9, 0, 0));
        negative.SpentAmount = -1;
        var request = harness.Batch(Row(new DateTime(2026, 3, 5, 9, 0, 0)), negative);

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Should().ContainSingle()
            .Which.PropertyName.Should().Be("Items[1].SpentAmount");
        harness.VerifyNothingWritten();
    }

    /// <summary>
    ///     (EN) A batch with a row before InitDate and rows in the locked region answers the InitDate error with its own
    ///     indexes only.<br />
    ///     (VI) Lô vừa có dòng trước InitDate vừa có dòng trong đoạn khóa chỉ trả lỗi InitDate với chỉ số của riêng nó.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldReportOnlyInitDate_WhenBatchAlsoHitsTheLockedRegion()
    {
        // Arrange
        var harness = new Harness(initDate: new DateOnly(2026, 3, 1));
        harness.LockThrough(MarkerDate, 3);
        var request = harness.Batch(Row(new DateTime(2026, 3, 5, 9, 0, 0)), Row(new DateTime(2026, 2, 1)),
            Row(new DateTime(2026, 3, 4, 9, 0, 0)));

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        (await act.Should().ThrowAsync<TransactionBeforeInitDateException>()).Which.RowIndexes.Should().Equal(1);
        harness.VerifyNothingWritten();
    }

    /// <summary>
    ///     (EN) A resend of a stored key after its rows were locked returns the stored ids without reading the marker or
    ///     writing.<br />
    ///     (VI) Gửi lại key đã lưu sau khi các dòng của nó bị khóa thì trả id đã lưu, không đọc mốc và không ghi gì.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldReturnStoredIds_WhenTheRowsWereLockedAfterTheFirstSend()
    {
        // Arrange
        var harness = new Harness();
        var date = new DateTime(2026, 3, 5, 9, 0, 0);
        var first = await harness.Service(_mapper).CreateAsync(harness.KeyedBatch(Row(date)));
        harness.LockThrough(MarkerDate, 3);
        harness.Steps.Clear();

        // Act
        var again = await harness.Service(_mapper).CreateAsync(harness.KeyedBatch(Row(date)));

        // Assert
        again.Ids.Should().Equal(first.Ids);
        harness.Steps.Where(step => step != "commit" && step != "rollback").Should()
            .Equal("begin", "lock", "account", "key");
        harness.Created.Should().ContainSingle();
    }

    // ------------------------------------------------------------------ idempotency key

    /// <summary>
    ///     (EN) A new key is looked up after the owned account and recorded after the mark, in the same transaction,
    ///     with
    ///     source Api, the account, a hex SHA-256 and the ids; records of another key or source do not count.<br />
    ///     (VI) Key mới được tra sau khi có account của owner và được ghi sau dấu, trong cùng transaction, với nguồn
    ///     Api,
    ///     account, SHA-256 dạng hex và các id; bản ghi của key khác hoặc nguồn khác không được tính.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldLookUpThenRecordTheKey_WhenKeyIsNew()
    {
        // Arrange
        var harness = new Harness();
        harness.Records.Add(new IdempotencyRecord { Source = IdempotencySource.Message, IdempotencyKey = Key });
        harness.Records.Add(new IdempotencyRecord { Source = IdempotencySource.Api, IdempotencyKey = "other" });

        // Act
        var response = await harness.Service(_mapper)
            .CreateAsync(harness.KeyedBatch(Row(new DateTime(2026, 3, 10, 9, 0, 0))));

        // Assert
        harness.Steps.Should().Equal("begin", "lock", "account", "key", "no", "create", "mark", "record", "commit");
        var record = harness.Records.Should().HaveCount(3).And.Subject.Last();
        record.Source.Should().Be(IdempotencySource.Api);
        record.IdempotencyKey.Should().Be(Key);
        record.AccountId.Should().Be(harness.AccountId);
        record.RequestHash.Should().MatchRegex("^[0-9a-fA-F]{64}$");
        record.TransactionIds.Should().Equal(response.Ids);
    }

    /// <summary>
    ///     (EN) The same key value stored under the other source does not count: the batch is written and recorded under its
    ///     own source, and a resend under that source returns its ids.<br />
    ///     (VI) Cùng giá trị key đã lưu dưới nguồn khác không được tính: lô được ghi và lưu dưới nguồn của nó, và gửi lại
    ///     dưới nguồn đó trả id của nó.
    /// </summary>
    [Theory]
    [InlineData(IdempotencySource.Api, IdempotencySource.Message)]
    [InlineData(IdempotencySource.Message, IdempotencySource.Api)]
    public async Task CreateAsync_ShouldKeepKeysApart_WhenTheSameKeyHasAnotherSource(IdempotencySource source,
        IdempotencySource other)
    {
        // Arrange
        var harness = new Harness();
        var date = new DateTime(2026, 3, 10, 9, 0, 0);
        var stored = new IdempotencyRecord
        {
            Source = other, IdempotencyKey = Key, AccountId = Guid.CreateVersion7(), RequestHash = "other"
        };
        harness.Records.Add(stored);
        TransactionBulkCreateRequest Request()
        {
            var request = harness.KeyedBatch(Row(date));
            request.Source = source;
            return request;
        }

        // Act
        var first = await harness.Service(_mapper).CreateAsync(Request());
        var again = await harness.Service(_mapper).CreateAsync(Request());

        // Assert
        again.Ids.Should().Equal(first.Ids);
        harness.Created.Should().ContainSingle();
        harness.Records.Should().HaveCount(2).And.Subject.Last().Source.Should().Be(source);
    }

    /// <summary>
    ///     (EN) A request that names no source uses the source Api.<br />
    ///     (VI) Request không nêu nguồn dùng nguồn Api.
    /// </summary>
    [Fact]
    public void CreateAsync_ShouldUseTheApiSource_WhenTheRequestNamesNone()
    {
        new TransactionBulkCreateRequest().Source.Should().Be(IdempotencySource.Api);
    }

    /// <summary>
    ///     (EN) A found key with the same content returns the stored ids without checking rows or InitDate again and
    ///     without writing.<br />
    ///     (VI) Key đã có và cùng nội dung thì trả id đã lưu, không kiểm lại dòng hay InitDate và không ghi gì.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldReturnStoredIdsWithoutCheckingOrWriting_WhenKeyAndContentMatch()
    {
        // Arrange
        var harness = new Harness();
        var date = new DateTime(2026, 3, 10, 9, 0, 0);
        var first = await harness.Service(_mapper).CreateAsync(harness.KeyedBatch(Row(date), Row(date, "second")));
        harness.InitDate = new DateOnly(2026, 6, 1);
        var rowValidator = new Mock<IValidator<TransactionCreateRequest>>(MockBehavior.Strict);
        harness.RowValidator = rowValidator.Object;
        harness.Steps.Clear();

        // Act
        var again = await harness.Service(_mapper).CreateAsync(harness.KeyedBatch(Row(date), Row(date, "second")));

        // Assert
        again.Ids.Should().Equal(first.Ids);
        harness.Steps.Where(step => step != "commit" && step != "rollback").Should()
            .Equal("begin", "lock", "account", "key");
        harness.Created.Should().HaveCount(2);
        harness.Records.Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) The No and UserId of a row, an explicit batch account, a UTC or unspecified kind of the same date and
    ///     trailing zeros of an amount do not change the content.<br />
    ///     (VI) No và UserId của dòng, account của lô ghi rõ, ngày cùng giá trị dạng UTC hay không xác định và số 0 ở
    ///     cuối của số tiền không làm đổi nội dung.
    /// </summary>
    [Theory]
    [InlineData("no")]
    [InlineData("userId")]
    [InlineData("batch account on the row")]
    [InlineData("utc date")]
    [InlineData("trailing zeros of an amount")]
    public async Task CreateAsync_ShouldReturnStoredIds_WhenOnlyIgnoredOrEquivalentValuesDiffer(string change)
    {
        // Arrange
        var harness = new Harness();
        var date = new DateTime(2026, 3, 10, 9, 0, 0);
        var first = await harness.Service(_mapper).CreateAsync(harness.KeyedBatch(Row(date)));
        var row = Row(date);
        switch (change)
        {
            case "no": row.No = 999; break;
            case "userId": row.UserId = Guid.CreateVersion7(); break;
            case "batch account on the row": row.AccountId = harness.AccountId; break;
            case "trailing zeros of an amount": row.SpentAmount = row.SpentAmount * 1.00m; break;
            default: row.TransactionDate = DateTime.SpecifyKind(date, DateTimeKind.Utc); break;
        }

        // Act
        var again = await harness.Service(_mapper).CreateAsync(harness.KeyedBatch(row));

        // Assert
        again.Ids.Should().Equal(first.Ids);
        harness.Created.Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) A found key with other content throws the reused key error before any row check and writes nothing.<br
    ///     />
    ///     (VI) Key đã có nhưng nội dung khác thì ném lỗi key đã dùng trước khi kiểm dòng nào và không ghi gì.
    /// </summary>
    [Theory]
    [InlineData("amount")]
    [InlineData("amount by one cent")]
    [InlineData("invalid amount")]
    [InlineData("description")]
    [InlineData("date")]
    [InlineData("optional field added")]
    [InlineData("row order")]
    [InlineData("row added")]
    [InlineData("row of another account")]
    public async Task CreateAsync_ShouldThrowKeyReused_WhenContentDiffers(string change)
    {
        // Arrange
        var harness = new Harness();
        var date = new DateTime(2026, 3, 10, 9, 0, 0);
        await harness.Service(_mapper).CreateAsync(harness.KeyedBatch(Row(date, "one"), Row(date, "two")));
        var one = Row(date, "one");
        var two = Row(date, "two");
        List<TransactionCreateRequest?> rows = [one, two];
        switch (change)
        {
            case "amount": one.SpentAmount = 11; break;
            case "amount by one cent": one.SpentAmount += 0.01m; break;
            case "invalid amount": one.SpentAmount = -1; break;
            case "description": one.Description = "ONE"; break;
            case "date": one.TransactionDate = date.AddSeconds(1); break;
            case "optional field added": one.Note = "added"; break;
            case "row order": rows = [two, one]; break;
            case "row added": rows.Add(Row(date, "three")); break;
            default: one.AccountId = Guid.CreateVersion7(); break;
        }

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(harness.KeyedBatch([.. rows]));

        // Assert
        await act.Should().ThrowAsync<IdempotencyKeyReusedException>();
        harness.Created.Should().HaveCount(2);
        harness.CreatedMarks.Should().ContainSingle();
        harness.Records.Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) A request with a value that could not be read is other content for a found key, even when its parsed
    ///     rows
    ///     equal the recorded ones.<br />
    ///     (VI) Yêu cầu có giá trị không đọc được là nội dung khác với key đã có, kể cả khi các dòng đọc được giống hệt
    ///     bản đã ghi.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldThrowKeyReused_WhenKeyIsFoundAndAValueCouldNotBeRead()
    {
        // Arrange
        var harness = new Harness();
        var date = new DateTime(2026, 3, 10, 9, 0, 0);
        await harness.Service(_mapper).CreateAsync(harness.KeyedBatch(Row(date)));
        var request = harness.KeyedBatch(Row(date));
        request.ReadErrors = [new ValidationFailure("Items[0].Note", "unreadable note")];

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        await act.Should().ThrowAsync<IdempotencyKeyReusedException>();
        harness.Created.Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) A refused batch records no key and is rolled back.<br />
    ///     (VI) Lô bị từ chối không ghi key và được rollback.
    /// </summary>
    [Theory]
    [InlineData("invalid row")]
    [InlineData("before InitDate")]
    [InlineData("unowned account")]
    [InlineData("locked region")]
    public async Task CreateAsync_ShouldRecordNoKey_WhenBatchIsRefused(string reason)
    {
        // Arrange
        var harness = new Harness(initDate: new DateOnly(2026, 3, 1));
        if (reason == "locked region") harness.LockThrough(new DateTime(2026, 3, 20), 1);
        var row = Row(reason == "before InitDate" ? new DateTime(2026, 2, 1) : new DateTime(2026, 3, 10));
        if (reason == "invalid row") row.SpentAmount = -1;
        var request = harness.KeyedBatch(row);
        if (reason == "unowned account") request.AccountId = Guid.CreateVersion7();

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        await act.Should().ThrowAsync<Exception>();
        harness.Records.Should().BeEmpty();
        harness.VerifyNothingWritten();
    }

    /// <summary>
    ///     (EN) A key of the wrong length is refused together with a wrong batch size, before a transaction, a lock or
    ///     a
    ///     read.<br />
    ///     (VI) Key sai độ dài bị từ chối cùng với kích thước lô sai, trước khi mở transaction, lấy khóa hay đọc dữ
    ///     liệu.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public async Task CreateAsync_ShouldRefuseBeforeAnyLock_WhenKeyLengthIsOutOfLimits(int length)
    {
        // Arrange
        var harness = new Harness();
        var request = harness.Batch();
        request.IdempotencyKey = new string('k', length);

        // Act
        var act = () => harness.Service(_mapper).CreateAsync(request);

        // Assert
        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(error => error.PropertyName)
            .Should().BeEquivalentTo(nameof(TransactionBulkCreateRequest.Items), "Idempotency-Key");
        harness.Steps.Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) A record rejected by the unique index of owner, source and key rolls back and becomes the reused key
    ///     error.<br />
    ///     (VI) Bản ghi bị unique index theo owner, nguồn và key từ chối thì rollback và thành lỗi key đã dùng.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldThrowKeyReusedAndRollBack_WhenTheKeyIndexRejectsTheRecord()
    {
        // Arrange
        var harness = new Harness
        {
            RecordFailure = SaveFailure(PostgresErrorCodes.UniqueViolation, "ux_idempotency_records_user_source_key")
        };

        // Act
        var act = () => harness.Service(_mapper)
            .CreateAsync(harness.KeyedBatch(Row(new DateTime(2026, 3, 10))));

        // Assert
        await act.Should().ThrowAsync<IdempotencyKeyReusedException>();
        harness.Steps.Should().EndWith("rollback").And.NotContain("commit");
    }

    /// <summary>
    ///     (EN) Another database failure on the record is not turned into the reused key error.<br />
    ///     (VI) Lỗi database khác khi ghi bản ghi không bị đổi thành lỗi key đã dùng.
    /// </summary>
    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation, "pk_idempotency_records")]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, "ux_idempotency_records_user_source_key")]
    public async Task CreateAsync_ShouldPropagateTheSaveFailure_WhenItIsNotTheKeyIndex(string sqlState,
        string constraint)
    {
        // Arrange
        var failure = SaveFailure(sqlState, constraint);
        var harness = new Harness { RecordFailure = failure };

        // Act
        var act = () => harness.Service(_mapper)
            .CreateAsync(harness.KeyedBatch(Row(new DateTime(2026, 3, 10))));

        // Assert
        (await act.Should().ThrowAsync<DbUpdateException>()).Which.Should().BeSameAs(failure);
        harness.Steps.Should().EndWith("rollback").And.NotContain("commit");
    }

    /// <summary>
    ///     (EN) The recorded hash of a fixed batch, one row with every hashed field and one with only the required ones,
    ///     is the SHA-256 of its hand-written JSON.<br />
    ///     (VI) Hash được ghi của một lô cố định, một dòng điền mọi trường được tính và một dòng chỉ có trường bắt buộc,
    ///     đúng bằng SHA-256 của JSON viết tay.
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldRecordTheSameContentHash_WhenBatchIsFixed()
    {
        // Arrange
        var harness = new Harness(accountId: Guid.Parse("01950000-0000-7000-8000-00000000000a"));
        var full = new TransactionCreateRequest
        {
            AccountId = harness.AccountId,
            TransactionDate = new DateTime(2026, 3, 10, 9, 5, 7, 250),
            RevenueAmount = 1500.50m,
            SpentAmount = 20.25m,
            Description = "Ăn trưa",
            BalanceManual = 3000.00m,
            BalanceBank = -4000.10m,
            AvailableLimit = 5000.75m,
            AvailableLimitCompare = 6000m,
            TransactionCode = "TX-001",
            SyncMisa = true,
            SyncSms = false,
            Vn = true,
            CategorySummary = "Food",
            Note = "With the team",
            ImportFrom = "bank.csv",
            IncreaseCreditLimit = 700.70m,
            UsedPercent = 12.50m,
            CategoryType = CategoryType.Fee,
            Group = "Daily"
        };
        var minimal = new TransactionCreateRequest { TransactionDate = new DateTime(2026, 3, 11) };

        // Act
        await harness.Service(_mapper).CreateAsync(harness.KeyedBatch(full, minimal));

        // Assert
        // Key records are kept with no expiry. Red means stored hashes no longer match, so a valid resend of an earlier
        // batch would get 409. Keep the hashed content as it was; do not just update this literal.
        harness.Records.Should().ContainSingle().Which.RequestHash.Should()
            .Be("d8edb8275445216ec581fdc6cfa8fb99cc066c4547ec9e63d92991ab61c86a27");
    }

    private const string Key = "01950000-0000-7000-8000-000000000001";

    private static DbUpdateException SaveFailure(string sqlState, string constraint) => new("The save failed.",
        new PostgresException("Write rejected", "ERROR", "ERROR", sqlState, constraintName: constraint));

    private static TransactionCreateRequest Row(DateTime date, string description = "row") =>
        new() { TransactionDate = date, SpentAmount = 10, Description = description };

    // One owned account, its existing rows and no recalculation mark. Steps records the calls in order.
    private sealed class Harness
    {
        private readonly Mock<IUnitOfWork> _unitOfWork = new();
        private readonly Mock<IDbContextTransaction> _transaction = new();
        private readonly List<Transaction> _existing = [];
        private Guid? _markerId;

        public Harness(DateOnly? initDate = null, Guid? accountId = null)
        {
            AccountId = accountId ?? Guid.CreateVersion7();
            InitDate = initDate;
            var records = new Mock<IBaseRepository<IdempotencyRecord, Guid>>();
            records.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<IdempotencyRecord, object>>[]>()))
                .Returns(() =>
                {
                    Steps.Add("key");
                    return Records.ToList().BuildMock();
                });
            records.Setup(r => r.CreateAsync(It.IsAny<IdempotencyRecord>(), It.IsAny<CancellationToken>()))
                .Returns((IdempotencyRecord record, CancellationToken _) =>
                {
                    Steps.Add("record");
                    if (RecordFailure is { } failure) return Task.FromException<int>(failure);
                    Records.Add(record);
                    return Task.FromResult(1);
                });
            var accounts = new Mock<IBaseRepository<Account, Guid>>();
            accounts.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Account, object>>[]>()))
                .Returns(() =>
                {
                    Steps.Add("account");
                    return new List<Account>
                    {
                        new() { Id = AccountId, InitDate = InitDate, LastLockedTransactionId = _markerId }
                    }.BuildMock();
                });
            Transactions.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Transaction, object>>[]>()))
                .Returns(() =>
                {
                    Steps.Add("no");
                    return _existing.BuildMock();
                });
            Transactions.Setup(r => r.CreateAsync(It.IsAny<List<Transaction>>()))
                .Callback<List<Transaction>>(rows =>
                {
                    Steps.Add("create");
                    IdsAtWrite.AddRange(rows.Select(row => row.Id));
                    foreach (var row in rows.Where(row => row.Id == Guid.Empty)) row.Id = Guid.CreateVersion7();
                    Created.AddRange(rows);
                })
                .ReturnsAsync((List<Transaction> rows) => rows.Count);
            var marks = new Mock<IBaseRepository<AccountBalanceState, Guid>>();
            marks.Setup(r => r.GetQueryableTable(It.IsAny<Expression<Func<AccountBalanceState, object>>[]>()))
                .Returns(() => new List<AccountBalanceState>().BuildMock());
            marks.Setup(r => r.CreateAsync(It.IsAny<AccountBalanceState>(), It.IsAny<CancellationToken>()))
                .Callback<AccountBalanceState, CancellationToken>((mark, _) =>
                {
                    Steps.Add("mark");
                    CreatedMarks.Add(mark);
                })
                .ReturnsAsync(1);
            _unitOfWork.Setup(u => u.Repository<IdempotencyRecord, Guid>()).Returns(records.Object);
            _unitOfWork.Setup(u => u.Repository<Account, Guid>()).Returns(accounts.Object);
            _unitOfWork.Setup(u => u.Repository<Transaction, Guid>()).Returns(Transactions.Object);
            _unitOfWork.Setup(u => u.Repository<AccountBalanceState, Guid>()).Returns(marks.Object);
            _unitOfWork.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()))
                .Callback(() => Steps.Add("begin"))
                .ReturnsAsync(_transaction.Object);
            _unitOfWork.Setup(u => u.AcquireOwnerResourceLockAsync("account", AccountId, It.IsAny<TimeSpan>(),
                    It.IsAny<CancellationToken>()))
                .Callback(() => Steps.Add("lock"))
                .Returns(Task.CompletedTask);
            _transaction.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>()))
                .Callback(() => Steps.Add("commit"))
                .Returns(Task.CompletedTask);
            _transaction.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>()))
                .Callback(() => Steps.Add("rollback"))
                .Returns(Task.CompletedTask);
        }

        public Guid AccountId { get; }
        public Mock<IBaseRepository<Transaction, Guid>> Transactions { get; } = new();
        public List<string> Steps { get; } = [];
        public List<Transaction> Created { get; } = [];
        public List<Guid> IdsAtWrite { get; } = [];
        public List<AccountBalanceState> CreatedMarks { get; } = [];
        public List<IdempotencyRecord> Records { get; } = [];
        public Exception? RecordFailure { get; init; }
        public DateOnly? InitDate { get; set; }

        public IValidator<TransactionCreateRequest> RowValidator { get; set; } =
            new CreateTransactionRequestValidator();

        public TransactionBulkService Service(IMapper mapper) => new(mapper, _unitOfWork.Object,
            new TransactionBulkCreateRequestValidator(), RowValidator,
            new TransactionWriteGuard(_unitOfWork.Object, TimeProvider.System));

        public TransactionBulkCreateRequest Batch(params TransactionCreateRequest?[] rows) =>
            new() { AccountId = AccountId, Items = [.. rows] };

        public TransactionBulkCreateRequest KeyedBatch(params TransactionCreateRequest?[] rows) =>
            new() { AccountId = AccountId, Items = [.. rows], IdempotencyKey = Key };

        public void Existing(DateTime date, double no) =>
            _existing.Add(new Transaction { AccountId = AccountId, TransactionDate = date, No = no });

        // Adds the marker transaction and locks the account through it.
        public void LockThrough(DateTime date, double? no)
        {
            _markerId = Guid.CreateVersion7();
            _existing.Add(new Transaction
                { Id = _markerId.Value, AccountId = AccountId, TransactionDate = date, No = no });
        }

        // 0 transactions and 0 marks, and the opened transaction is rolled back.
        public void VerifyNothingWritten()
        {
            Created.Should().BeEmpty();
            CreatedMarks.Should().BeEmpty();
            _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
            _transaction.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        }
    }
}
