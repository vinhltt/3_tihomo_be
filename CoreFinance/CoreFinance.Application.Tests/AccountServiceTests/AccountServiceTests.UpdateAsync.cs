using AutoMapper;
using Bogus;
using CoreFinance.Application.Utilities;
using CoreFinance.Application.DTOs.Account;
using CoreFinance.Application.Services;
using CoreFinance.Application.Validators;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using MockQueryable;
using Moq;
using Shared.Contracts.Exceptions;
using Shared.EntityFramework.BaseEfModels;
using System.Linq.Expressions;

namespace CoreFinance.Application.Tests.AccountServiceTests;

/// <summary>
///     Contains test cases for the UpdateAsync method of AccountService. (EN)<br />
///     Chứa các trường hợp kiểm thử cho phương thức UpdateAsync của AccountService. (VI)
/// </summary>
public partial class AccountServiceTests
{
    /// <summary>
    ///     Verifies that UpdateAsync returns the updated ViewModel when the update is successful with a valid request. (EN)
    ///     <br />
    ///     Xác minh rằng UpdateAsync trả về ViewModel đã cập nhật khi việc cập nhật thành công với yêu cầu hợp lệ. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ValidRequest_ReturnsUpdatedViewModel()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var updateRequest = new Faker<AccountUpdateRequest>()
            .RuleFor(r => r.Id, accountId)
            .RuleFor(r => r.Name, f => f.Finance.AccountName())
            .RuleFor(r => r.Type, f => f.PickRandom<AccountType>().ToString())
            .RuleFor(r => r.Currency, f => f.Finance.Currency().Code)
            .RuleFor(r => r.InitialBalance, 100m)
            .RuleFor(r => r.InitDate, new DateOnly(2026, 5, 1))
            .Generate();

        var existingAccount = new Faker<Account>()
            .RuleFor(a => a.Id, accountId)
            .RuleFor(a => a.Name, "Old Account Name")
            .RuleFor(a => a.Type, AccountType.Bank)
            .RuleFor(a => a.Currency, "USD")
            .Generate();

        var accountAfterInternalMap = _mapper.Map(updateRequest, new Account());
        accountAfterInternalMap.Id = existingAccount.Id;

        var expectedViewModel = _mapper.Map<AccountViewModel>(accountAfterInternalMap);
        expectedViewModel.Name = updateRequest.Name;

        var repoMock = new Mock<IBaseRepository<Account, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(accountId))
            .ReturnsAsync(existingAccount);
        repoMock.Setup(r => r.UpdateAsync(It.Is<Account>(acc => acc.Id == accountId && acc.Name == updateRequest.Name)))
            .ReturnsAsync(1);

        var transactionMock = new Mock<IDbContextTransaction>();
        transactionMock.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        transactionMock.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Account, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);

        var loggerMock = new Mock<ILogger<AccountService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        var result = await service.UpdateAsync(accountId, updateRequest);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEquivalentTo(expectedViewModel, options => options.ExcludingMissingMembers());

        repoMock.Verify(r => r.GetByIdAsync(accountId), Times.Once);
        repoMock.Verify(
            r => r.UpdateAsync(It.Is<Account>(acc => acc.Id == accountId && acc.Name == updateRequest.Name)),
            Times.Once);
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
        var accountId = Guid.CreateVersion7();
        var requestWithDifferentId = new Faker<AccountUpdateRequest>()
            .RuleFor(r => r.Id, Guid.CreateVersion7())
            .Generate();

        var repoMock = new Mock<IBaseRepository<Account, Guid>>();

        var transactionMock = new Mock<IDbContextTransaction>();
        transactionMock.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        transactionMock.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Account, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);

        var loggerMock = new Mock<ILogger<AccountService>>();

        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.UpdateAsync(accountId, requestWithDifferentId);

        // Assert
        await act.Should().ThrowAsync<KeyNotFoundException>();

        repoMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>()), Times.Never);
        repoMock.Verify(r => r.UpdateAsync(It.IsAny<Account>()), Times.Never);
    }

    /// <summary>
    ///     Verifies that UpdateAsync throws an EntityNotFoundException and writes nothing when the owner-scoped read finds
    ///     no account. (EN)<br />
    ///     Xác minh rằng UpdateAsync ném EntityNotFoundException và không ghi gì khi lần đọc theo owner không thấy account.
    ///     (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_EntityNotFound_ThrowsEntityNotFoundException()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var updateRequest = new Faker<AccountUpdateRequest>()
            .RuleFor(r => r.Id, accountId)
            .RuleFor(r => r.Name, f => f.Finance.AccountName())
            .RuleFor(r => r.Type, nameof(AccountType.Bank))
            .RuleFor(r => r.Currency, "USD")
            .RuleFor(r => r.InitialBalance, 100m)
            .RuleFor(r => r.InitDate, new DateOnly(2026, 5, 1))
            .Generate();

        var repoMock = new Mock<IBaseRepository<Account, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(accountId))
            .ReturnsAsync((Account?)null);

        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Account, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(Mock.Of<IDbContextTransaction>());
        var loggerMock = new Mock<ILogger<AccountService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.UpdateAsync(accountId, updateRequest);

        // Assert
        await act.Should().ThrowAsync<EntityNotFoundException>();

        repoMock.Verify(r => r.GetByIdAsync(accountId), Times.Once);
        repoMock.Verify(r => r.UpdateAsync(It.IsAny<Account>()), Times.Never);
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
        var accountId = Guid.CreateVersion7();
        var updateRequest = new Faker<AccountUpdateRequest>()
            .RuleFor(r => r.Id, accountId)
            .RuleFor(r => r.Name, f => f.Finance.AccountName())
            .RuleFor(r => r.Type, nameof(AccountType.Bank))
            .RuleFor(r => r.Currency, "USD")
            .RuleFor(r => r.InitialBalance, 100m)
            .RuleFor(r => r.InitDate, new DateOnly(2026, 5, 1))
            .Generate();

        var existingAccount = new Faker<Account>()
            .RuleFor(a => a.Id, accountId)
            .Generate();

        var repoMock = new Mock<IBaseRepository<Account, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(accountId))
            .ReturnsAsync(existingAccount);
        repoMock.Setup(r => r.UpdateAsync(It.Is<Account>(acc => acc.Id == accountId && acc.Name == updateRequest.Name)))
            .ReturnsAsync(0);

        var transactionMock = new Mock<IDbContextTransaction>();
        transactionMock.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        transactionMock.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Account, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);

        var loggerMock = new Mock<ILogger<AccountService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.UpdateAsync(accountId, updateRequest);

        // Assert
        await act.Should().ThrowAsync<UpdateFailedException>();

        repoMock.Verify(r => r.GetByIdAsync(accountId), Times.Once);
        repoMock.Verify(
            r => r.UpdateAsync(It.Is<Account>(acc => acc.Id == accountId && acc.Name == updateRequest.Name)),
            Times.Once);
        unitOfWorkMock.Verify(u => u.BeginTransactionAsync(), Times.Once);
        transactionMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        transactionMock.Verify(t => t.DisposeAsync(), Times.Once);
    }

    /// <summary>
    ///     Verifies that UpdateAsync rejects an invalid request before opening a transaction, reading the entity or
    ///     writing to the repository. (EN)<br />
    ///     Xác minh rằng UpdateAsync từ chối yêu cầu không hợp lệ trước khi mở giao dịch, đọc thực thể hoặc ghi vào
    ///     repository. (VI)
    /// </summary>
    [Theory]
    [InlineData("", "Bank", "USD", nameof(AccountUpdateRequest.Name))]
    [InlineData("Wallet", "NotAnAccountType", "USD", nameof(AccountUpdateRequest.Type))]
    [InlineData("Wallet", null, "USD", nameof(AccountUpdateRequest.Type))]
    [InlineData("Wallet", "", "USD", nameof(AccountUpdateRequest.Type))]
    [InlineData("Wallet", "Bank", "", nameof(AccountUpdateRequest.Currency))]
    public async Task UpdateAsync_ShouldThrowValidationExceptionWithoutWriting_WhenRequestIsInvalid(
        string name, string? type, string currency, string invalidProperty)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var updateRequest = new AccountUpdateRequest
        {
            Id = accountId, Name = name, Type = type, Currency = currency, InitialBalance = 100m,
            InitDate = new DateOnly(2026, 5, 1)
        };
        var repoMock = new Mock<IBaseRepository<Account, Guid>>();
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Account, Guid>()).Returns(repoMock.Object);
        var loggerMock = new Mock<ILogger<AccountService>>();
        var service = CreateService(_mapper, unitOfWorkMock.Object, loggerMock.Object);

        // Act
        Func<Task> act = async () => await service.UpdateAsync(accountId, updateRequest);

        // Assert
        (await act.Should().ThrowAsync<FluentValidation.ValidationException>())
            .Which.Errors.Should().OnlyContain(error => error.PropertyName == invalidProperty);
        unitOfWorkMock.Verify(u => u.BeginTransactionAsync(), Times.Never);
        repoMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>()), Times.Never);
        repoMock.Verify(r => r.UpdateAsync(It.IsAny<Account>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    ///     Verifies that UpdateAsync rejects a request without InitialBalance, without InitDate or with the default date
    ///     before opening a transaction, reading or writing. (EN)<br />
    ///     Xác minh rằng UpdateAsync từ chối yêu cầu thiếu InitialBalance, thiếu InitDate hoặc gửi ngày mặc định trước khi
    ///     mở giao dịch, đọc hay ghi. (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(IncompleteUpdates))]
    public async Task UpdateAsync_ShouldThrowValidationExceptionWithoutWriting_WhenBalanceOrInitDateIsMissing(
        decimal? initialBalance, DateOnly? initDate, string invalidProperty)
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var updateRequest = ValidUpdate(accountId, initDate);
        updateRequest.InitialBalance = initialBalance;
        var harness = UpdateHarness(StoredAccount(accountId, new DateOnly(2026, 5, 1)));

        // Act
        Func<Task> act = async () => await harness.Service.UpdateAsync(accountId, updateRequest);

        // Assert
        (await act.Should().ThrowAsync<FluentValidation.ValidationException>())
            .Which.Errors.Should().OnlyContain(error => error.PropertyName == invalidProperty);
        harness.UnitOfWork.Verify(u => u.BeginTransactionAsync(), Times.Never);
        harness.Repository.Verify(r => r.GetByIdAsync(It.IsAny<Guid>()), Times.Never);
        harness.Repository.Verify(r => r.UpdateAsync(It.IsAny<Account>()), Times.Never);
    }

    /// <summary>
    ///     InitialBalance, InitDate and the property each incomplete update must be rejected on. (EN)<br />
    ///     InitialBalance, InitDate và field mà mỗi yêu cầu thiếu dữ liệu phải bị từ chối. (VI)
    /// </summary>
    public static TheoryData<decimal?, DateOnly?, string> IncompleteUpdates => new()
    {
        { null, new DateOnly(2026, 5, 1), nameof(AccountUpdateRequest.InitialBalance) },
        { 100m, null, nameof(AccountUpdateRequest.InitDate) },
        { 100m, default(DateOnly), nameof(AccountUpdateRequest.InitDate) }
    };

    /// <summary>
    ///     Verifies that an InitDate earlier than the stored one is saved together with a negative InitialBalance, while
    ///     CurrentBalance is left as stored. (EN)<br />
    ///     Xác minh rằng InitDate sớm hơn giá trị đang lưu được lưu cùng InitialBalance âm, còn CurrentBalance giữ nguyên.
    ///     (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldStoreInitialBalanceAndInitDate_WhenInitDateIsEarlierThanStored()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var updateRequest = ValidUpdate(accountId, new DateOnly(2026, 4, 30));
        updateRequest.InitialBalance = -250m;
        var stored = StoredAccount(accountId, new DateOnly(2026, 5, 1));
        var harness = UpdateHarness(stored);

        // Act
        var result = await harness.Service.UpdateAsync(accountId, updateRequest);

        // Assert
        stored.InitDate.Should().Be(new DateOnly(2026, 4, 30));
        stored.InitialBalance.Should().Be(-250m);
        stored.CurrentBalance.Should().Be(900m);
        result!.InitDate.Should().Be(new DateOnly(2026, 4, 30));
        result.InitialBalance.Should().Be(-250m);
        harness.Repository.Verify(r => r.UpdateAsync(stored), Times.Once);
        harness.Transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    ///     Verifies that sending back the stored InitDate and InitialBalance renames the account and keeps both values. (EN)
    ///     <br />
    ///     Xác minh rằng gửi lại đúng InitDate và InitialBalance đang lưu thì đổi được tên và giữ nguyên hai giá trị. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldRenameAndKeepValues_WhenStoredInitDateIsSentBack()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var updateRequest = ValidUpdate(accountId, new DateOnly(2026, 5, 1));
        var stored = StoredAccount(accountId, new DateOnly(2026, 5, 1));
        var harness = UpdateHarness(stored);

        // Act
        await harness.Service.UpdateAsync(accountId, updateRequest);

        // Assert
        stored.Name.Should().Be("Renamed account");
        stored.InitDate.Should().Be(new DateOnly(2026, 5, 1));
        stored.InitialBalance.Should().Be(100m);
        harness.Repository.Verify(r => r.UpdateAsync(stored), Times.Once);
        harness.Transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    ///     Verifies that an InitDate later than the stored one, but not after today, is rejected on InitDate and nothing is
    ///     written. (EN)<br />
    ///     Xác minh rằng InitDate muộn hơn giá trị đang lưu nhưng không sau hôm nay bị từ chối theo field InitDate và không
    ///     ghi gì. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldThrowValidationException_WhenInitDateIsLaterThanStored()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var updateRequest = ValidUpdate(accountId, new DateOnly(2026, 5, 2));
        var harness = UpdateHarness(StoredAccount(accountId, new DateOnly(2026, 5, 1)));

        // Act
        Func<Task> act = async () => await harness.Service.UpdateAsync(accountId, updateRequest);

        // Assert
        (await act.Should().ThrowAsync<FluentValidation.ValidationException>())
            .Which.Errors.Should().OnlyContain(error => error.PropertyName == nameof(AccountUpdateRequest.InitDate));
        harness.Repository.Verify(r => r.UpdateAsync(It.IsAny<Account>()), Times.Never);
        harness.Transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    ///     Verifies that an account without a stored InitDate accepts today in UTC+7, which is still tomorrow in UTC. (EN)
    ///     <br />
    ///     Xác minh rằng account chưa lưu InitDate nhận ngày hôm nay theo UTC+7, dù theo UTC đó vẫn là ngày mai. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldAcceptToday_WhenStoredInitDateIsNull()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var stored = StoredAccount(accountId, null);
        var harness = UpdateHarness(stored);

        // Act
        await harness.Service.UpdateAsync(accountId, ValidUpdate(accountId, Today));

        // Assert
        stored.InitDate.Should().Be(Today);
        harness.Repository.Verify(r => r.UpdateAsync(stored), Times.Once);
    }

    /// <summary>
    ///     Verifies that an account without a stored InitDate rejects tomorrow (UTC+7) on InitDate and writes nothing. (EN)
    ///     <br />
    ///     Xác minh rằng account chưa lưu InitDate từ chối ngày mai (UTC+7) theo field InitDate và không ghi gì. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldThrowValidationException_WhenStoredInitDateIsNullAndInitDateIsAfterToday()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var harness = UpdateHarness(StoredAccount(accountId, null));
        var updateRequest = ValidUpdate(accountId, Today.AddDays(1));

        // Act
        Func<Task> act = async () => await harness.Service.UpdateAsync(accountId, updateRequest);

        // Assert
        (await act.Should().ThrowAsync<FluentValidation.ValidationException>())
            .Which.Errors.Should().OnlyContain(error => error.PropertyName == nameof(AccountUpdateRequest.InitDate));
        harness.Repository.Verify(r => r.UpdateAsync(It.IsAny<Account>()), Times.Never);
        harness.Transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    ///     Verifies that UpdateAsync takes the account lock with its five second limit once, inside the transaction and
    ///     before it reads the account. (EN)<br />
    ///     Xác minh rằng UpdateAsync lấy khóa account với giới hạn năm giây đúng một lần, trong transaction và trước khi đọc
    ///     account. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldTakeTheAccountLockInsideTheTransaction_BeforeReadingTheAccount()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var stored = StoredAccount(accountId, new DateOnly(2026, 5, 1));
        var harness = UpdateHarness(stored);
        var calls = new List<string>();
        harness.UnitOfWork.Setup(u => u.BeginTransactionAsync())
            .Callback(() => calls.Add("transaction"))
            .ReturnsAsync(harness.Transaction.Object);
        harness.UnitOfWork.Setup(u => u.AcquireOwnerResourceLockAsync("account", accountId, TimeSpan.FromSeconds(5),
                It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("lock"))
            .Returns(Task.CompletedTask);
        harness.Repository.Setup(r => r.GetByIdAsync(accountId))
            .Callback(() => calls.Add("read"))
            .ReturnsAsync(stored);

        // Act
        await harness.Service.UpdateAsync(accountId, ValidUpdate(accountId, new DateOnly(2026, 5, 1)));

        // Assert
        calls.Should().Equal("transaction", "lock", "read");
    }

    /// <summary>
    ///     Verifies that a full payload keeps Code, No, LastSyncTransactionId, CardNumber and AvailableLimit. (EN)<br />
    ///     Xác minh rằng payload đủ field giữ nguyên Code, No, LastSyncTransactionId, CardNumber và AvailableLimit. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldKeepOptionalFields_WhenTheyAreSentBack()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var stored = StoredAccount(accountId, new DateOnly(2026, 5, 1));
        var lastSync = stored.LastSyncTransactionId;
        var updateRequest = ValidUpdate(accountId, new DateOnly(2026, 5, 1));
        updateRequest.Code = "stored_code";
        updateRequest.No = 2.5;
        updateRequest.LastSyncTransactionId = lastSync;
        updateRequest.CardNumber = "4111";
        updateRequest.AvailableLimit = 700m;
        var harness = UpdateHarness(stored);

        // Act
        await harness.Service.UpdateAsync(accountId, updateRequest);

        // Assert
        stored.Code.Should().Be("stored_code");
        stored.No.Should().Be(2.5);
        stored.LastSyncTransactionId.Should().Be(lastSync);
        stored.CardNumber.Should().Be("4111");
        stored.AvailableLimit.Should().Be(700m);
    }

    /// <summary>
    ///     Verifies that optional fields left null are cleared, as a PUT of the whole account does. (EN)<br />
    ///     Xác minh rằng field tùy chọn để null thì bị xóa, đúng nghĩa PUT cả account. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldClearOptionalFields_WhenTheyAreNotSent()
    {
        // Arrange
        var accountId = Guid.CreateVersion7();
        var stored = StoredAccount(accountId, new DateOnly(2026, 5, 1));
        var harness = UpdateHarness(stored);

        // Act
        await harness.Service.UpdateAsync(accountId, ValidUpdate(accountId, new DateOnly(2026, 5, 1)));

        // Assert
        stored.Code.Should().BeNull();
        stored.No.Should().BeNull();
        stored.LastSyncTransactionId.Should().BeNull();
        stored.CardNumber.Should().BeNull();
        stored.AvailableLimit.Should().BeNull();
    }

    private static AccountUpdateRequest ValidUpdate(Guid accountId, DateOnly? initDate) => new()
    {
        Id = accountId, Name = "Renamed account", Type = nameof(AccountType.Bank), Currency = "VND",
        InitialBalance = 100m, InitDate = initDate
    };

    private static Account StoredAccount(Guid accountId, DateOnly? initDate) => new()
    {
        Id = accountId, Name = "Stored account", Type = AccountType.Bank, Currency = "VND", InitialBalance = 100m,
        CurrentBalance = 900m, InitDate = initDate, Code = "stored_code", No = 2.5,
        LastSyncTransactionId = Guid.CreateVersion7(), CardNumber = "4111", AvailableLimit = 700m
    };

    private (AccountService Service, Mock<IBaseRepository<Account, Guid>> Repository, Mock<IUnitOfWork> UnitOfWork,
        Mock<IDbContextTransaction> Transaction) UpdateHarness(Account stored)
    {
        var repoMock = new Mock<IBaseRepository<Account, Guid>>();
        repoMock.Setup(r => r.GetByIdAsync(stored.Id)).ReturnsAsync(stored);
        repoMock.Setup(r => r.UpdateAsync(It.IsAny<Account>())).ReturnsAsync(1);
        var transactionMock = new Mock<IDbContextTransaction>();
        var unitOfWorkMock = new Mock<IUnitOfWork>();
        unitOfWorkMock.Setup(u => u.Repository<Account, Guid>()).Returns(repoMock.Object);
        unitOfWorkMock.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(transactionMock.Object);
        var service = CreateService(_mapper, unitOfWorkMock.Object, new Mock<ILogger<AccountService>>().Object);
        return (service, repoMock, unitOfWorkMock, transactionMock);
    }

    // ------------------------------------------------------------------ balance lock

    // An account that opens on 2026-01-01 with 100, with a marker transaction stored 2026-03-09 20:00 (business day
    // 2026-03-10) when locked. Every way of reading either of them answers.
    private sealed class LockedAccountHarness
    {
        private static readonly Guid MarkerId = Guid.Parse("80000000-0000-0000-0000-000000000000");

        public LockedAccountHarness(bool locked)
        {
            var id = Guid.CreateVersion7();
            Guid? markerId = locked ? MarkerId : null;
            Account Stored() => new()
            {
                Id = id, Name = "Stored", Type = AccountType.Bank, Currency = "VND", InitialBalance = 100m,
                InitDate = new DateOnly(2026, 1, 1), LastLockedTransactionId = markerId
            };
            var account = Stored();
            SetupReads(Accounts, account, Stored);
            Accounts.Setup(r => r.UpdateAsync(It.IsAny<Account>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
            Accounts.Setup(r => r.DeleteSoftAsync(It.IsAny<object[]>())).ReturnsAsync(1);
            Accounts.Setup(r => r.DeleteSoftAsync(It.IsAny<Account>())).ReturnsAsync(1);

            Transaction Marker() => new()
            {
                Id = MarkerId, AccountId = id, TransactionDate = new DateTime(2026, 3, 9, 20, 0, 0), No = 2,
                IsBalanceLocked = true
            };
            if (locked) SetupReads(Transactions, Marker(), Marker);

            UnitOfWork.Setup(u => u.Repository<Account, Guid>()).Returns(Accounts.Object);
            UnitOfWork.Setup(u => u.Repository<Transaction, Guid>()).Returns(Transactions.Object);
            UnitOfWork.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(Database.Object);
            AccountId = id;
        }

        public Guid AccountId { get; }
        public Mock<IUnitOfWork> UnitOfWork { get; } = new();
        public Mock<IBaseRepository<Account, Guid>> Accounts { get; } = new();
        public Mock<IBaseRepository<Transaction, Guid>> Transactions { get; } = new();
        public Mock<IDbContextTransaction> Database { get; } = new();

        // The request that changes nothing but what the test sets.
        public AccountUpdateRequest Request() => new()
        {
            Id = AccountId, Name = "Stored", Type = nameof(AccountType.Bank), Currency = "VND", InitialBalance = 100m,
            InitDate = new DateOnly(2026, 1, 1)
        };

        public async Task ShouldRefuseBeforeWriting(Func<Task> act)
        {
            var refusal = (await act.Should().ThrowAsync<BalanceLockException>()).Which;
            refusal.Code.Should().Be(CoreFinanceErrorCodes.AccountHasLockedTransactions);
            refusal.Message.Should().Be(string.Format(CoreFinanceMessages.AccountHasLockedTransactionsFormat,
                "2026-03-10"));
            Accounts.Invocations.Should()
                .NotContain(call => !call.Method.Name.StartsWith("Get", StringComparison.Ordinal));
            Database.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
            Database.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        // As with EF, a tracked read returns the same instance and a no-tracking read the stored values.
        private static void SetupReads<TEntity>(Mock<IBaseRepository<TEntity, Guid>> repository, TEntity tracked,
            Func<TEntity> stored) where TEntity : UserOwnedEntity<Guid>
        {
            repository.Setup(r => r.GetByIdAsync(tracked.Id, It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .ReturnsAsync(tracked);
            repository.Setup(r => r.GetByIdAsync(tracked.Id, It.IsAny<CancellationToken>(),
                It.IsAny<Expression<Func<TEntity, object>>[]>())).ReturnsAsync(tracked);
            repository.Setup(r => r.GetByIdNoTrackingAsync(tracked.Id,
                It.IsAny<Expression<Func<TEntity, object>>[]>())).ReturnsAsync(() => stored());
            repository.Setup(r => r.GetQueryableTable(It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .Returns(() => new List<TEntity> { tracked }.BuildMock());
            repository.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .Returns(() => new List<TEntity> { stored() }.BuildMock());
        }
    }

    /// <summary>
    ///     Verifies that UpdateAsync refuses to change InitialBalance or InitDate of an account with locked
    ///     transactions and writes nothing. (EN)<br />
    ///     Xác minh rằng UpdateAsync từ chối đổi InitialBalance hoặc InitDate của account còn giao dịch khóa và không
    ///     ghi gì. (VI)
    /// </summary>
    [Theory]
    [InlineData(101, 2026, 1, 1)]
    [InlineData(100, 2025, 12, 31)]
    public async Task UpdateAsync_ShouldThrowAccountLockedWithoutWriting_WhenTheOpeningOfALockedAccountChanges(
        int initialBalance, int year, int month, int day)
    {
        // Arrange
        var harness = new LockedAccountHarness(locked: true);
        var request = harness.Request();
        request.InitialBalance = initialBalance;
        request.InitDate = new DateOnly(year, month, day);
        var service = CreateService(_mapper, harness.UnitOfWork.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        Func<Task> act = () => service.UpdateAsync(harness.AccountId, request);

        // Assert
        await harness.ShouldRefuseBeforeWriting(act);
    }

    /// <summary>
    ///     Verifies that UpdateAsync renames an account with locked transactions. (EN)<br />
    ///     Xác minh rằng UpdateAsync đổi tên được account còn giao dịch khóa. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldUpdate_WhenALockedAccountIsOnlyRenamed()
    {
        // Arrange
        var harness = new LockedAccountHarness(locked: true);
        var request = harness.Request();
        request.Name = "Renamed";
        var service = CreateService(_mapper, harness.UnitOfWork.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        var result = await service.UpdateAsync(harness.AccountId, request);

        // Assert
        result!.Name.Should().Be("Renamed");
        harness.Accounts.Verify(r => r.UpdateAsync(It.IsAny<Account>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    ///     Verifies that UpdateAsync reports an InitDate moved later as invalid rather than as locked. (EN)<br />
    ///     Xác minh rằng UpdateAsync báo InitDate dời muộn hơn là dữ liệu sai thay vì báo khóa. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldThrowValidation_WhenInitDateMovesLaterOnALockedAccount()
    {
        // Arrange
        var harness = new LockedAccountHarness(locked: true);
        var request = harness.Request();
        request.InitDate = new DateOnly(2026, 1, 2);
        var service = CreateService(_mapper, harness.UnitOfWork.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        Func<Task> act = () => service.UpdateAsync(harness.AccountId, request);

        // Assert
        await act.Should().ThrowAsync<FluentValidation.ValidationException>();
    }

    /// <summary>
    ///     Verifies that UpdateAsync changes the opening of an account without marker without reading any transaction.
    ///     (EN)<br />
    ///     Xác minh rằng UpdateAsync đổi được điểm bắt đầu của account không có mốc mà không đọc giao dịch nào. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldNotQueryAMarker_WhenAccountIsNotLocked()
    {
        // Arrange
        var harness = new LockedAccountHarness(locked: false);
        var request = harness.Request();
        request.InitialBalance = 101m;
        var service = CreateService(_mapper, harness.UnitOfWork.Object, new Mock<ILogger<AccountService>>().Object);

        // Act
        await service.UpdateAsync(harness.AccountId, request);

        // Assert
        harness.Transactions.Invocations.Should().BeEmpty();
        harness.Accounts.Verify(r => r.UpdateAsync(It.IsAny<Account>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ------------------------------------------------------------------ credit limit

    // The largest value of decimal(18,2).
    private const decimal StorageLimit = 9999999999999999.99m;

    // A stored account with 100 as InitialBalance and 700 as AvailableLimit, plus every collaborator of its update.
    // The recalculation marks the service creates are captured, and the calls that matter for their order.
    private sealed class LimitHarness
    {
        public LimitHarness(IMapper mapper, AccountType type, decimal? creditLimit, bool locked = false)
        {
            var id = Guid.CreateVersion7();
            var markerId = Guid.CreateVersion7();
            Account Row() => new()
            {
                Id = id, Name = "Stored", Type = type, Currency = "VND", InitialBalance = 100m,
                InitDate = new DateOnly(2026, 1, 1), CreditLimit = creditLimit, AvailableLimit = 700m,
                LastLockedTransactionId = locked ? markerId : null
            };
            Stored = Row();

            Accounts.Setup(r => r.GetByIdAsync(id)).ReturnsAsync(Stored);
            Accounts.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Account, object>>[]>()))
                .Returns(() => new List<Account> { Row() }.BuildMock());
            Accounts.Setup(r => r.UpdateAsync(It.IsAny<Account>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);

            var transactions = new Mock<IBaseRepository<Transaction, Guid>>();
            transactions.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Transaction, object>>[]>()))
                .Returns(() => new List<Transaction>
                {
                    new()
                    {
                        Id = markerId, AccountId = id, TransactionDate = new DateTime(2026, 3, 9, 20, 0, 0), No = 2,
                        IsBalanceLocked = true
                    }
                }.BuildMock());

            var marks = new Mock<IBaseRepository<AccountBalanceState, Guid>>();
            marks.Setup(r => r.GetQueryableTable(It.IsAny<Expression<Func<AccountBalanceState, object>>[]>()))
                .Returns(() => new List<AccountBalanceState>().BuildMock());
            marks.Setup(r => r.CreateAsync(It.IsAny<AccountBalanceState>(), It.IsAny<CancellationToken>()))
                .Callback<AccountBalanceState, CancellationToken>((mark, _) => Marks.Add(mark))
                .ReturnsAsync(1);

            Balances.Setup(r => r.ClearAvailableLimitsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback(() => Calls.Add("clear"))
                .Returns(Task.CompletedTask);
            Database.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>()))
                .Callback(() => Calls.Add("commit"))
                .Returns(Task.CompletedTask);

            var unitOfWork = new Mock<IUnitOfWork>();
            unitOfWork.Setup(u => u.Repository<Account, Guid>()).Returns(Accounts.Object);
            unitOfWork.Setup(u => u.Repository<Transaction, Guid>()).Returns(transactions.Object);
            unitOfWork.Setup(u => u.Repository<AccountBalanceState, Guid>()).Returns(marks.Object);
            unitOfWork.Setup(u => u.BeginTransactionAsync()).ReturnsAsync(Database.Object);
            unitOfWork.Setup(u => u.AcquireOwnerResourceLockAsync("account", id, It.IsAny<TimeSpan>(),
                    It.IsAny<CancellationToken>()))
                .Callback(() => Calls.Add("lock"))
                .Returns(Task.CompletedTask);

            var timeProvider = new FixedTimeProvider(ClockInstant);
            Service = new AccountService(mapper, unitOfWork.Object, Mock.Of<ILogger<AccountService>>(),
                new CreateAccountRequestValidator(), new UpdateAccountRequestValidator(),
                new TransactionWriteGuard(unitOfWork.Object, timeProvider), new BusinessCalendar(timeProvider),
                Balances.Object);
        }

        public AccountService Service { get; }
        public Account Stored { get; }
        public Mock<IBaseRepository<Account, Guid>> Accounts { get; } = new();
        public Mock<IAccountBalanceRepository> Balances { get; } = new();
        public Mock<IDbContextTransaction> Database { get; } = new();
        public List<AccountBalanceState> Marks { get; } = [];
        public List<string> Calls { get; } = [];

        // The request that changes nothing: it leaves CreditLimit and AvailableLimit out.
        public AccountUpdateRequest Request() => new()
        {
            Id = Stored.Id, Name = "Stored", Type = Stored.Type.ToString(), Currency = "VND", InitialBalance = 100m,
            InitDate = new DateOnly(2026, 1, 1)
        };

        public Task<AccountViewModel?> UpdateAsync(AccountUpdateRequest request) =>
            Service.UpdateAsync(request.Id, request);

        public void ShouldBeMarkedFromTheStart()
        {
            var mark = Marks.Should().ContainSingle().Subject;
            mark.AccountId.Should().Be(Stored.Id);
            mark.RecalculateFrom.Should().BeNull();
            mark.Status.Should().Be(BalanceRecalculationStatus.Pending);
        }

        public void ShouldHaveWrittenNothing()
        {
            Accounts.Verify(r => r.UpdateAsync(It.IsAny<Account>(), It.IsAny<CancellationToken>()), Times.Never);
            Balances.Verify(r => r.ClearAvailableLimitsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
                Times.Never);
            Marks.Should().BeEmpty();
            Database.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
            Database.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        }
    }

    /// <summary>
    ///     Verifies that UpdateAsync keeps the stored CreditLimit of a request without it, and marks nothing. (EN)<br />
    ///     Xác minh rằng UpdateAsync giữ CreditLimit đang lưu khi request không gửi, và không đánh dấu gì. (VI)
    /// </summary>
    [Theory]
    [InlineData(AccountType.CreditCard)]
    [InlineData(AccountType.Wallet)]
    public async Task UpdateAsync_ShouldKeepTheStoredCreditLimit_WhenItIsNotSent(AccountType type)
    {
        // Arrange
        var harness = new LimitHarness(_mapper, type, 1000m);

        // Act
        var result = await harness.UpdateAsync(harness.Request());

        // Assert
        harness.Stored.CreditLimit.Should().Be(1000m);
        result!.CreditLimit.Should().Be(1000m);
        harness.Marks.Should().BeEmpty();
    }

    public static TheoryData<AccountType, decimal?, decimal> ChangedCreditLimits => new()
    {
        { AccountType.CreditCard, 1000m, 2000m },
        { AccountType.CreditCard, 1000m, 0m },
        { AccountType.CreditCard, null, 500m },
        { AccountType.CreditCard, null, 0m },
        { AccountType.Wallet, 1000m, 2000m }
    };

    /// <summary>
    ///     Verifies that UpdateAsync stores a changed CreditLimit, zero included, and marks the account from its first
    ///     transaction. (EN)<br />
    ///     Xác minh rằng UpdateAsync lưu CreditLimit đã đổi, kể cả 0, và đánh dấu account từ giao dịch đầu. (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(ChangedCreditLimits))]
    public async Task UpdateAsync_ShouldStoreAndMark_WhenCreditLimitChanges(AccountType type, decimal? stored,
        decimal sent)
    {
        // Arrange
        var harness = new LimitHarness(_mapper, type, stored);
        var request = harness.Request();
        request.CreditLimit = sent;

        // Act
        await harness.UpdateAsync(request);

        // Assert
        harness.Stored.CreditLimit.Should().Be(sent);
        harness.ShouldBeMarkedFromTheStart();
        harness.Calls.Should().NotContain("clear");
    }

    /// <summary>
    ///     Verifies that UpdateAsync marks nothing when the stored CreditLimit is sent back. (EN)<br />
    ///     Xác minh rằng UpdateAsync không đánh dấu khi gửi lại đúng CreditLimit đang lưu. (VI)
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldNotMark_WhenTheStoredCreditLimitIsSentBack()
    {
        // Arrange
        var harness = new LimitHarness(_mapper, AccountType.CreditCard, 1000m);
        var request = harness.Request();
        request.CreditLimit = 1000.00m;

        // Act
        await harness.UpdateAsync(request);

        // Assert
        harness.Marks.Should().BeEmpty();
    }

    // Stored type, sent type, sent AvailableLimit, expected AvailableLimit of an account that stores 700.
    public static TheoryData<AccountType, AccountType, decimal?, decimal?> AvailableLimitsByType => new()
    {
        { AccountType.CreditCard, AccountType.CreditCard, 999m, 700m },
        { AccountType.CreditCard, AccountType.CreditCard, null, 700m },
        { AccountType.Wallet, AccountType.CreditCard, 999m, null },
        { AccountType.Bank, AccountType.CreditCard, 700m, null },
        { AccountType.CreditCard, AccountType.Wallet, 999m, null },
        { AccountType.CreditCard, AccountType.DebitCard, 700m, null },
        { AccountType.Wallet, AccountType.Wallet, 999m, 999m },
        { AccountType.Wallet, AccountType.Wallet, null, null },
        { AccountType.Wallet, AccountType.Bank, 999m, 999m },
        { AccountType.Bank, AccountType.DebitCard, 999m, 999m }
    };

    /// <summary>
    ///     Verifies the AvailableLimit after UpdateAsync: a card that stays a card keeps the stored one, a change into or
    ///     out of a credit card leaves it empty, and another account takes the sent one. (EN)<br />
    ///     Xác minh AvailableLimit sau UpdateAsync: thẻ vẫn là thẻ thì giữ số đang lưu, đổi sang hoặc khỏi thẻ tín dụng
    ///     thì để trống, account khác nhận số được gửi. (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(AvailableLimitsByType))]
    public async Task UpdateAsync_ShouldSetAvailableLimit_ByTheOldAndNewType(AccountType storedType,
        AccountType sentType, decimal? sent, decimal? expected)
    {
        // Arrange
        var harness = new LimitHarness(_mapper, storedType, 1000m);
        var request = harness.Request();
        request.Type = sentType.ToString();
        request.AvailableLimit = sent;

        // Act
        var result = await harness.UpdateAsync(request);

        // Assert
        harness.Stored.AvailableLimit.Should().Be(expected);
        result!.AvailableLimit.Should().Be(expected);
    }

    /// <summary>
    ///     Verifies that UpdateAsync marks a change into or out of a credit card from the first transaction and clears
    ///     the limits of the transactions, under the lock and before the commit, and does neither for another change.
    ///     (EN)<br />
    ///     Xác minh rằng UpdateAsync đánh dấu từ đầu và để trống hạn mức của giao dịch khi đổi sang hoặc khỏi thẻ tín
    ///     dụng, dưới khóa và trước khi commit, và không làm cả hai khi đổi kiểu khác. (VI)
    /// </summary>
    [Theory]
    [InlineData(AccountType.Wallet, AccountType.CreditCard, true, true)]
    [InlineData(AccountType.CreditCard, AccountType.Wallet, true, true)]
    [InlineData(AccountType.CreditCard, AccountType.DebitCard, true, true)]
    [InlineData(AccountType.CreditCard, AccountType.CreditCard, false, false)]
    [InlineData(AccountType.Wallet, AccountType.Bank, false, false)]
    [InlineData(AccountType.Bank, AccountType.DebitCard, false, false)]
    public async Task UpdateAsync_ShouldMarkAndClear_OnlyWhenTheTypeGoesIntoOrOutOfCard(AccountType storedType,
        AccountType sentType, bool marked, bool cleared)
    {
        // Arrange
        var harness = new LimitHarness(_mapper, storedType, 1000m);
        var request = harness.Request();
        request.Type = sentType.ToString();

        // Act
        await harness.UpdateAsync(request);

        // Assert
        if (marked) harness.ShouldBeMarkedFromTheStart();
        else harness.Marks.Should().BeEmpty();
        harness.Calls.Should().Equal(cleared ? ["lock", "clear", "commit"] : new[] { "lock", "commit" });
        harness.Balances.Verify(r => r.ClearAvailableLimitsAsync(harness.Stored.Id, It.IsAny<CancellationToken>()),
            cleared ? Times.Once() : Times.Never());
    }

    // Stored type, stored CreditLimit, sent type, sent CreditLimit, sent InitialBalance of a locked account.
    public static TheoryData<AccountType, decimal?, AccountType, decimal?, int> RefusedOnALockedAccount => new()
    {
        { AccountType.CreditCard, 1000m, AccountType.CreditCard, 2000m, 100 },
        { AccountType.CreditCard, 1000m, AccountType.CreditCard, 0m, 100 },
        { AccountType.Wallet, 1000m, AccountType.Wallet, 2000m, 100 },
        { AccountType.CreditCard, 1000m, AccountType.Wallet, null, 100 },
        { AccountType.CreditCard, null, AccountType.DebitCard, null, 100 },
        { AccountType.Wallet, null, AccountType.CreditCard, null, 100 },
        // The first entry of CreditLimit does not let another refused change through.
        { AccountType.Wallet, null, AccountType.CreditCard, 500m, 100 },
        { AccountType.CreditCard, null, AccountType.CreditCard, 500m, 101 }
    };

    /// <summary>
    ///     Verifies that UpdateAsync refuses to change a CreditLimit that has a value, or the type into or out of a
    ///     credit card, on an account with locked transactions, and writes nothing. (EN)<br />
    ///     Xác minh rằng UpdateAsync từ chối đổi CreditLimit đang có giá trị, hoặc đổi loại sang hay khỏi thẻ tín dụng,
    ///     trên account còn giao dịch khóa, và không ghi gì. (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedOnALockedAccount))]
    public async Task UpdateAsync_ShouldThrowAccountLockedWithoutWriting_WhenALimitInputOfALockedAccountChanges(
        AccountType storedType, decimal? storedLimit, AccountType sentType, decimal? sentLimit, int initialBalance)
    {
        // Arrange
        var harness = new LimitHarness(_mapper, storedType, storedLimit, locked: true);
        var request = harness.Request();
        request.Type = sentType.ToString();
        request.CreditLimit = sentLimit;
        request.InitialBalance = initialBalance;

        // Act
        Func<Task> act = () => harness.UpdateAsync(request);

        // Assert
        (await act.Should().ThrowAsync<BalanceLockException>()).Which.Code.Should()
            .Be(CoreFinanceErrorCodes.AccountHasLockedTransactions);
        harness.ShouldHaveWrittenNothing();
    }

    /// <summary>
    ///     Verifies that UpdateAsync saves the changes of a locked account that are not inputs of its limit. (EN)<br />
    ///     Xác minh rằng UpdateAsync lưu được các thay đổi của account đang khóa không phải đầu vào của hạn mức. (VI)
    /// </summary>
    [Theory]
    [InlineData(AccountType.CreditCard, AccountType.CreditCard, null)]
    [InlineData(AccountType.CreditCard, AccountType.CreditCard, 1000)]
    [InlineData(AccountType.Wallet, AccountType.Bank, null)]
    public async Task UpdateAsync_ShouldSave_WhenNoLimitInputOfALockedAccountChanges(AccountType storedType,
        AccountType sentType, int? sentLimit)
    {
        // Arrange
        var harness = new LimitHarness(_mapper, storedType, 1000m, locked: true);
        var request = harness.Request();
        request.Name = "Renamed";
        request.Type = sentType.ToString();
        request.CreditLimit = sentLimit;

        // Act
        var result = await harness.UpdateAsync(request);

        // Assert
        result!.Name.Should().Be("Renamed");
        harness.Stored.CreditLimit.Should().Be(1000m);
        harness.Marks.Should().BeEmpty();
        harness.Calls.Should().Equal("lock", "commit");
    }

    /// <summary>
    ///     Verifies that UpdateAsync accepts the first entry of CreditLimit, zero included, on an account with locked
    ///     transactions, and marks it from the first transaction. (EN)<br />
    ///     Xác minh rằng UpdateAsync nhận lần nhập CreditLimit đầu tiên, kể cả 0, trên account còn giao dịch khóa, và
    ///     đánh dấu từ giao dịch đầu. (VI)
    /// </summary>
    [Theory]
    [InlineData(AccountType.CreditCard, 500)]
    [InlineData(AccountType.CreditCard, 0)]
    [InlineData(AccountType.Wallet, 500)]
    public async Task UpdateAsync_ShouldAcceptTheFirstCreditLimit_WhenTheAccountIsLocked(AccountType type, int sent)
    {
        // Arrange
        var harness = new LimitHarness(_mapper, type, null, locked: true);
        var request = harness.Request();
        request.CreditLimit = sent;

        // Act
        await harness.UpdateAsync(request);

        // Assert
        harness.Stored.CreditLimit.Should().Be(sent);
        harness.ShouldBeMarkedFromTheStart();
        harness.Calls.Should().Equal("lock", "commit");
    }

    /// <summary>
    ///     Verifies that UpdateAsync counts the stored CreditLimit of a request without one: a sum with InitialBalance
    ///     above decimal(18,2) is invalid and nothing is written. (EN)<br />
    ///     Xác minh rằng UpdateAsync tính cả CreditLimit đang lưu khi request không gửi: tổng với InitialBalance vượt
    ///     decimal(18,2) là dữ liệu sai và không ghi gì. (VI)
    /// </summary>
    [Theory]
    [InlineData(AccountType.CreditCard)]
    [InlineData(AccountType.Wallet)]
    public async Task UpdateAsync_ShouldThrowValidationWithoutWriting_WhenTheStoredCreditLimitOverflowsTheSum(
        AccountType type)
    {
        // Arrange
        var harness = new LimitHarness(_mapper, type, StorageLimit - 100m);
        var request = harness.Request();
        request.InitialBalance = 100.01m;

        // Act
        Func<Task> act = () => harness.UpdateAsync(request);

        // Assert
        await act.Should().ThrowAsync<FluentValidation.ValidationException>();
        harness.Accounts.Verify(r => r.UpdateAsync(It.IsAny<Account>(), It.IsAny<CancellationToken>()), Times.Never);
        harness.Marks.Should().BeEmpty();
        harness.Database.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    ///     Verifies that UpdateAsync checks the sum on the values it stores: the stored CreditLimit at exactly the limit
    ///     is accepted, and a smaller sent one replaces a stored one that would overflow. (EN)<br />
    ///     Xác minh rằng UpdateAsync kiểm tổng trên giá trị sẽ lưu: CreditLimit đang lưu cộng vừa đúng giới hạn thì được,
    ///     và số nhỏ hơn được gửi thay cho số đang lưu vốn sẽ làm tràn. (VI)
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(50)]
    public async Task UpdateAsync_ShouldCheckTheSumOnTheValuesToBeStored(int? sentLimit)
    {
        // Arrange
        var stored = sentLimit == null ? StorageLimit - 101m : StorageLimit;
        var harness = new LimitHarness(_mapper, AccountType.CreditCard, stored);
        var request = harness.Request();
        request.CreditLimit = sentLimit;
        request.InitialBalance = 101m;

        // Act
        await harness.UpdateAsync(request);

        // Assert
        harness.Stored.InitialBalance.Should().Be(101m);
        harness.Stored.CreditLimit.Should().Be(sentLimit ?? stored);
    }
}
