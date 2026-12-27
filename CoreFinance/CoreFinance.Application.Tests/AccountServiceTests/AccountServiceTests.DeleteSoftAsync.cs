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
    ///     Verifies that DeleteSoftAsync throws EntityNotFoundException and deletes nothing when the owner-scoped read finds
    ///     no account, which is the case of a missing and of a foreign account. (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync ném EntityNotFoundException và không xóa gì khi lần đọc theo owner không thấy
    ///     account, tức là account không tồn tại hoặc của người khác. (VI)
    /// </summary>
    [Fact]
    public async Task DeleteSoftAsync_ShouldThrowEntityNotFoundWithoutDeleting_WhenAccountIsMissingOrForeign()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();

        // The delete would succeed if reached: the repository delete itself does not filter by owner.
        var repoMock = OwnedAccountRepository(accountId, 1);
        repoMock.Setup(r => r.GetByIdAsync(accountId)).ReturnsAsync((Account?)null);
        var unitOfWorkMock = DeleteUnitOfWork(repoMock);

        var service = CreateService(_mapper, unitOfWorkMock.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        Func<Task> act = async () => await service.DeleteSoftAsync(accountId);

        // Assert
        await act.Should().ThrowAsync<EntityNotFoundException>();
        SoftDeletes(repoMock).Should().Be(0);
    }

    /// <summary>
    ///     Verifies that DeleteSoftAsync throws an exception when the repository's soft delete operation throws an exception.
    ///     (EN)<br />
    ///     Xác minh rằng DeleteSoftAsync ném ra một ngoại lệ khi thao tác xóa mềm của repository ném ra một ngoại lệ. (VI)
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
        var unitOfWorkMock = DeleteUnitOfWork(repoMock);

        var loggerMock = new Mock<ILogger<AccountService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.DeleteSoftAsync(accountId);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Database error during soft delete");

        SoftDeletes(repoMock).Should().Be(1);
        unitOfWorkMock.Verify(u => u.SaveChangesAsync(), Times.Never);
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

    private static Mock<IUnitOfWork> DeleteUnitOfWork(Mock<IBaseRepository<Account, Guid>> repoMock)
    {
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Account, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(Mock.Of<IDbContextTransaction>());
        return unitOfWorkMock;
    }

    private static int SoftDeletes(Mock<IBaseRepository<Account, Guid>> repoMock) =>
        repoMock.Invocations.Count(invocation =>
            invocation.Method.Name == nameof(IBaseRepository<Account, Guid>.DeleteSoftAsync));
}
