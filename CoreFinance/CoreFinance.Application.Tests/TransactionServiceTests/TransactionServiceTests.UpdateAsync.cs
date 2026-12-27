using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Services;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentAssertions;
using FluentValidation;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Moq;
using Shared.Contracts.Exceptions;
using System.Linq.Expressions;

namespace CoreFinance.Application.Tests.TransactionServiceTests;

/// <summary>
///     Contains test cases for the UpdateAsync method of TransactionService. (EN)<br />
///     Chứa các trường hợp kiểm thử cho phương thức UpdateAsync của TransactionService. (VI)
/// </summary>
public partial class TransactionServiceTests
{
    /// <summary>
    ///     Verifies that UpdateAsync returns the updated ViewModel when the transaction is successfully updated. (EN)<br />
    ///     Xác minh rằng UpdateAsync trả về ViewModel đã cập nhật khi giao dịch được cập nhật thành công. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldReturnUpdatedViewModel_WhenTransactionIsUpdated()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var updateRequest = new TransactionUpdateRequest
        {
            Id = transactionId,
            AccountId = Guid.CreateVersion7(),
            UserId = Guid.CreateVersion7(),
            TransactionDate = new DateTime(2026, 3, 15),
            Description = "Updated Description",
            RevenueAmount = 200,
            SpentAmount = 50
        };
        var transaction = new Transaction
        { Id = transactionId, Description = "Old Description", RevenueAmount = 100, SpentAmount = 0 };
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r =>
                r.GetByIdAsync(transactionId,
                    It.IsAny<Expression<Func<Transaction, object>>[]>()))
            .ReturnsAsync(transaction);
        repoMock.Setup(r => r.UpdateAsync(It.IsAny<Transaction>())).ReturnsAsync(1);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(Mock.Of<IDbContextTransaction>());
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await service.UpdateAsync(transactionId, updateRequest);

        // Assert
        result.Should().NotBeNull();
        result.Id.Should().Be(transactionId);
        result.Description.Should().Be(updateRequest.Description);
        result.RevenueAmount.Should().Be(updateRequest.RevenueAmount);
    }

    /// <summary>
    ///     Verifies that UpdateAsync returns the updated ViewModel when the update is successful with a valid request. (EN)
    ///     <br />
    ///     Xác minh rằng UpdateAsync trả về ViewModel đã cập nhật khi việc cập nhật thành công với yêu cầu hợp lệ. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ValidRequest_ReturnsUpdatedViewModel()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var updateRequest = new TransactionUpdateRequest
        {
            Id = transactionId,
            AccountId = Guid.CreateVersion7(),
            UserId = Guid.CreateVersion7(),
            TransactionDate = new DateTime(2026, 3, 15),
            Description = "Updated Transaction",
            RevenueAmount = 200,
            SpentAmount = 50
        };
        var existingTransaction = new Transaction
        { Id = transactionId, Description = "Old Transaction", RevenueAmount = 100, SpentAmount = 0 };
        var transactionAfterMap = _mapper.Map(updateRequest, new Transaction());
        transactionAfterMap.Id = existingTransaction.Id;
        var expectedViewModel = _mapper.Map<TransactionViewModel>(transactionAfterMap);
        expectedViewModel.Description = updateRequest.Description;
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync(existingTransaction);
        repoMock.Setup(r =>
                r.UpdateAsync(It.Is<Transaction>(t =>
                    t.Id == transactionId && t.Description == updateRequest.Description)))
            .ReturnsAsync(1);
        var transactionMock = new Mock<IDbContextTransaction>();
        transactionMock.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        transactionMock.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);
        // Act
        var result = await service.UpdateAsync(transactionId, updateRequest);
        // Assert
        result.Should().NotBeNull();
        result.Should().BeEquivalentTo(expectedViewModel, options => options.ExcludingMissingMembers());
        repoMock.Verify(r => r.GetByIdAsync(transactionId), Times.Once);
        repoMock.Verify(
            r => r.UpdateAsync(It.Is<Transaction>(t =>
                t.Id == transactionId && t.Description == updateRequest.Description)), Times.Once);
        unitOfWorkMock.Verify(u => u.BeginTransactionAsync(), Times.Once);
        transactionMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        transactionMock.Verify(t => t.DisposeAsync(), Times.Once);
    }

    /// <summary>
    ///     Verifies that UpdateAsync throws a KeyNotFoundException when the provided ID in the request mismatches the entity
    ///     ID. (EN)<br />
    ///     Xác minh rằng UpdateAsync ném ra KeyNotFoundException khi ID được cung cấp trong yêu cầu không khớp với ID thực
    ///     thể. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_IdMismatch_ThrowsKeyNotFoundException()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var requestWithDifferentId = new TransactionUpdateRequest { Id = Guid.CreateVersion7() };
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        var transactionMock = new Mock<IDbContextTransaction>();
        transactionMock.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        transactionMock.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);
        // Act
        Func<Task> act = async () => await service.UpdateAsync(transactionId, requestWithDifferentId);
        // Assert
        await act.Should().ThrowAsync<KeyNotFoundException>();
        repoMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>()), Times.Never);
        repoMock.Verify(r => r.UpdateAsync(It.IsAny<Transaction>()), Times.Never);
    }

    /// <summary>
    ///     Verifies that UpdateAsync throws an EntityNotFoundException when the entity to update is not found in the
    ///     repository. (EN)<br />
    ///     Xác minh rằng UpdateAsync ném ra EntityNotFoundException khi không tìm thấy thực thể cần cập nhật trong
    ///     repository. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_EntityNotFound_ThrowsEntityNotFoundException()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var updateRequest = new TransactionUpdateRequest
        {
            Id = transactionId, AccountId = Guid.CreateVersion7(), TransactionDate = new DateTime(2026, 3, 15)
        };
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync((Transaction?)null);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);
        // Act
        Func<Task> act = async () => await service.UpdateAsync(transactionId, updateRequest);
        // Assert
        await act.Should().ThrowAsync<EntityNotFoundException>();
        repoMock.Verify(r => r.GetByIdAsync(transactionId), Times.Once);
        repoMock.Verify(r => r.UpdateAsync(It.IsAny<Transaction>()), Times.Never);
    }

    /// <summary>
    ///     Verifies that UpdateAsync throws an UpdateFailedException when the repository's update operation returns a zero
    ///     affected count. (EN)<br />
    ///     Xác minh rằng UpdateAsync ném ra UpdateFailedException khi thao tác cập nhật của repository trả về số bản ghi bị
    ///     ảnh hưởng bằng không. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_UpdateFails_ThrowsUpdateFailedException()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var updateRequest = new TransactionUpdateRequest
        {
            Id = transactionId, AccountId = Guid.CreateVersion7(), TransactionDate = new DateTime(2026, 3, 15),
            Description = "Fail Update"
        };
        var existingTransaction = new Transaction { Id = transactionId };
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync(existingTransaction);
        repoMock.Setup(r =>
                r.UpdateAsync(It.Is<Transaction>(t =>
                    t.Id == transactionId && t.Description == updateRequest.Description)))
            .ReturnsAsync(0);
        var transactionMock = new Mock<IDbContextTransaction>();
        transactionMock.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        transactionMock.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);
        // Act
        Func<Task> act = async () => await service.UpdateAsync(transactionId, updateRequest);
        // Assert
        await act.Should().ThrowAsync<UpdateFailedException>();
        repoMock.Verify(r => r.GetByIdAsync(transactionId), Times.Once);
        repoMock.Verify(
            r => r.UpdateAsync(It.Is<Transaction>(t =>
                t.Id == transactionId && t.Description == updateRequest.Description)), Times.Once);
        unitOfWorkMock.Verify(u => u.BeginTransactionAsync(), Times.Once);
        transactionMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        transactionMock.Verify(t => t.DisposeAsync(), Times.Once);
    }

    /// <summary>
    ///     Verifies that UpdateAsync rejects an invalid request on an existing transaction without writing to the
    ///     repository and rolls back the transaction. (EN)<br />
    ///     Xác minh rằng UpdateAsync từ chối yêu cầu không hợp lệ trên giao dịch đang có mà không ghi vào repository và
    ///     rollback giao dịch. (VI)
    /// </summary>
    [Theory]
    [InlineData(true, false, 0, 0, nameof(TransactionUpdateRequest.AccountId))]
    [InlineData(false, true, 0, 0, nameof(TransactionUpdateRequest.TransactionDate))]
    [InlineData(false, false, -1, 0, nameof(TransactionUpdateRequest.SpentAmount))]
    [InlineData(false, false, 0, 99, nameof(TransactionUpdateRequest.CategoryType))]
    public async Task UpdateAsync_ShouldThrowValidationExceptionWithoutWriting_WhenRequestIsInvalid(
        bool emptyAccount, bool emptyDate, int spentAmount, int categoryType, string invalidProperty)
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var updateRequest = new TransactionUpdateRequest
        {
            Id = transactionId,
            AccountId = emptyAccount ? Guid.Empty : Guid.CreateVersion7(),
            TransactionDate = emptyDate ? default : new DateTime(2026, 3, 15),
            SpentAmount = spentAmount,
            CategoryType = (CategoryType)categoryType
        };
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync(new Transaction { Id = transactionId });
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        var transactionMock = new Mock<IDbContextTransaction>();
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);
        var loggerMock = new Mock<ILogger<TransactionService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.UpdateAsync(transactionId, updateRequest);

        // Assert
        (await act.Should().ThrowAsync<ValidationException>())
            .Which.Errors.Should().Contain(error => error.PropertyName == invalidProperty);
        transactionMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        transactionMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        repoMock.Verify(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static readonly Guid StoredOwnerId = new(11, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>
    ///     Request owners that must never reach the stored row: omitted, another user, and the empty id. (EN)<br />
    ///     Owner trong request không bao giờ được ghi vào bản ghi: bỏ trống, người dùng khác và id rỗng. (VI)
    /// </summary>
    public static TheoryData<Guid?> IgnoredRequestOwners => new()
    {
        null,
        new Guid(12, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        Guid.Empty
    };

    /// <summary>
    ///     Verifies that UpdateAsync writes the stored owner of an ordinary transaction and still applies the other
    ///     fields when the request owner is omitted, another user or the empty id (null, another Guid, Guid.Empty). (EN)<br />
    ///     Xác minh rằng UpdateAsync ghi owner đang lưu của giao dịch thường và vẫn áp dụng các trường khác khi owner
    ///     trong request bị bỏ trống, là người dùng khác hoặc là id rỗng (null, Guid khác, Guid.Empty). (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(IgnoredRequestOwners))]
    public async Task UpdateAsync_ShouldKeepStoredOwner_WhenRequestOwnerIsOmittedOrDifferent(Guid? requestOwner)
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var accountId = Guid.CreateVersion7();
        var updateRequest = new TransactionUpdateRequest
        {
            Id = transactionId,
            AccountId = accountId,
            UserId = requestOwner,
            TransactionDate = new DateTime(2026, 3, 15),
            Description = "Updated Description",
            RevenueAmount = 0,
            SpentAmount = 75
        };
        var stored = new Transaction
        {
            Id = transactionId,
            AccountId = accountId,
            UserId = StoredOwnerId,
            TransactionDate = new DateTime(2026, 3, 15),
            Description = "Old Description",
            RevenueAmount = 0,
            SpentAmount = 10
        };
        Transaction? written = null;
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync(stored);
        repoMock.Setup(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()))
            .Callback<Transaction, CancellationToken>((entity, _) => written = entity)
            .ReturnsAsync(1);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(Mock.Of<IDbContextTransaction>());
        var service = CreateService(_mapper, unitOfWorkMock.Object, new Mock<ILogger<TransactionService>>().Object);

        // Act
        var result = await service.UpdateAsync(transactionId, updateRequest);

        // Assert
        written.Should().NotBeNull();
        written!.UserId.Should().Be(StoredOwnerId);
        written.Description.Should().Be("Updated Description");
        written.SpentAmount.Should().Be(75);
        result.Should().NotBeNull();
        result!.UserId.Should().Be(StoredOwnerId);
    }

    /// <summary>
    ///     Verifies that UpdateAsync applies every field of the request and keeps the owner when the request carries the
    ///     stored owner. (EN)<br />
    ///     Xác minh rằng UpdateAsync áp dụng mọi trường của request và giữ nguyên owner khi request mang đúng owner đang
    ///     lưu. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldUpdateFields_WhenRequestCarriesTheStoredOwner()
    {
        // Arrange
        var transactionId = Guid.CreateVersion7();
        var oldAccountId = Guid.CreateVersion7();
        var newAccountId = Guid.CreateVersion7();
        var updateRequest = new TransactionUpdateRequest
        {
            Id = transactionId,
            AccountId = newAccountId,
            UserId = StoredOwnerId,
            TransactionDate = new DateTime(2026, 4, 20),
            Description = "Updated Description",
            RevenueAmount = 30,
            SpentAmount = 75
        };
        var stored = new Transaction
        {
            Id = transactionId,
            AccountId = oldAccountId,
            UserId = StoredOwnerId,
            TransactionDate = new DateTime(2026, 3, 15),
            Description = "Old Description",
            RevenueAmount = 0,
            SpentAmount = 10
        };
        Transaction? written = null;
        var repoMock = new Mock<IBaseRepository<Transaction, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(transactionId)).ReturnsAsync(stored);
        repoMock.Setup(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()))
            .Callback<Transaction, CancellationToken>((entity, _) => written = entity)
            .ReturnsAsync(1);
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Transaction, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(Mock.Of<IDbContextTransaction>());
        var service = CreateService(_mapper, unitOfWorkMock.Object, new Mock<ILogger<TransactionService>>().Object);

        // Act
        var result = await service.UpdateAsync(transactionId, updateRequest);

        // Assert
        written.Should().NotBeNull();
        written!.UserId.Should().Be(StoredOwnerId);
        written.AccountId.Should().Be(newAccountId);
        written.TransactionDate.Should().Be(new DateTime(2026, 4, 20));
        written.Description.Should().Be("Updated Description");
        written.RevenueAmount.Should().Be(30);
        written.SpentAmount.Should().Be(75);
        result.Should().NotBeNull();
        result!.UserId.Should().Be(StoredOwnerId);
    }
}
