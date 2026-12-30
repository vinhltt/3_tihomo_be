using CoreFinance.Application.Services;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.UnitOfWorks;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace CoreFinance.Application.Tests.TransactionServiceTests;

/// <summary>
///     Contains test cases for the hard deletion methods of TransactionService. (EN)<br />
///     Chứa các trường hợp kiểm thử cho các phương thức xóa cứng của TransactionService. (VI)
/// </summary>
public partial class TransactionServiceTests
{
    /// <summary>
    ///     Verifies that DeleteHardAsync returns one when a transaction is successfully hard deleted. (EN)<br />
    ///     Xác minh rằng DeleteHardAsync trả về một khi một giao dịch được xóa cứng thành công. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteHardAsync_ShouldReturnOne_WhenTransactionIsDeleted()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync(new Transaction { Id = transactionId });
        repoMock.Setup(r => r.DeleteHardAsync(transactionId)).ReturnsAsync(1);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await service.DeleteHardAsync(transactionId);

        // Assert
        result.Should().Be(1);
    }

    /// <summary>
    ///     Verifies that DeleteHardAsync returns the correct affected count when hard deletion is successful. (EN)<br />
    ///     Xác minh rằng DeleteHardAsync trả về số bản ghi bị ảnh hưởng chính xác khi xóa cứng thành công. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteHardAsync_ShouldReturnAffectedCount_WhenDeletionIsSuccessful()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var expectedAffectedCount = 1;
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync(new Transaction { Id = transactionId });
        repoMock.Setup(r => r.DeleteHardAsync(transactionId)).ReturnsAsync(expectedAffectedCount);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.SaveChangesAsync()).ReturnsAsync(expectedAffectedCount);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await service.DeleteHardAsync(transactionId);

        // Assert
        result.Should().Be(expectedAffectedCount);
        repoMock.Verify(r => r.DeleteHardAsync(transactionId), Times.Once);
    }

    /// <summary>
    ///     Verifies that DeleteHardAsync returns zero when the repository hard delete affects no row. (EN)<br />
    ///     Xác minh rằng DeleteHardAsync trả về không khi thao tác xóa cứng của repository không ảnh hưởng bản ghi nào. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteHardAsync_ShouldReturnZero_WhenNoRowIsAffected()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var expectedAffectedCount = 0;
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync(new Transaction { Id = transactionId });
        repoMock.Setup(r => r.DeleteHardAsync(transactionId)).ReturnsAsync(expectedAffectedCount);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await service.DeleteHardAsync(transactionId);

        // Assert
        result.Should().Be(expectedAffectedCount);
        repoMock.Verify(r => r.DeleteHardAsync(transactionId), Times.Once);
    }

    /// <summary>
    ///     Verifies that DeleteHardAsync throws an exception when the repository's hard delete operation throws an exception.
    ///     (EN)<br />
    ///     Xác minh rằng DeleteHardAsync ném ra một ngoại lệ khi thao tác xóa cứng của repository ném ra một ngoại lệ. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteHardAsync_ShouldThrowException_WhenRepositoryThrowsException()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var expectedException = new InvalidOperationException("Database error");
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync(new Transaction { Id = transactionId });
        repoMock.Setup(r => r.DeleteHardAsync(transactionId)).ThrowsAsync(expectedException);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.DeleteHardAsync(transactionId);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Database error");
        repoMock.Verify(r => r.DeleteHardAsync(transactionId), Times.Once);
        unitOfWorkMock.Verify(u => u.SaveChangesAsync(), Times.Never);
    }

    /// <summary>
    ///     Verifies that DeleteHardAsync throws an exception when the SaveChanges operation throws an exception after hard
    ///     deletion. (EN)<br />
    ///     Xác minh rằng DeleteHardAsync ném ra một ngoại lệ khi thao tác SaveChanges ném ra một ngoại lệ sau khi xóa cứng.
    ///     (VI)
    /// </summary>
    [Fact]
    public async Task DeleteHardAsync_ShouldThrowException_WhenSaveChangesThrowsException()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var expectedException = new InvalidOperationException("Save changes failed");
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync(new Transaction { Id = transactionId });
        repoMock.Setup(r => r.DeleteHardAsync(transactionId)).ThrowsAsync(expectedException);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.DeleteHardAsync(transactionId);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Save changes failed");
        repoMock.Verify(r => r.DeleteHardAsync(transactionId), Times.Once);
    }

    /// <summary>
    ///     Verifies that DeleteHardAsync refuses a locked row, the marker included, and deletes nothing. (EN)<br />
    ///     Xác minh rằng DeleteHardAsync từ chối dòng khóa, kể cả dòng mốc, và không xóa gì. (VI)
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-8)]
    public async Task DeleteHardAsync_ShouldThrowBalanceLockWithoutDeleting_WhenRowIsNotAfterTheMarker(int daysFromMarker)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var marker = LockRow(accountId, LockMarkerDate, 2, LockMarkerId, true);
        var row = daysFromMarker == 0
            ? marker
            : LockRow(accountId, LockMarkerDate.AddDays(daysFromMarker), 1, locked: true);
        var harness = new LockHarness(_mapper, [LockHarness.LockedAccount(accountId)],
            row == marker ? [marker] : [marker, row]);

        // Act
        Func<Task> act = () => harness.Service.DeleteHardAsync(row.Id);

        // Assert
        await harness.ShouldRefuseBeforeWriting(act);
    }

    /// <summary>
    ///     Verifies that DeleteHardAsync deletes a row after the marker, at the same instant too. (EN)<br />
    ///     Xác minh rằng DeleteHardAsync xóa được dòng đứng sau mốc, kể cả cùng thời điểm. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteHardAsync_ShouldDelete_WhenRowIsAfterTheMarker()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var row = LockRow(accountId, LockMarkerDate, 3);
        var harness = new LockHarness(_mapper, [LockHarness.LockedAccount(accountId)], row,
            LockRow(accountId, LockMarkerDate, 2, LockMarkerId, true));

        // Act
        var result = await harness.Service.DeleteHardAsync(row.Id);

        // Assert
        result.Should().Be(1);
    }

    /// <summary>
    ///     Verifies that DeleteHardAsync reads no transaction but the deleted one when the account has no marker.
    ///     (EN)<br />
    ///     Xác minh rằng DeleteHardAsync chỉ đọc đúng giao dịch đang xóa khi account không có mốc. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteHardAsync_ShouldNotQueryAMarker_WhenAccountIsNotLocked()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var row = LockRow(accountId, LockMarkerDate, 1);
        var harness = new LockHarness(_mapper, [new Account { Id = accountId }], row);

        // Act
        await harness.Service.DeleteHardAsync(row.Id);

        // Assert
        harness.RowReads.Should().Be(1);
    }
}