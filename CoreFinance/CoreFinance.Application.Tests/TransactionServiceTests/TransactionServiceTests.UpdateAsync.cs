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

    // ------------------------------------------------------------------ deleted accounts
    // The soft-delete query filter does not run on mocked repositories, so these tests cannot show that a deleted
    // account is read. TransactionWriteGuardPostgresTests proves that; here are the service decisions around it.

    private static readonly DateTime KeptDay = new(2026, 3, 15, 2, 0, 0);

    /// <summary>
    ///     Verifies that UpdateAsync writes a change on a kept account marked deleted, without checking its InitDate
    ///     while the business day is unchanged. (EN)<br />
    ///     Xác minh rằng UpdateAsync ghi thay đổi trên account giữ nguyên đã bị đánh dấu xóa, và không kiểm InitDate của
    ///     nó khi ngày nghiệp vụ không đổi. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldWriteWithoutCheckingInitDate_WhenTheKeptAccountIsDeletedAndTheDayIsUnchanged()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var update = ArrangeUpdate(accountId, DeletedAccount(accountId, new DateOnly(2026, 3, 20)));
        var request = RequestFor(update.Stored.Id, accountId, KeptDay, "Edited after the account was deleted");

        // Act
        await update.Service.UpdateAsync(update.Stored.Id, request);

        // Assert
        update.Transactions.Verify(r => r.UpdateAsync(
            It.Is<Transaction>(t => t.AccountId == accountId && t.Description == "Edited after the account was deleted"),
            It.IsAny<CancellationToken>()), Times.Once);
        update.DatabaseTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    ///     Verifies that UpdateAsync applies the InitDate of a kept account marked deleted when the business day changes,
    ///     writes nothing and rolls back. (EN)<br />
    ///     Xác minh rằng UpdateAsync áp InitDate của account giữ nguyên đã bị đánh dấu xóa khi đổi ngày nghiệp vụ, không
    ///     ghi gì và rollback. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldThrowBeforeInitDateWithoutWriting_WhenTheKeptAccountIsDeletedAndTheNewDayIsEarlier()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var update = ArrangeUpdate(accountId, DeletedAccount(accountId, new DateOnly(2026, 3, 10)));
        var request = RequestFor(update.Stored.Id, accountId, new DateTime(2026, 3, 8, 2, 0, 0), "Too early");

        // Act
        Func<Task> act = async () => await update.Service.UpdateAsync(update.Stored.Id, request);

        // Assert
        await act.Should().ThrowAsync<TransactionBeforeInitDateException>();
        AssertNothingWritten(update);
    }

    /// <summary>
    ///     Verifies that UpdateAsync still rejects, on AccountId, a kept account that owner scope does not return, and
    ///     writes nothing. (EN)<br />
    ///     Xác minh rằng UpdateAsync vẫn từ chối trên AccountId account giữ nguyên mà phạm vi owner không trả về, và không
    ///     ghi gì. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldRejectWithoutWriting_WhenTheKeptAccountIsOutsideOwnerScope()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var update = ArrangeUpdate(accountId);
        var request = RequestFor(update.Stored.Id, accountId, KeptDay, "Foreign account");

        // Act
        Func<Task> act = async () => await update.Service.UpdateAsync(update.Stored.Id, request);

        // Assert
        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Should().ContainSingle().Which.Should()
            .Match<FluentValidation.Results.ValidationFailure>(error =>
                error.PropertyName == nameof(TransactionUpdateRequest.AccountId)
                && error.ErrorMessage == CoreFinanceMessages.AccountNotFound);
        AssertNothingWritten(update);
    }

    /// <summary>
    ///     Verifies that UpdateAsync rejects a move from a deleted account to an account that cannot be read, and writes
    ///     nothing. (EN)<br />
    ///     Xác minh rằng UpdateAsync từ chối chuyển từ account đã xóa sang account không đọc được, và không ghi gì. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldRejectWithoutWriting_WhenTheNewAccountCannotBeRead()
    {
        // Arrange
        var storedAccountId = Guid.CreateVersion7();
        var update = ArrangeUpdate(storedAccountId, DeletedAccount(storedAccountId, new DateOnly(2026, 3, 1)));
        var request = RequestFor(update.Stored.Id, Guid.CreateVersion7(), KeptDay, "Moved");

        // Act
        Func<Task> act = async () => await update.Service.UpdateAsync(update.Stored.Id, request);

        // Assert
        (await act.Should().ThrowAsync<ValidationException>())
            .Which.Errors.Should().ContainSingle(error => error.PropertyName == nameof(TransactionUpdateRequest.AccountId));
        AssertNothingWritten(update);
    }

    /// <summary>
    ///     Verifies that UpdateAsync moves a transaction to a readable account when its stored account cannot be read. (EN)
    ///     <br />
    ///     Xác minh rằng UpdateAsync chuyển giao dịch sang account đọc được khi account đang lưu không đọc được. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldMoveTheTransaction_WhenTheStoredAccountCannotBeReadAndTheNewOneCan()
    {
        // Arrange
        var targetId = Guid.CreateVersion7();
        var update = ArrangeUpdate(Guid.CreateVersion7(), new Account { Id = targetId });
        var request = RequestFor(update.Stored.Id, targetId, KeptDay, "Moved to a live account");

        // Act
        await update.Service.UpdateAsync(update.Stored.Id, request);

        // Assert
        update.Transactions.Verify(
            r => r.UpdateAsync(It.Is<Transaction>(t => t.AccountId == targetId), It.IsAny<CancellationToken>()),
            Times.Once);
        update.DatabaseTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    private sealed record UpdateArrangement(
        TransactionService Service,
        Transaction Stored,
        Mock<IBaseRepository<Transaction, Guid>> Transactions,
        Mock<IDbContextTransaction> DatabaseTransaction);

    // A stored transaction on KeptDay; the given rows are the only accounts the update can read.
    private UpdateArrangement ArrangeUpdate(Guid storedAccountId, params Account[] readableAccounts)
    {
        var stored = new Transaction
        {
            Id = Guid.CreateVersion7(), AccountId = storedAccountId, UserId = StoredOwnerId,
            TransactionDate = KeptDay, Description = "Stored", SpentAmount = 10
        };
        var transactions = new Mock<IBaseRepository<Transaction, Guid>>();
        transactions.Setup(r => r.GetByIdAsync(stored.Id)).ReturnsAsync(stored);
        transactions.Setup(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var databaseTransaction = new Mock<IDbContextTransaction>();
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(u => u.Repository<Transaction, Guid>()).Returns(transactions.Object);
        unitOfWork.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(databaseTransaction.Object);
        var service = CreateService(_mapper, unitOfWork.Object, new Mock<ILogger<TransactionService>>().Object);

        // Set after CreateService, so that these rows replace its "every locked account exists" stand-in.
        var accounts = new Mock<IBaseRepository<Account, Guid>>();
        accounts.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Account, object>>[]>()))
            .Returns(() => readableAccounts.ToList().BuildMock());
        unitOfWork.Setup(u => u.Repository<Account, Guid>()).Returns(accounts.Object);

        return new UpdateArrangement(service, stored, transactions, databaseTransaction);
    }

    private static Account DeletedAccount(Guid id, DateOnly initDate) =>
        new() { Id = id, InitDate = initDate, IsDeleted = "20260301000000" };

    private static TransactionUpdateRequest RequestFor(Guid id, Guid accountId, DateTime date, string description) =>
        new()
        {
            Id = id, AccountId = accountId, TransactionDate = date, Description = description, SpentAmount = 10
        };

    private static void AssertNothingWritten(UpdateArrangement update)
    {
        update.Transactions.Verify(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()),
            Times.Never);
        update.DatabaseTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        update.DatabaseTransaction.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    // ------------------------------------------------------------------ balance lock

    private static TransactionUpdateRequest LockUpdateRequest(Transaction row) => new()
    {
        Id = row.Id, AccountId = row.AccountId!.Value, TransactionDate = row.TransactionDate, No = row.No,
        SpentAmount = row.SpentAmount, RevenueAmount = row.RevenueAmount, CategoryType = row.CategoryType,
        Description = row.Description
    };

    /// <summary>
    ///     Verifies that UpdateAsync refuses to move a row after the marker to a position that is not after it, the id
    ///     deciding between equal dates and No. (EN)<br />
    ///     Xác minh rằng UpdateAsync từ chối dời dòng đứng sau mốc tới vị trí không đứng sau mốc, id quyết định khi
    ///     ngày và No bằng nhau. (VI)
    /// </summary>
    [Theory]
    [InlineData(-1, 1d, "90000000-0000-0000-0000-000000000000")]
    [InlineData(0, 1d, "90000000-0000-0000-0000-000000000000")]
    [InlineData(0, 2d, "70000000-0000-0000-0000-000000000000")]
    public async Task UpdateAsync_ShouldThrowBalanceLockWithoutWriting_WhenNewPositionIsNotAfterTheMarker(
        int secondsFromMarker, double no, string id)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var row = LockRow(accountId, LockMarkerDate.AddDays(11), 1, Guid.Parse(id));
        var request = LockUpdateRequest(row);
        request.TransactionDate = LockMarkerDate.AddSeconds(secondsFromMarker);
        request.No = no;
        var harness = new LockHarness(_mapper, [LockHarness.LockedAccount(accountId)], row,
            LockRow(accountId, LockMarkerDate, 2, LockMarkerId, true));

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(row.Id, request);

        // Assert
        await harness.ShouldRefuseBeforeWriting(act);
    }

    /// <summary>
    ///     Verifies that UpdateAsync refuses to move a locked row, the marker itself included, out of the region.
    ///     (EN)<br />
    ///     Xác minh rằng UpdateAsync từ chối dời dòng khóa, kể cả chính dòng mốc, ra ngoài đoạn khóa. (VI)
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAsync_ShouldThrowBalanceLockWithoutWriting_WhenOldPositionIsNotAfterTheMarker(
        bool moveTheMarker)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var marker = LockRow(accountId, LockMarkerDate, 2, LockMarkerId, true);
        var earlier = LockRow(accountId, LockMarkerDate.AddDays(-8), 1, locked: true);
        var row = moveTheMarker ? marker : earlier;
        var request = LockUpdateRequest(row);
        request.TransactionDate = LockMarkerDate.AddDays(11);
        var harness = new LockHarness(_mapper, [LockHarness.LockedAccount(accountId)], marker, earlier);

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(row.Id, request);

        // Assert
        await harness.ShouldRefuseBeforeWriting(act);
    }

    /// <summary>
    ///     Verifies that UpdateAsync refuses a move out of the region of the old account and into the region of the new
    ///     one. (EN)<br />
    ///     Xác minh rằng UpdateAsync từ chối chuyển ra khỏi đoạn khóa của account cũ và vào đoạn khóa của account mới.
    ///     (VI)
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAsync_ShouldThrowBalanceLockWithoutWriting_WhenEitherAccountIsLockedThere(
        bool leaveTheLockedAccount)
    {
        // Arrange
        var lockedAccountId = Guid.CreateVersion7();
        var openAccountId = Guid.CreateVersion7();
        var marker = LockRow(lockedAccountId, LockMarkerDate, 2, LockMarkerId, true);
        var row = LockRow(leaveTheLockedAccount ? lockedAccountId : openAccountId, LockMarkerDate.AddDays(-8), 1,
            locked: leaveTheLockedAccount);
        var request = LockUpdateRequest(row);
        request.AccountId = leaveTheLockedAccount ? openAccountId : lockedAccountId;
        var harness = new LockHarness(_mapper,
            [LockHarness.LockedAccount(lockedAccountId), new Account { Id = openAccountId }], marker, row);

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(row.Id, request);

        // Assert
        await harness.ShouldRefuseBeforeWriting(act);
    }

    /// <summary>
    ///     Verifies that UpdateAsync moves a row between two positions after the marker, also to its instant and No
    ///     with a higher id. (EN)<br />
    ///     Xác minh rằng UpdateAsync dời được dòng giữa hai vị trí sau mốc, kể cả tới đúng thời điểm và No của mốc với
    ///     id lớn hơn. (VI)
    /// </summary>
    [Theory]
    [InlineData(0, 2d)]
    [InlineData(1, 1d)]
    public async Task UpdateAsync_ShouldUpdate_WhenBothPositionsAreAfterTheMarker(int secondsFromMarker, double no)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var row = LockRow(accountId, LockMarkerDate.AddDays(11), 1,
            Guid.Parse("90000000-0000-0000-0000-000000000000"));
        var request = LockUpdateRequest(row);
        request.TransactionDate = LockMarkerDate.AddSeconds(secondsFromMarker);
        request.No = no;
        var harness = new LockHarness(_mapper, [LockHarness.LockedAccount(accountId)], row,
            LockRow(accountId, LockMarkerDate, 2, LockMarkerId, true));

        // Act
        await harness.Service.UpdateAsync(row.Id, request);

        // Assert
        harness.Rows.Verify(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    ///     Verifies that UpdateAsync saves a description edit of a locked row, the marker included: the position does
    ///     not change. (EN)<br />
    ///     Xác minh rằng UpdateAsync lưu được sửa mô tả của dòng khóa, kể cả dòng mốc: vị trí không đổi. (VI)
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-8)]
    public async Task UpdateAsync_ShouldUpdate_WhenOnlyTheDescriptionOfALockedRowChanges(int daysFromMarker)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var marker = LockRow(accountId, LockMarkerDate, 2, LockMarkerId, true);
        var row = daysFromMarker == 0
            ? marker
            : LockRow(accountId, LockMarkerDate.AddDays(daysFromMarker), 1, locked: true);
        var request = LockUpdateRequest(row);
        request.Description = "Edited";
        var harness = new LockHarness(_mapper, [LockHarness.LockedAccount(accountId)],
            row == marker ? [marker] : [marker, row]);

        // Act
        var result = await harness.Service.UpdateAsync(row.Id, request);

        // Assert
        result!.Description.Should().Be("Edited");
        harness.Rows.Verify(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    ///     Verifies that UpdateAsync reports a day before InitDate rather than the balance lock. (EN)<br />
    ///     Xác minh rằng UpdateAsync báo ngày trước InitDate thay vì báo khóa số dư. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldThrowBeforeInitDate_WhenTheNewDayIsAlsoInTheLockedRegion()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var account = LockHarness.LockedAccount(accountId);
        account.InitDate = new DateOnly(2026, 3, 1);
        var row = LockRow(accountId, LockMarkerDate.AddDays(11), 1);
        var request = LockUpdateRequest(row);
        request.TransactionDate = new DateTime(2026, 2, 1, 9, 0, 0);
        var harness = new LockHarness(_mapper, [account], row,
            LockRow(accountId, LockMarkerDate, 2, LockMarkerId, true));

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(row.Id, request);

        // Assert
        await act.Should().ThrowAsync<TransactionBeforeInitDateException>();
    }

    /// <summary>
    ///     Verifies that UpdateAsync reads no transaction but the edited one when the account has no marker. (EN)<br />
    ///     Xác minh rằng UpdateAsync chỉ đọc đúng giao dịch đang sửa khi account không có mốc. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldNotQueryAMarker_WhenAccountIsNotLocked()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var row = LockRow(accountId, LockMarkerDate, 1);
        var request = LockUpdateRequest(row);
        request.TransactionDate = LockMarkerDate.AddDays(-8);
        var harness = new LockHarness(_mapper, [new Account { Id = accountId }], row);

        // Act
        await harness.Service.UpdateAsync(row.Id, request);

        // Assert
        harness.RowReads.Should().Be(1);
        harness.Rows.Verify(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ------------------------------------------------------------------ credit limit

    // A stored row with every limit input filled, on an account of one type; a target type moves the request to a second
    // account of that type. The recalculation marks the service creates are captured.
    private sealed class LimitUpdate
    {
        public LimitUpdate(IMapper mapper, AccountType storedType, AccountType? targetType = null)
        {
            var storedAccount = new Account { Id = Guid.CreateVersion7(), Type = storedType };
            var targetAccount = targetType is { } type
                ? new Account { Id = Guid.CreateVersion7(), Type = type }
                : storedAccount;
            TargetAccountId = targetAccount.Id;
            Account[] owned = [storedAccount, targetAccount];
            Stored = new Transaction
            {
                Id = Guid.CreateVersion7(), AccountId = storedAccount.Id, UserId = StoredOwnerId,
                TransactionDate = KeptDay, No = 1, SpentAmount = 10, IncreaseCreditLimit = 500, AvailableLimit = 700,
                AvailableLimitManual = 11, AvailableLimitBank = 22
            };

            var rows = new Mock<IBaseRepository<Transaction, Guid>>();
            rows.Setup(r => r.GetByIdAsync(Stored.Id)).ReturnsAsync(Stored);
            rows.Setup(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
            var unitOfWork = new Mock<IUnitOfWork>();
            unitOfWork.Setup(u => u.Repository<Transaction, Guid>()).Returns(rows.Object);
            unitOfWork.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(Mock.Of<IDbContextTransaction>());
            Service = CreateService(mapper, unitOfWork.Object, Mock.Of<ILogger<TransactionService>>());

            // Set after CreateService, so that these replace its stand-ins.
            var accounts = new Mock<IBaseRepository<Account, Guid>>();
            accounts.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Account, object>>[]>()))
                .Returns(() => owned.Distinct().ToList().BuildMock());
            accounts.Setup(r => r.GetByIdNoTrackingAsync(It.IsAny<Guid>(),
                    It.IsAny<Expression<Func<Account, object>>[]>()))
                .ReturnsAsync((Guid id, Expression<Func<Account, object>>[] _) => owned.FirstOrDefault(a => a.Id == id));
            unitOfWork.Setup(u => u.Repository<Account, Guid>()).Returns(accounts.Object);
            var marks = EmptyMarkRepository();
            marks.Setup(r => r.CreateAsync(It.IsAny<AccountBalanceState>(), It.IsAny<CancellationToken>()))
                .Callback<AccountBalanceState, CancellationToken>((mark, _) => Marks.Add(mark))
                .ReturnsAsync(1);
            unitOfWork.Setup(u => u.Repository<AccountBalanceState, Guid>()).Returns(marks.Object);
        }

        public TransactionService Service { get; }
        public Transaction Stored { get; }
        public Guid TargetAccountId { get; }
        public List<AccountBalanceState> Marks { get; } = [];

        // The request that changes nothing but the account of a move: it leaves all three limits out.
        public TransactionUpdateRequest Request() => new()
        {
            Id = Stored.Id, AccountId = TargetAccountId, TransactionDate = KeptDay, No = 1, SpentAmount = 10,
            IncreaseCreditLimit = 500
        };

        public Task<TransactionViewModel?> UpdateAsync(TransactionUpdateRequest request) =>
            Service.UpdateAsync(Stored.Id, request);
    }

    public static TheoryData<decimal?> SentAvailableLimits => new() { 999m, null, 10000000000000000m };

    /// <summary>
    ///     Verifies that UpdateAsync keeps the stored AvailableLimit of a row that stays on a credit card, whatever the
    ///     request sends, a value too large to store included. (EN)<br />
    ///     Xác minh rằng UpdateAsync giữ AvailableLimit đang lưu của dòng ở lại thẻ tín dụng, request gửi gì cũng vậy, kể
    ///     cả số quá lớn để lưu. (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(SentAvailableLimits))]
    public async Task UpdateAsync_ShouldKeepTheStoredAvailableLimit_WhenTheRowStaysOnACard(decimal? sent)
    {
        // Arrange
        var update = new LimitUpdate(_mapper, AccountType.CreditCard);
        var request = update.Request();
        request.AvailableLimit = sent;

        // Act
        var result = await update.UpdateAsync(request);

        // Assert
        update.Stored.AvailableLimit.Should().Be(700);
        result!.AvailableLimit.Should().Be(700);
    }

    /// <summary>
    ///     Verifies that UpdateAsync leaves AvailableLimit empty when a row moves and the old or the new account is a
    ///     credit card. (EN)<br />
    ///     Xác minh rằng UpdateAsync để trống AvailableLimit khi dòng chuyển account mà account cũ hoặc mới là thẻ tín
    ///     dụng. (VI)
    /// </summary>
    [Theory]
    [InlineData(AccountType.CreditCard, AccountType.Wallet)]
    [InlineData(AccountType.Wallet, AccountType.CreditCard)]
    [InlineData(AccountType.CreditCard, AccountType.CreditCard)]
    public async Task UpdateAsync_ShouldEmptyAvailableLimit_WhenTheRowMovesFromOrToACard(AccountType storedType,
        AccountType targetType)
    {
        // Arrange
        var update = new LimitUpdate(_mapper, storedType, targetType);
        var request = update.Request();
        request.AvailableLimit = 999;

        // Act
        var result = await update.UpdateAsync(request);

        // Assert
        update.Stored.AccountId.Should().Be(update.TargetAccountId);
        update.Stored.AvailableLimit.Should().BeNull();
        result!.AvailableLimit.Should().BeNull();
    }

    /// <summary>
    ///     Verifies that UpdateAsync stores the sent AvailableLimit, an empty one included, when no credit card is
    ///     involved. (EN)<br />
    ///     Xác minh rằng UpdateAsync lưu AvailableLimit được gửi, kể cả để trống, khi không có thẻ tín dụng. (VI)
    /// </summary>
    [Theory]
    [InlineData(AccountType.Wallet, null, 999)]
    [InlineData(AccountType.Wallet, null, null)]
    [InlineData(AccountType.Bank, AccountType.Wallet, 999)]
    [InlineData(AccountType.DebitCard, null, 999)]
    public async Task UpdateAsync_ShouldStoreTheSentAvailableLimit_WhenNoCardIsInvolved(AccountType storedType,
        AccountType? targetType, int? sent)
    {
        // Arrange
        var update = new LimitUpdate(_mapper, storedType, targetType);
        var request = update.Request();
        request.AvailableLimit = sent;

        // Act
        await update.UpdateAsync(request);

        // Assert
        update.Stored.AvailableLimit.Should().Be(sent);
    }

    /// <summary>
    ///     Verifies that UpdateAsync keeps the stored AvailableLimitManual and AvailableLimitBank of a request without
    ///     them. (EN)<br />
    ///     Xác minh rằng UpdateAsync giữ AvailableLimitManual và AvailableLimitBank đang lưu khi request không gửi. (VI)
    /// </summary>
    [Theory]
    [InlineData(AccountType.CreditCard)]
    [InlineData(AccountType.Wallet)]
    public async Task UpdateAsync_ShouldKeepManualAndBankLimits_WhenTheyAreNotSent(AccountType type)
    {
        // Arrange
        var update = new LimitUpdate(_mapper, type);

        // Act
        var result = await update.UpdateAsync(update.Request());

        // Assert
        update.Stored.AvailableLimitManual.Should().Be(11);
        update.Stored.AvailableLimitBank.Should().Be(22);
        result!.AvailableLimitManual.Should().Be(11);
        result.AvailableLimitBank.Should().Be(22);
    }

    /// <summary>
    ///     Verifies that UpdateAsync stores the sent AvailableLimitManual and AvailableLimitBank, zero included. (EN)<br />
    ///     Xác minh rằng UpdateAsync lưu AvailableLimitManual và AvailableLimitBank được gửi, kể cả 0. (VI)
    /// </summary>
    [Theory]
    [InlineData(0, -5)]
    [InlineData(33, 44)]
    public async Task UpdateAsync_ShouldStoreManualAndBankLimits_WhenTheyAreSent(int manual, int bank)
    {
        // Arrange
        var update = new LimitUpdate(_mapper, AccountType.CreditCard);
        var request = update.Request();
        request.AvailableLimitManual = manual;
        request.AvailableLimitBank = bank;

        // Act
        await update.UpdateAsync(request);

        // Assert
        update.Stored.AvailableLimitManual.Should().Be(manual);
        update.Stored.AvailableLimitBank.Should().Be(bank);
    }

    /// <summary>
    ///     Verifies that UpdateAsync marks the account from the row when only IncreaseCreditLimit changes, also when it
    ///     is left out and so cleared. (EN)<br />
    ///     Xác minh rằng UpdateAsync đánh dấu account từ dòng đó khi chỉ IncreaseCreditLimit đổi, kể cả khi không gửi nên
    ///     bị xóa. (VI)
    /// </summary>
    [Theory]
    [InlineData(AccountType.CreditCard, 600)]
    [InlineData(AccountType.CreditCard, 0)]
    [InlineData(AccountType.CreditCard, null)]
    [InlineData(AccountType.Wallet, 600)]
    public async Task UpdateAsync_ShouldMarkFromTheRow_WhenOnlyIncreaseCreditLimitChanges(AccountType type, int? sent)
    {
        // Arrange
        var update = new LimitUpdate(_mapper, type);
        var request = update.Request();
        request.IncreaseCreditLimit = sent;

        // Act
        await update.UpdateAsync(request);

        // Assert
        var mark = update.Marks.Should().ContainSingle().Subject;
        mark.AccountId.Should().Be(update.TargetAccountId);
        mark.RecalculateFrom.Should().Be(KeptDay);
    }

    /// <summary>
    ///     Verifies that UpdateAsync marks nothing when IncreaseCreditLimit and every amount stay as stored. (EN)<br />
    ///     Xác minh rằng UpdateAsync không đánh dấu khi IncreaseCreditLimit và mọi số tiền giữ nguyên. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldNotMark_WhenIncreaseCreditLimitIsUnchanged()
    {
        // Arrange
        var update = new LimitUpdate(_mapper, AccountType.CreditCard);
        var request = update.Request();
        request.Description = "Edited";

        // Act
        await update.UpdateAsync(request);

        // Assert
        update.Marks.Should().BeEmpty();
    }
}
