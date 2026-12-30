using AutoMapper;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Services;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentAssertions;
using FluentValidation;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using MockQueryable;
using Moq;
using Shared.EntityFramework.BaseEfModels;
using System.Linq.Expressions;

namespace CoreFinance.Application.Tests.TransactionServiceTests;

/// <summary>
///     Contains test cases for the CreateAsync method of TransactionService. (EN)<br />
///     Chứa các trường hợp kiểm thử cho phương thức CreateAsync của TransactionService. (VI)
/// </summary>
public partial class TransactionServiceTests
{
    /// <summary>
    ///     Verifies that CreateAsync returns a ViewModel when a single transaction is created successfully. (EN)<br />
    ///     Xác minh rằng CreateAsync trả về ViewModel khi một giao dịch đơn lẻ được tạo thành công. (VI)
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldReturnViewModel_WhenTransactionIsCreated()
    {
        // Arrange
        var createRequest = new TransactionCreateRequest
        {
            AccountId = Guid.CreateVersion7(),
            UserId = Guid.CreateVersion7(),
            TransactionDate = new DateTime(2026, 3, 15),
            Description = "Test Create",
            RevenueAmount = 100,
            SpentAmount = 0
        };
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.CreateAsync(It.IsAny<Transaction>())).ReturnsAsync(1);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(Mock.Of<IDbContextTransaction>());
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await service.CreateAsync(createRequest);

        // Assert
        result.Should().NotBeNull();
        result.Description.Should().Be(createRequest.Description);
        result.RevenueAmount.Should().Be(createRequest.RevenueAmount);
    }

    /// <summary>
    ///     Verifies that CreateAsync returns a ViewModel when creation is successful. (EN)<br />
    ///     Xác minh rằng CreateAsync trả về ViewModel khi việc tạo thành công. (VI)
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldReturnViewModel_WhenCreationIsSuccessful()
    {
        // Arrange
        var createRequest = new TransactionCreateRequest
        {
            AccountId = Guid.CreateVersion7(),
            UserId = Guid.CreateVersion7(),
            TransactionDate = new DateTime(2026, 3, 15),
            Description = "Test Create",
            RevenueAmount = 100,
            SpentAmount = 0
        };
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.CreateAsync(It.IsAny<Transaction>())).ReturnsAsync(1);

        var transactionMock = new Mock<IDbContextTransaction>();
        transactionMock.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        transactionMock.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);

        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await service.CreateAsync(createRequest);

        // Assert
        result.Should().NotBeNull();
        result.Description.Should().Be(createRequest.Description);
        result.RevenueAmount.Should().Be(createRequest.RevenueAmount);
        repoMock.Verify(r => r.CreateAsync(It.IsAny<Transaction>()), Times.Once);
        //unitOfWorkMock.Verify(u => u.BeginTransactionAsync(), Times.Once);
        //transactionMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        //transactionMock.Verify(t => t.DisposeAsync(), Times.Once);
    }

    /// <summary>
    ///     Verifies that CreateAsync throws a CreateFailedException when the repository returns a zero affected count. (EN)
    ///     <br />
    ///     Xác minh rằng CreateAsync ném ra CreateFailedException khi repository trả về số bản ghi bị ảnh hưởng bằng không.
    ///     (VI)
    /// </summary>
    //[Fact]
    //public async Task CreateAsync_ShouldThrowNullReferenceException_WhenRepositoryReturnsZeroAffectedCount()
    //{
    //    // Arrange
    //    var createRequest = new TransactionCreateRequest
    //    { Description = "Test Transaction", AccountId = Guid.CreateVersion7(), UserId = Guid.CreateVersion7() };
    //    var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
    //    repoMock.Setup(r => r.CreateAsync(It.IsAny<Transaction>())).ReturnsAsync(0);

    //    var transactionMock = new Mock<IDbContextTransaction>();
    //    transactionMock.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
    //    transactionMock.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);

    //    var unitOfWorkMock = new Mock<IUnitOfWork>();
    //    unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
    //    unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);

    //    var loggerMock = new Mock<ILogger<TransactionService>>();
    //    var service = new TransactionService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

    //    // Act
    //    Func<Task> act = async () => await service.CreateAsync(createRequest);

    //    // Assert
    //    await act.Should().ThrowAsync<CreateFailedException>();
    //    repoMock.Verify(r => r.CreateAsync(It.IsAny<Transaction>()), Times.Once);
    //    //unitOfWorkMock.Verify(u => u.BeginTransactionAsync(), Times.Once);
    //    //transactionMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
    //    //transactionMock.Verify(t => t.DisposeAsync(), Times.Once);
    //}

    /// <summary>
    ///     Verifies that CreateAsync rolls back the transaction when the repository throws an exception during creation. (EN)
    ///     <br />
    ///     Xác minh rằng CreateAsync thực hiện rollback giao dịch khi repository ném ra một ngoại lệ trong quá trình tạo. (VI)
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldRollbackTransaction_WhenRepositoryThrowsException()
    {
        // Arrange
        var createRequest = new TransactionCreateRequest
        {
            Description = "Test Transaction", AccountId = Guid.CreateVersion7(), UserId = Guid.CreateVersion7(),
            TransactionDate = new DateTime(2026, 3, 15)
        };
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.CreateAsync(It.IsAny<Transaction>()))
            .ThrowsAsync(new InvalidOperationException("DB error"));

        var transactionMock = new Mock<IDbContextTransaction>();
        transactionMock.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        transactionMock.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);

        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.CreateAsync(createRequest);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("DB error");
        repoMock.Verify(r => r.CreateAsync(It.IsAny<Transaction>()), Times.Once);
        //unitOfWorkMock.Verify(u => u.BeginTransactionAsync(), Times.Once);
        //transactionMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        //transactionMock.Verify(t => t.DisposeAsync(), Times.Once);
    }

    /// <summary>
    ///     Verifies that CreateAsync rejects an invalid request without writing anything and rolls back the transaction it
    ///     opened for the account lock. (EN)<br />
    ///     Xác minh rằng CreateAsync từ chối yêu cầu không hợp lệ mà không ghi gì và rollback giao dịch đã mở để khóa
    ///     account. (VI)
    /// </summary>
    [Theory]
    [InlineData(true, false, 0, 0, nameof(TransactionCreateRequest.AccountId))]
    [InlineData(false, true, 0, 0, nameof(TransactionCreateRequest.TransactionDate))]
    [InlineData(false, false, -1, 0, nameof(TransactionCreateRequest.SpentAmount))]
    [InlineData(false, false, 0, 99, nameof(TransactionCreateRequest.CategoryType))]
    public async Task CreateAsync_ShouldThrowValidationExceptionWithoutWriting_WhenRequestIsInvalid(
        bool emptyAccount, bool emptyDate, int spentAmount, int categoryType, string invalidProperty)
    {
        // Arrange
        var createRequest = new TransactionCreateRequest
        {
            AccountId = emptyAccount ? Guid.Empty : Guid.CreateVersion7(),
            TransactionDate = emptyDate ? default : new DateTime(2026, 3, 15),
            SpentAmount = spentAmount,
            CategoryType = (CategoryType)categoryType,
            UserId = Guid.CreateVersion7()
        };
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        var transactionMock = new Mock<IDbContextTransaction>();
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.CreateAsync(createRequest);

        // Assert
        (await act.Should().ThrowAsync<ValidationException>())
            .Which.Errors.Should().Contain(error => error.PropertyName == invalidProperty);
        transactionMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        transactionMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        repoMock.Verify(r => r.CreateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Never);
        unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ------------------------------------------------------------------ balance lock

    // The marker of a locked account: stored 2026-03-09 20:00, which is business day 2026-03-10 (UTC+7).
    private static readonly DateTime LockMarkerDate = new(2026, 3, 9, 20, 0, 0);
    private static readonly Guid LockMarkerId = Guid.Parse("80000000-0000-0000-0000-000000000000");

    private static Transaction LockRow(Guid accountId, DateTime date, double? no, Guid? id = null,
        bool locked = false) => new()
    {
        Id = id ?? Guid.CreateVersion7(), AccountId = accountId, TransactionDate = date, No = no, SpentAmount = 10,
        CategoryType = CategoryType.Expense, Description = "Stored", IsBalanceLocked = locked
    };

    // Answers every way of reading an account or a transaction, so that a test does not depend on how the write guard
    // reads them. As with EF, a tracked read returns the stored instance and a no-tracking read a copy of its values.
    private sealed class LockHarness
    {
        public LockHarness(IMapper mapper, Account[] accounts, params Transaction[] rows)
        {
            UnitOfWork.Setup(u => u.Repository<Transaction, Guid>()).Returns(Rows.Object);
            UnitOfWork.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(Database.Object);
            Service = CreateService(mapper, UnitOfWork.Object, new Mock<ILogger<TransactionService>>().Object);

            // After CreateService, which sets up accounts without a marker.
            var accountRepository = new Mock<IBaseRepository<Account, Guid>>();
            SetupReads(accountRepository, accounts, account => new Account
            {
                Id = account.Id, InitDate = account.InitDate, LastLockedTransactionId = account.LastLockedTransactionId
            });
            UnitOfWork.Setup(u => u.Repository<Account, Guid>()).Returns(accountRepository.Object);
            UnitOfWork.Setup(u => u.Repository<AccountBalanceState, Guid>()).Returns(Marks.Object);

            var stored = rows.Select(Copy).ToArray();
            SetupReads(Rows, rows, row => Copy(stored.Single(original => original.Id == row.Id)));
            Rows.Setup(r => r.CreateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
            Rows.Setup(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
            Rows.Setup(r => r.DeleteSoftAsync(It.IsAny<object[]>())).ReturnsAsync(1);
            Rows.Setup(r => r.DeleteHardAsync(It.IsAny<object[]>())).ReturnsAsync(1);
        }

        public Mock<IUnitOfWork> UnitOfWork { get; } = new();
        public Mock<IBaseRepository<Transaction, Guid>> Rows { get; } = new();
        public Mock<IBaseRepository<AccountBalanceState, Guid>> Marks { get; } = EmptyMarkRepository();
        public Mock<IDbContextTransaction> Database { get; } = new();
        public TransactionService Service { get; }

        public int RowReads => Rows.Invocations.Count(call => call.Method.Name.StartsWith("Get", StringComparison.Ordinal));

        public static Account LockedAccount(Guid id) => new() { Id = id, LastLockedTransactionId = LockMarkerId };

        public async Task ShouldRefuseBeforeWriting(Func<Task> act)
        {
            var refusal = (await act.Should().ThrowAsync<BalanceLockException>()).Which;
            refusal.Code.Should().Be(CoreFinanceErrorCodes.TransactionBalanceLocked);
            refusal.Message.Should().Be(string.Format(CoreFinanceMessages.TransactionBalanceLockedFormat,
                "2026-03-10"));
            Rows.Invocations.Should().NotContain(call => !call.Method.Name.StartsWith("Get", StringComparison.Ordinal));
            Marks.Invocations.Should().NotContain(call => call.Method.Name == "CreateAsync");
            UnitOfWork.Invocations.Should().NotContain(call => call.Method.Name == "SaveChangesAsync");
            Database.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
            Database.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        private static Transaction Copy(Transaction row) => new()
        {
            Id = row.Id, AccountId = row.AccountId, TransactionDate = row.TransactionDate, No = row.No,
            SpentAmount = row.SpentAmount, RevenueAmount = row.RevenueAmount, CategoryType = row.CategoryType,
            Description = row.Description, IsBalanceLocked = row.IsBalanceLocked
        };

        private static void SetupReads<TEntity>(Mock<IBaseRepository<TEntity, Guid>> repository, TEntity[] tracked,
            Func<TEntity, TEntity> copy) where TEntity : UserOwnedEntity<Guid>
        {
            TEntity? Find(Guid id) => tracked.SingleOrDefault(entity => entity.Id == id);
            repository.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .ReturnsAsync((Guid id, Expression<Func<TEntity, object>>[] _) => Find(id));
            repository.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>(),
                    It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .ReturnsAsync((Guid id, CancellationToken _, Expression<Func<TEntity, object>>[] _) => Find(id));
            repository.Setup(r => r.GetByIdNoTrackingAsync(It.IsAny<Guid>(),
                    It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .ReturnsAsync((Guid id, Expression<Func<TEntity, object>>[] _) =>
                    Find(id) is { } entity ? copy(entity) : null);
            repository.Setup(r => r.GetQueryableTable(It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .Returns(() => tracked.ToList().BuildMock());
            repository.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .Returns(() => tracked.Select(copy).ToList().BuildMock());
        }
    }

    private static TransactionCreateRequest LockCreateRequest(Guid accountId, DateTime date, double? no) => new()
    {
        AccountId = accountId, TransactionDate = date, No = no, SpentAmount = 10, CategoryType = CategoryType.Expense
    };

    /// <summary>
    ///     Verifies that CreateAsync refuses a position that is not after the marker, by date, then No with a missing
    ///     one last, and writes nothing; a missing No is assigned before the check. (EN)<br />
    ///     Xác minh rằng CreateAsync từ chối vị trí không đứng sau mốc, theo ngày, rồi No với No trống xếp cuối, và
    ///     không ghi gì; No trống được gán trước khi kiểm. (VI)
    /// </summary>
    [Theory]
    [InlineData(2d, -1, 99d)]
    [InlineData(2d, 0, 1d)]
    [InlineData(2d, -730800, null)]
    [InlineData(null, 0, 99d)]
    public async Task CreateAsync_ShouldThrowBalanceLockWithoutWriting_WhenPositionIsNotAfterTheMarker(
        double? markerNo, int secondsFromMarker, double? no)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var harness = new LockHarness(_mapper, [LockHarness.LockedAccount(accountId)],
            LockRow(accountId, LockMarkerDate, markerNo, LockMarkerId, true));
        var request = LockCreateRequest(accountId, LockMarkerDate.AddSeconds(secondsFromMarker), no);

        // Act
        Func<Task> act = () => harness.Service.CreateAsync(request);

        // Assert
        await harness.ShouldRefuseBeforeWriting(act);
    }

    /// <summary>
    ///     Verifies that CreateAsync creates a transaction positioned after the marker, the same instant and the same
    ///     business day included. (EN)<br />
    ///     Xác minh rằng CreateAsync tạo giao dịch đứng sau mốc, kể cả cùng thời điểm và cùng ngày nghiệp vụ. (VI)
    /// </summary>
    [Theory]
    [InlineData(0, 3d)]
    [InlineData(1, 0d)]
    [InlineData(10800, null)]
    [InlineData(0, null)]
    public async Task CreateAsync_ShouldCreate_WhenPositionIsAfterTheMarker(int secondsFromMarker, double? no)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var harness = new LockHarness(_mapper, [LockHarness.LockedAccount(accountId)],
            LockRow(accountId, LockMarkerDate, 2, LockMarkerId, true));

        // Act
        var result = await harness.Service.CreateAsync(
            LockCreateRequest(accountId, LockMarkerDate.AddSeconds(secondsFromMarker), no));

        // Assert
        result.Should().NotBeNull();
        harness.Rows.Verify(r => r.CreateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    ///     Verifies that CreateAsync reports invalid data, then a day before InitDate, before the balance lock. (EN)<br
    ///     />
    ///     Xác minh rằng CreateAsync báo dữ liệu sai, rồi ngày trước InitDate, trước khi báo khóa số dư. (VI)
    /// </summary>
    [Theory]
    [InlineData(-10, typeof(ValidationException))]
    [InlineData(10, typeof(TransactionBeforeInitDateException))]
    public async Task CreateAsync_ShouldReportDataAndInitDate_BeforeTheBalanceLock(int spent, Type expected)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var account = LockHarness.LockedAccount(accountId);
        account.InitDate = new DateOnly(2026, 3, 5);
        var harness = new LockHarness(_mapper, [account], LockRow(accountId, LockMarkerDate, 2, LockMarkerId, true));
        var request = LockCreateRequest(accountId, new DateTime(2026, 3, 1, 9, 0, 0), 1);
        request.SpentAmount = spent;

        // Act
        var exception = await Record.ExceptionAsync(() => harness.Service.CreateAsync(request));

        // Assert
        exception.Should().BeOfType(expected);
    }

    /// <summary>
    ///     Verifies that CreateAsync reads no transaction for an account without marker when the request has a No.
    ///     (EN)<br />
    ///     Xác minh rằng CreateAsync không đọc giao dịch nào với account không có mốc khi request đã gửi No. (VI)
    /// </summary>
    [Fact]
    public async Task CreateAsync_ShouldNotQueryAMarker_WhenAccountIsNotLocked()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var harness = new LockHarness(_mapper, [new Account { Id = accountId }]);

        // Act
        await harness.Service.CreateAsync(LockCreateRequest(accountId, LockMarkerDate, 1));

        // Assert
        harness.RowReads.Should().Be(0);
        harness.Rows.Verify(r => r.CreateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}