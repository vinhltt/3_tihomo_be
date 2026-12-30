using System.Linq.Expressions;
using System.Text.Json;
using CoreFinance.Application.Services;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.UnitOfWorks;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using MockQueryable;
using Moq;

namespace CoreFinance.Application.Tests.AccountServiceTests;

/// <summary>
///     Contains test cases for the GetByIdAsync method of AccountService. (EN)<br />
///     Chứa các trường hợp kiểm thử cho phương thức GetByIdAsync của AccountService. (VI)
/// </summary>
public partial class AccountServiceTests
{
    /// <summary>
    ///     Verifies that GetByIdAsync returns the correct account ViewModel when the account exists. (EN)<br />
    ///     Xác minh rằng GetByIdAsync trả về đúng ViewModel của tài khoản khi tài khoản tồn tại. (VI)
    /// </summary>
    [Fact]
    public async Task GetByIdAsync_ShouldReturnAccount_WhenAccountExists()
    {
        // Arrange
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        var loggerMock = new Mock<ILogger<AccountService>>();
        var repositoryMock = new Mock<IBaseRepository<Account, Guid>>();

        var accountId = Guid.CreateVersion7();
        var account = new Account { Id = accountId, Name = "Test Account" };

        unitOfWorkMock.Setup(uow => uow.Repository<Account, Guid>()).Returns(repositoryMock.Object);
        repositoryMock.Setup(repo => repo.GetByIdNoTrackingAsync(accountId)).ReturnsAsync(account);

        var accountService = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await accountService.GetByIdAsync(accountId);

        // Assert
        result.Should().NotBeNull();
        result.Id.Should().Be(accountId);
        result.Name.Should().Be("Test Account");
    }

    /// <summary>
    ///     Verifies that GetByIdAsync returns null when the account does not exist in the repository. (EN)<br />
    ///     Xác minh rằng GetByIdAsync trả về null khi tài khoản không tồn tại trong repository. (VI)
    /// </summary>
    [Fact]
    public async Task GetByIdAsync_ShouldReturnNull_WhenAccountDoesNotExist()
    {
        // Arrange
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        var loggerMock = new Mock<ILogger<AccountService>>();
        var repositoryMock = new Mock<IBaseRepository<Account, Guid>>();

        var accountId = Guid.CreateVersion7();

        unitOfWorkMock.Setup(uow => uow.Repository<Account, Guid>()).Returns(repositoryMock.Object);
        repositoryMock.Setup(repo => repo.GetByIdAsync(accountId)).ReturnsAsync((Account?)null);

        var accountService = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await accountService.GetByIdAsync(accountId);

        // Assert
        result.Should().BeNull();
    }

    /// <summary>
    ///     Verifies that GetByIdAsync returns the id, date and balance of the marker transaction of a locked account. (EN)<br />
    ///     Xác minh GetByIdAsync trả id, ngày và số dư của giao dịch mốc của tài khoản đang khóa. (VI)
    /// </summary>
    [Fact]
    public async Task GetByIdAsync_ShouldReturnLockedMarker_WhenAccountIsLocked()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var marker = new Transaction
        {
            Id = Guid.CreateVersion7(), AccountId = accountId, Balance = 750.25m,
            TransactionDate = new DateTime(2026, 3, 5, 9, 0, 0), IsBalanceLocked = true
        };
        // Rows before and after the marker, so that neither of them passes for it.
        var before = new Transaction
        {
            Id = Guid.CreateVersion7(), AccountId = accountId, Balance = 100m,
            TransactionDate = new DateTime(2026, 3, 1, 9, 0, 0), IsBalanceLocked = true
        };
        var after = new Transaction
        {
            Id = Guid.CreateVersion7(), AccountId = accountId, Balance = 900m,
            TransactionDate = new DateTime(2026, 3, 9, 9, 0, 0)
        };
        var account = new Account { Id = accountId, Name = "Locked Account", LastLockedTransactionId = marker.Id };
        var accountService = CreateDetailService(account, [before, marker, after]);

        // Act
        var result = await accountService.GetByIdAsync(accountId);

        // Assert
        var detail = SerializeAsReturned(result);
        detail.GetProperty("Name").GetString().Should().Be("Locked Account");
        detail.GetProperty("LastLockedTransactionId").GetGuid().Should().Be(marker.Id);
        detail.GetProperty("LastLockedDate").GetString().Should().StartWith("2026-03-05");
        detail.GetProperty("LastLockedBalance").GetDecimal().Should().Be(750.25m);
    }

    /// <summary>
    ///     Verifies that GetByIdAsync returns no lock information when nothing is locked. (EN)<br />
    ///     Xác minh GetByIdAsync không trả thông tin khóa khi chưa khóa gì. (VI)
    /// </summary>
    [Fact]
    public async Task GetByIdAsync_ShouldReturnNoLockInformation_WhenNothingIsLocked()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var row = new Transaction
        {
            Id = Guid.CreateVersion7(), AccountId = accountId, Balance = 100m,
            TransactionDate = new DateTime(2026, 3, 1, 9, 0, 0)
        };
        var accountService = CreateDetailService(new Account { Id = accountId, Name = "Open Account" }, [row]);

        // Act
        var result = await accountService.GetByIdAsync(accountId);

        // Assert
        var detail = SerializeAsReturned(result);
        foreach (var property in new[] { "LastLockedTransactionId", "LastLockedDate", "LastLockedBalance" })
            (!detail.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
                .Should().BeTrue($"{property} has no value without a marker");
    }

    // Every read path of the two repositories answers from the same rows.
    private AccountService CreateDetailService(Account account, List<Transaction> rows)
    {
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        var accounts = new Mock<IBaseRepository<Account, Guid>>();
        var transactions = new Mock<IBaseRepository<Transaction, Guid>>();
        unitOfWorkMock.Setup(uow => uow.Repository<Account, Guid>()).Returns(accounts.Object);
        unitOfWorkMock.Setup(uow => uow.Repository<Transaction, Guid>()).Returns(transactions.Object);
        accounts.Setup(repo => repo.GetByIdNoTrackingAsync(account.Id)).ReturnsAsync(account);
        accounts.Setup(repo => repo.GetNoTrackingEntities()).Returns(() => new List<Account> { account }.BuildMock());
        transactions.Setup(repo => repo.GetByIdNoTrackingAsync(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id, Expression<Func<Transaction, object>>[] _) =>
                rows.SingleOrDefault(row => row.Id == id));
        transactions.Setup(repo => repo.GetNoTrackingEntities()).Returns(() => rows.BuildMock());
        return CreateService(_mapper, unitOfWorkMock.Object, new Mock<ILogger<AccountService>>().Object);
    }

    // The API writes the runtime type of the result, so members a derived view adds are part of the answer.
    private static JsonElement SerializeAsReturned(object? result)
    {
        result.Should().NotBeNull();
        return JsonSerializer.SerializeToElement(result, result!.GetType());
    }
}