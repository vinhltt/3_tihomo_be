using CoreFinance.Application.Services;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.UnitOfWorks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Moq;
using Shared.Contracts.Exceptions;

namespace CoreFinance.Application.Tests.AccountServiceTests;

/// <summary>
///     Contains test cases for the soft and hard deletion methods of AccountService. (EN)<br />
///     Chứa các trường hợp kiểm thử cho các phương thức xóa mềm và xóa cứng của AccountService. (VI)
/// </summary>
public partial class AccountServiceTests
{
    /// <summary>
    ///     Verifies that DeleteSoftAsync returns the correct affected count when soft deletion is successful. (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync trả về số bản ghi bị ảnh hưởng chính xác khi xóa mềm thành công. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteSoftAsync_ShouldReturnAffectedCount_WhenDeletionIsSuccessful()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var expectedAffectedCount = 1;

        var repoMock = OwnedAccountRepository(accountId, expectedAffectedCount);
        var unitOfWorkMock = DeleteUnitOfWork(repoMock);

        var loggerMock = new Mock<ILogger<AccountService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await service.DeleteSoftAsync(accountId);

        // Assert
        result.Should().Be(expectedAffectedCount);

        repoMock.Verify(r => r.GetByIdAsync(accountId), Times.Once);
        SoftDeletes(repoMock).Should().Be(1);
        // DeleteSoftAsync doesn't call SaveChangesAsync in BaseService, it's handled by repository
        unitOfWorkMock.Verify(u => u.SaveChangesAsync(), Times.Never);
    }

    /// <summary>
    ///     Verifies that DeleteSoftAsync throws EntityNotFoundException, deletes nothing and rolls the transaction back when
    ///     the owner-scoped read finds no account, which is the case of a missing and of a foreign account. (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync ném EntityNotFoundException, không xóa gì và rollback transaction khi lần đọc theo
    ///     owner không thấy account, tức là account không tồn tại hoặc của người khác. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteSoftAsync_ShouldThrowEntityNotFoundWithoutDeleting_WhenAccountIsMissingOrForeign()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();

        // The delete would succeed if reached: the repository delete itself does not filter by owner.
        var repoMock = OwnedAccountRepository(accountId, 1);
        repoMock.Setup(r => r.GetByIdAsync(accountId)).ReturnsAsync((Account?)null);
        var transactionMock = new Mock<IDbContextTransaction>();
        var unitOfWorkMock = DeleteUnitOfWork(repoMock, transactionMock);

        var service = CreateService(_mapper, unitOfWorkMock.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        Func<Task> act = async () => await service.DeleteSoftAsync(accountId);

        // Assert
        await act.Should().ThrowAsync<EntityNotFoundException>();
        SoftDeletes(repoMock).Should().Be(0);
        transactionMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        transactionMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    ///     Verifies that DeleteSoftAsync passes on the exception of the repository's soft delete and rolls the transaction
    ///     back without committing it. (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync chuyển tiếp ngoại lệ của thao tác xóa mềm ở repository và rollback transaction, không
    ///     commit. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteSoftAsync_ShouldThrowException_WhenRepositoryThrowsException()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var expectedException = new InvalidOperationException("Database error during soft delete");

        var repoMock = OwnedAccountRepository(accountId, 1);
        repoMock.Setup(r => r.DeleteSoftAsync(accountId)).ThrowsAsync(expectedException);
        repoMock.Setup(r => r.DeleteSoftAsync(It.IsAny<Account>())).ThrowsAsync(expectedException);
        var transactionMock = new Mock<IDbContextTransaction>();
        var unitOfWorkMock = DeleteUnitOfWork(repoMock, transactionMock);

        var loggerMock = new Mock<ILogger<AccountService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.DeleteSoftAsync(accountId);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Database error during soft delete");

        SoftDeletes(repoMock).Should().Be(1);
        unitOfWorkMock.Verify(u => u.SaveChangesAsync(), Times.Never);
        transactionMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        transactionMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    ///     Verifies that DeleteSoftAsync takes the account lock with its five second limit inside the transaction, before it
    ///     reads the account, and commits only after the delete. (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync lấy khóa account với giới hạn năm giây trong transaction, trước khi đọc account, và
    ///     chỉ commit sau khi xóa. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteSoftAsync_ShouldTakeTheAccountLockInsideTheTransaction_BeforeReadingTheAccount()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var calls = new List<string>();
        var repoMock = OwnedAccountRepository(accountId, 1);
        repoMock.Setup(r => r.GetByIdAsync(accountId))
            .Callback(() => calls.Add("read"))
            .ReturnsAsync(new Account { Id = accountId });
        repoMock.Setup(r => r.DeleteSoftAsync(accountId))
            .Callback(() => calls.Add("delete"))
            .ReturnsAsync(1);
        repoMock.Setup(r => r.DeleteSoftAsync(It.IsAny<Account>()))
            .Callback(() => calls.Add("delete"))
            .ReturnsAsync(1);
        var transactionMock = new Mock<IDbContextTransaction>();
        transactionMock.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("commit"))
            .Returns(Task.CompletedTask);
        var unitOfWorkMock = DeleteUnitOfWork(repoMock, transactionMock);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync())
            .Callback(() => calls.Add("transaction"))
            .ReturnsAsync(transactionMock.Object);
        unitOfWorkMock.Setup(u => u.AcquireOwnerResourceLockAsync("account", accountId, TimeSpan.FromSeconds(5),
                It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("lock"))
            .Returns(Task.CompletedTask);

        var service = CreateService(_mapper, unitOfWorkMock.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        await service.DeleteSoftAsync(accountId);

        // Assert
        calls.Should().Equal("transaction", "lock", "read", "delete", "commit");
    }

    /// <summary>
    ///     Verifies that a successful DeleteSoftAsync commits and disposes its transaction once and does not roll it back.
    ///     (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync thành công thì commit và dispose transaction đúng một lần và không rollback. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteSoftAsync_ShouldCommitTheTransaction_WhenDeletionIsSuccessful()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var transactionMock = new Mock<IDbContextTransaction>();
        var unitOfWorkMock = DeleteUnitOfWork(OwnedAccountRepository(accountId, 1), transactionMock);
        var service = CreateService(_mapper, unitOfWorkMock.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        await service.DeleteSoftAsync(accountId);

        // Assert
        unitOfWorkMock.Verify(u => u.BeginTransactionAsync(), Times.Once);
        transactionMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        transactionMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Never);
        transactionMock.Verify(t => t.DisposeAsync(), Times.Once);
    }

    /// <summary>
    ///     Verifies that DeleteSoftAsync passes on the lock timeout of a busy account, reads and deletes nothing, and rolls
    ///     the transaction back. (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync chuyển tiếp lỗi hết hạn chờ khóa của account đang bận, không đọc, không xóa gì và
    ///     rollback transaction. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteSoftAsync_ShouldRollbackWithoutDeleting_WhenTheAccountIsBusy()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var repoMock = OwnedAccountRepository(accountId, 1);
        var transactionMock = new Mock<IDbContextTransaction>();
        var unitOfWorkMock = DeleteUnitOfWork(repoMock, transactionMock);
        unitOfWorkMock.Setup(u => u.AcquireOwnerResourceLockAsync("account", accountId, TimeSpan.FromSeconds(5),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ResourceLockTimeoutException());
        var service = CreateService(_mapper, unitOfWorkMock.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        Func<Task> act = async () => await service.DeleteSoftAsync(accountId);

        // Assert
        await act.Should().ThrowAsync<ResourceLockTimeoutException>();
        repoMock.Verify(r => r.GetByIdAsync(accountId), Times.Never);
        SoftDeletes(repoMock).Should().Be(0);
        transactionMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        transactionMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    ///     Verifies that DeleteHardAsync handles different affected counts returned by the repository. (EN)<br />
    ///     Xác minh rằng DeleteHardAsync xử lý các số lượng bản ghi bị ảnh hưởng khác nhau được trả về bởi repository. (VI)
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeleteHardAsync_ShouldHandleDifferentAffectedCounts(int affectedCount)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();

        var repoMock = new Mock<IBaseRepository<Account, Guid>>();
        repoMock.Setup(r => r.DeleteHardAsync(accountId))
            .ReturnsAsync(affectedCount);

        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Account, Guid>()).Returns(repoMock.Object);

        var loggerMock = new Mock<ILogger<AccountService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await service.DeleteHardAsync(accountId);

        // Assert
        result.Should().Be(affectedCount);

        repoMock.Verify(r => r.DeleteHardAsync(accountId), Times.Once);
    }

    /// <summary>
    ///     Verifies that DeleteSoftAsync handles different affected counts returned by the repository. (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync xử lý các số lượng bản ghi bị ảnh hưởng khác nhau được trả về bởi repository. (VI)
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeleteSoftAsync_ShouldHandleDifferentAffectedCounts(int affectedCount)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();

        var repoMock = OwnedAccountRepository(accountId, affectedCount);
        var unitOfWorkMock = DeleteUnitOfWork(repoMock);

        var loggerMock = new Mock<ILogger<AccountService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await service.DeleteSoftAsync(accountId);

        // Assert
        result.Should().Be(affectedCount);

        SoftDeletes(repoMock).Should().Be(1);
        unitOfWorkMock.Verify(u => u.SaveChangesAsync(), Times.Never);
    }

    // The account exists for the current owner. Both soft delete overloads answer, so the service may use either one.
    private static Mock<IBaseRepository<Account, Guid>> OwnedAccountRepository(Guid accountId, int affectedCount)
    {
        var repoMock = new Mock<IBaseRepository<Account, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(accountId)).ReturnsAsync(new Account { Id = accountId });
        repoMock.Setup(r => r.DeleteSoftAsync(accountId)).ReturnsAsync(affectedCount);
        repoMock.Setup(r => r.DeleteSoftAsync(It.IsAny<Account>())).ReturnsAsync(affectedCount);
        return repoMock;
    }

    private static Mock<IUnitOfWork> DeleteUnitOfWork(Mock<IBaseRepository<Account, Guid>> repoMock,
        Mock<IDbContextTransaction>? transactionMock = null)
    {
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Account, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync())
            .ReturnsAsync((transactionMock ?? new Mock<IDbContextTransaction>()).Object);
        return unitOfWorkMock;
    }

    private static int SoftDeletes(Mock<IBaseRepository<Account, Guid>> repoMock) =>
        repoMock.Invocations.Count(invocation =>
            invocation.Method.Name == nameof(IBaseRepository<Account, Guid>.DeleteSoftAsync));

    /// <summary>
    ///     Verifies that DeleteSoftAsync refuses an account with locked transactions and deletes nothing. (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync từ chối xóa account còn giao dịch khóa và không xóa gì. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteSoftAsync_ShouldThrowAccountLockedWithoutDeleting_WhenAccountHasLockedTransactions()
    {
        // Arrange
        var harness = new LockedAccountHarness(locked: true);
        var service = CreateService(_mapper, harness.UnitOfWork.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        Func<Task> act = () => service.DeleteSoftAsync(harness.AccountId);

        // Assert
        await harness.ShouldRefuseBeforeWriting(act);
    }

    /// <summary>
    ///     Verifies that DeleteSoftAsync deletes an account without marker without reading any transaction. (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync xóa được account không có mốc mà không đọc giao dịch nào. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteSoftAsync_ShouldNotQueryAMarker_WhenAccountIsNotLocked()
    {
        // Arrange
        var harness = new LockedAccountHarness(locked: false);
        var service = CreateService(_mapper, harness.UnitOfWork.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        var result = await service.DeleteSoftAsync(harness.AccountId);

        // Assert
        result.Should().Be(1);
        harness.Transactions.Invocations.Should().BeEmpty();
    }
}
