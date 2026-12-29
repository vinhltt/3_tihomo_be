using System.Linq.Expressions;
using AutoMapper;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Services;
using CoreFinance.Application.Tests.Helpers;
using CoreFinance.Application.Validators;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.UnitOfWorks;
using FluentAssertions;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore.Storage;
using MockQueryable;
using Moq;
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

    private static TransactionCreateRequest Row(DateTime date, string description = "row") =>
        new() { TransactionDate = date, SpentAmount = 10, Description = description };

    // One owned account, its existing rows and no recalculation mark. Steps records the calls in order.
    private sealed class Harness
    {
        private readonly Mock<IUnitOfWork> _unitOfWork = new();
        private readonly Mock<IDbContextTransaction> _transaction = new();
        private readonly List<Transaction> _existing = [];

        public Harness(DateOnly? initDate = null)
        {
            var accounts = new Mock<IBaseRepository<Account, Guid>>();
            accounts.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Account, object>>[]>()))
                .Returns(() =>
                {
                    Steps.Add("account");
                    return new List<Account> { new() { Id = AccountId, InitDate = initDate } }.BuildMock();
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
        }

        public Guid AccountId { get; } = Guid.CreateVersion7();
        public Mock<IBaseRepository<Transaction, Guid>> Transactions { get; } = new();
        public List<string> Steps { get; } = [];
        public List<Transaction> Created { get; } = [];
        public List<AccountBalanceState> CreatedMarks { get; } = [];

        public TransactionBulkService Service(IMapper mapper) => new(mapper, _unitOfWork.Object,
            new TransactionBulkCreateRequestValidator(), new CreateTransactionRequestValidator(),
            new TransactionWriteGuard(_unitOfWork.Object, TimeProvider.System));

        public TransactionBulkCreateRequest Batch(params TransactionCreateRequest?[] rows) =>
            new() { AccountId = AccountId, Items = [.. rows] };

        public void Existing(DateTime date, double no) =>
            _existing.Add(new Transaction { AccountId = AccountId, TransactionDate = date, No = no });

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
