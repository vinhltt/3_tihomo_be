using System.Linq.Expressions;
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
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using MockQueryable;
using Moq;
using Shared.Contracts.Exceptions;

namespace CoreFinance.Application.Tests.TransactionServiceTests;

/// <summary>
///     Contains test cases for the debt link lock guards of TransactionService update and delete. (EN)<br />
///     Chứa các trường hợp kiểm thử cho guard khóa liên kết nợ của cập nhật và xóa trong TransactionService. (VI)
/// </summary>
/// <remarks>
///     (EN) The repository is mocked, so these tests prove service logic only. Owner scoping of the read and the xmin
///     conflict are proven against PostgreSQL in the integration tests.<br />
///     (VI) Repository được mock nên các test này chỉ chứng minh logic dịch vụ. Phạm vi owner của lần đọc và xung đột
///     xmin được chứng minh trên PostgreSQL trong integration test.
/// </remarks>
public class TransactionServiceDebtLockTests
{
    private static readonly Guid TransactionId = Id(1);
    private static readonly Guid OwnerId = Id(2);
    private static readonly Guid OtherOwnerId = Id(3);
    private static readonly Guid AccountId = Id(4);
    private static readonly Guid OtherAccountId = Id(5);
    private static readonly Guid DebtId = Id(6);
    private static readonly Guid LinkId = Id(7);

    // Microsecond precision, not midnight: any rounding or date-only comparison changes the value.
    private static readonly DateTime StoredDate = new DateTime(2026, 11, 2, 9, 30, 15, 123).AddTicks(4560);

    public static TheoryData<DebtLinkKind, bool> LinkShapes => new()
    {
        { DebtLinkKind.Payment, false },
        { DebtLinkKind.Disbursement, false },
        { DebtLinkKind.Payment, true },
        { DebtLinkKind.Disbursement, true }
    };

    public static TheoryData<DebtLinkKind, bool, string> LockMessages => new()
    {
        { DebtLinkKind.Payment, false, CoreFinanceMessages.DebtPaymentTransactionLocked },
        { DebtLinkKind.Disbursement, false, CoreFinanceMessages.DebtDisbursementTransactionLocked },
        { DebtLinkKind.Payment, true, CoreFinanceMessages.DebtTransactionPermanentlyLocked },
        { DebtLinkKind.Disbursement, true, CoreFinanceMessages.DebtTransactionPermanentlyLocked }
    };

    private static Guid Id(int value) => new(value, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    // Only fields that the update request round-trips are set, so a mapped row can be compared field by field.
    private static Transaction Ordinary() => new()
    {
        Id = TransactionId,
        UserId = OwnerId,
        AccountId = AccountId,
        TransactionDate = StoredDate,
        RevenueAmount = 20.25m,
        SpentAmount = 125.50m,
        Balance = 0m,
        Description = "Stored description",
        CategoryType = CategoryType.Expense
    };

    private static Transaction Linked(DebtLinkKind kind = DebtLinkKind.Payment, bool permanent = false)
    {
        var row = Ordinary();
        row.DebtId = DebtId;
        row.DebtLinkId = LinkId;
        row.DebtLinkKind = kind;
        row.DebtLinkPermanent = permanent;
        return row;
    }

    // A transaction released from its debt keeps the debt id but holds no link.
    private static Transaction Released()
    {
        var row = Ordinary();
        row.DebtId = DebtId;
        return row;
    }

    private static TransactionUpdateRequest EditDescription(Transaction stored) => new()
    {
        Id = stored.Id,
        AccountId = stored.AccountId!.Value,
        UserId = stored.UserId,
        TransactionDate = stored.TransactionDate,
        RevenueAmount = stored.RevenueAmount,
        SpentAmount = stored.SpentAmount,
        Balance = stored.Balance,
        CategoryType = stored.CategoryType,
        Description = "Edited description"
    };

    private static void ChangeLockedField(TransactionUpdateRequest request, string field)
    {
        switch (field)
        {
            case nameof(TransactionUpdateRequest.SpentAmount):
                request.SpentAmount += 0.01m;
                break;
            case nameof(TransactionUpdateRequest.RevenueAmount):
                request.RevenueAmount += 0.01m;
                break;
            case nameof(TransactionUpdateRequest.AccountId):
                request.AccountId = OtherAccountId;
                break;
            case nameof(TransactionUpdateRequest.TransactionDate):
                request.TransactionDate = request.TransactionDate.AddTicks(1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(field));
        }
    }

    /// <summary>
    ///     (EN) Persistence-boundary mocks: every owner-scoped read returns the same stored row, and every write call is
    ///     recorded so tests can prove that a rejected operation wrote nothing.<br />
    ///     (VI) Mock biên lưu trữ: mọi lần đọc theo owner đều trả cùng một row đã lưu, và mọi lời gọi ghi đều được ghi
    ///     lại để test chứng minh thao tác bị từ chối không ghi gì.
    /// </summary>
    private sealed class Harness
    {
        public Mock<IBaseRepository<Transaction, Guid>> Repository { get; } = new();
        public Mock<IUnitOfWork> UnitOfWork { get; } = new();
        public Mock<IDbContextTransaction> DbTransaction { get; } = new();
        public Mock<IBaseRepository<Account, Guid>> AccountRepository { get; } = new();
        public List<Transaction> Updated { get; } = [];
        public TransactionService Service { get; }

        public Harness(Transaction? stored)
        {
            var rows = new List<Transaction>();
            if (stored != null) rows.Add(stored);

            Repository.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<Expression<Func<Transaction, object>>[]>()))
                .ReturnsAsync(stored);
            Repository.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>(),
                    It.IsAny<Expression<Func<Transaction, object>>[]>()))
                .ReturnsAsync(stored);
            Repository.Setup(r => r.GetByIdNoTrackingAsync(It.IsAny<Guid>(),
                    It.IsAny<Expression<Func<Transaction, object>>[]>()))
                .ReturnsAsync(stored);
            Repository.Setup(r => r.GetQueryableTable(It.IsAny<Expression<Func<Transaction, object>>[]>()))
                .Returns(() => rows.BuildMock());
            Repository.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Transaction, object>>[]>()))
                .Returns(() => rows.BuildMock());
            Repository.Setup(r => r.UpdateAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()))
                .Callback<Transaction, CancellationToken>((entity, _) => Updated.Add(entity))
                .ReturnsAsync(1);
            Repository.Setup(r => r.DeleteSoftAsync(It.IsAny<object[]>())).ReturnsAsync(1);
            Repository.Setup(r => r.DeleteSoftAsync(It.IsAny<Transaction>())).ReturnsAsync(1);
            Repository.Setup(r => r.DeleteHardAsync(It.IsAny<object[]>())).ReturnsAsync(1);

            var accounts = new List<Account>
            {
                new() { Id = AccountId, UserId = OwnerId }, new() { Id = OtherAccountId, UserId = OwnerId }
            };
            AccountRepository.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Account, object>>[]>()))
                .Returns(() => accounts.BuildMock());
            AccountRepository.Setup(r => r.GetByIdNoTrackingAsync(It.IsAny<Guid>(),
                    It.IsAny<Expression<Func<Account, object>>[]>()))
                .ReturnsAsync((Guid id, Expression<Func<Account, object>>[] _) =>
                    accounts.SingleOrDefault(account => account.Id == id));

            UnitOfWork.Setup(u => u.Repository<Transaction, Guid>()).Returns(Repository.Object);
            UnitOfWork.Setup(u => u.Repository<Account, Guid>()).Returns(AccountRepository.Object);
            UnitOfWork.Setup(u => u.Repository<AccountBalanceState, Guid>()).Returns(TransactionServiceTests.EmptyMarkRepository().Object);
            UnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
            UnitOfWork.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(DbTransaction.Object);
            DbTransaction.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            DbTransaction.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            DbTransaction.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);

            Service = new TransactionService(TestHelpers.CreateMapper(), UnitOfWork.Object,
                new Mock<ILogger<TransactionService>>().Object, new CreateTransactionRequestValidator(),
                new UpdateTransactionRequestValidator(),
                new TransactionWriteGuard(UnitOfWork.Object, TimeProvider.System));
        }

        public List<string> RepositoryWrites() => Repository.Invocations.Select(call => call.Method.Name)
            .Where(name => name.StartsWith("Update", StringComparison.Ordinal) ||
                           name.StartsWith("Delete", StringComparison.Ordinal) ||
                           name.StartsWith("Create", StringComparison.Ordinal))
            .ToList();

        public int DeleteCalls() => Repository.Invocations.Count(call =>
            call.Method.Name.StartsWith("Delete", StringComparison.Ordinal));

        public void ShouldHaveWrittenNothing()
        {
            RepositoryWrites().Should().BeEmpty("a rejected operation must not reach any repository write");
            UnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
            DbTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        }
    }

    /// <summary>
    ///     (EN) Changing exactly one locked field on a linked transaction by the smallest unit (0.01, one tick, another
    ///     account) is rejected, nothing is written and the tracked row keeps every stored value.<br />
    ///     (VI) Đổi đúng một trường khóa của giao dịch đang gắn nợ theo đơn vị nhỏ nhất (0.01, một tick, tài khoản khác)
    ///     bị từ chối, không ghi gì và row đang theo dõi giữ nguyên mọi giá trị đã lưu.
    /// </summary>
    [Theory]
    [InlineData(nameof(TransactionUpdateRequest.SpentAmount))]
    [InlineData(nameof(TransactionUpdateRequest.RevenueAmount))]
    [InlineData(nameof(TransactionUpdateRequest.AccountId))]
    [InlineData(nameof(TransactionUpdateRequest.TransactionDate))]
    public async Task UpdateAsync_ShouldThrowLockedException_WhenALockedFieldChangesOnALinkedTransaction(string field)
    {
        // Arrange
        var stored = Linked();
        var harness = new Harness(stored);
        var request = EditDescription(stored);
        ChangeLockedField(request, field);

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(TransactionId, request);

        // Assert
        await act.Should().ThrowAsync<DebtLinkedTransactionLockedException>();
        harness.ShouldHaveWrittenNothing();
        stored.Should().BeEquivalentTo(Linked(), "the guard must run before the request is mapped onto the tracked row");
    }

    /// <summary>
    ///     (EN) A request that carries any non-null Deleted value (a marker, an empty string) is rejected on a linked
    ///     transaction even when every locked field is unchanged.<br />
    ///     (VI) Request mang giá trị Deleted khác null (một dấu xóa, chuỗi rỗng) bị từ chối với giao dịch đang gắn nợ kể
    ///     cả khi mọi trường khóa không đổi.
    /// </summary>
    [Theory]
    [InlineData("1")]
    [InlineData("")]
    [InlineData("20261123000000")]
    public async Task UpdateAsync_ShouldThrowLockedException_WhenDeletedIsSetOnALinkedTransaction(string deleted)
    {
        // Arrange
        var stored = Linked();
        var harness = new Harness(stored);
        var request = EditDescription(stored);
        request.Deleted = deleted;

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(TransactionId, request);

        // Assert
        await act.Should().ThrowAsync<DebtLinkedTransactionLockedException>();
        harness.ShouldHaveWrittenNothing();
        stored.Should().BeEquivalentTo(Linked());
    }

    /// <summary>
    ///     (EN) With every locked field unchanged, a linked transaction of each kind and permanence accepts a new
    ///     description and keeps its debt link columns and locked values.<br />
    ///     (VI) Khi mọi trường khóa không đổi, giao dịch đang gắn nợ thuộc mọi loại và mức khóa nhận mô tả mới và giữ
    ///     nguyên cột liên kết nợ cùng giá trị khóa.
    /// </summary>
    [Theory]
    [MemberData(nameof(LinkShapes))]
    public async Task UpdateAsync_ShouldUpdateDescriptionAndKeepLockedValues_WhenLockedFieldsAreUnchanged(
        DebtLinkKind kind, bool permanent)
    {
        // Arrange
        var stored = Linked(kind, permanent);
        var harness = new Harness(stored);
        var request = EditDescription(stored);

        // Act
        var result = await harness.Service.UpdateAsync(TransactionId, request);

        // Assert
        var written = harness.Updated.Should().ContainSingle().Subject;
        written.Description.Should().Be("Edited description");
        written.Should().BeEquivalentTo(Linked(kind, permanent),
            options => options.Excluding(row => row.Description).Excluding(row => row.Account));
        result.Should().NotBeNull();
        result!.Description.Should().Be("Edited description");
        harness.DbTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    ///     (EN) A linked transaction updated without a user id keeps its stored owner instead of being mapped to null.<br />
    ///     (VI) Giao dịch đang gắn nợ được cập nhật mà không có user id giữ owner đã lưu thay vì bị map thành null.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldKeepStoredOwner_WhenUserIdIsOmittedOnALinkedTransaction()
    {
        // Arrange
        var stored = Linked();
        var harness = new Harness(stored);
        var request = EditDescription(stored);
        request.UserId = null;

        // Act
        var result = await harness.Service.UpdateAsync(TransactionId, request);

        // Assert
        var written = harness.Updated.Should().ContainSingle().Subject;
        written.UserId.Should().Be(OwnerId);
        written.Description.Should().Be("Edited description");
        result!.UserId.Should().Be(OwnerId);
    }

    /// <summary>
    ///     (EN) An update that names another owner is accepted on a linked and on an ordinary transaction, and the stored
    ///     owner does not change.<br />
    ///     (VI) Lệnh sửa nêu owner khác được chấp nhận với giao dịch gắn nợ lẫn giao dịch thường, và owner đã lưu không đổi.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAsync_ShouldKeepStoredOwner_WhenTheRequestNamesAnotherOwner(bool linked)
    {
        // Arrange
        var stored = linked ? Linked() : Ordinary();
        var harness = new Harness(stored);
        var request = EditDescription(stored);
        request.UserId = OtherOwnerId;

        // Act
        var result = await harness.Service.UpdateAsync(TransactionId, request);

        // Assert
        var written = harness.Updated.Should().ContainSingle().Subject;
        written.UserId.Should().Be(OwnerId);
        written.Description.Should().Be("Edited description");
        result!.UserId.Should().Be(OwnerId);
    }

    /// <summary>
    ///     (EN) Update on a linked transaction reports the message of the link: the payment message, the disbursement
    ///     message, or the permanent message that wins over the kind.<br />
    ///     (VI) Cập nhật giao dịch đang gắn nợ báo thông báo theo liên kết: thông báo thanh toán, thông báo giải ngân,
    ///     hoặc thông báo khóa vĩnh viễn được ưu tiên hơn loại liên kết.
    /// </summary>
    [Theory]
    [MemberData(nameof(LockMessages))]
    public async Task UpdateAsync_ShouldReportTheMessageOfTheLink_WhenALinkedTransactionIsLocked(
        DebtLinkKind kind, bool permanent, string expectedMessage)
    {
        // Arrange
        var stored = Linked(kind, permanent);
        var harness = new Harness(stored);
        var request = EditDescription(stored);
        request.SpentAmount += 0.01m;

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(TransactionId, request);

        // Assert
        (await act.Should().ThrowAsync<DebtLinkedTransactionLockedException>()).Which.Message
            .Should().Be(expectedMessage);
    }

    /// <summary>
    ///     (EN) A transaction without any debt link accepts a change of every field that is locked on a linked one.
    ///     The owner is outside this test because no update changes it.<br />
    ///     (VI) Giao dịch không gắn nợ nhận thay đổi của mọi trường bị khóa ở giao dịch đang gắn nợ. Owner nằm ngoài
    ///     test này vì không thao tác sửa nào đổi owner.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldApplyEveryChange_WhenTransactionIsNotLinked()
    {
        // Arrange
        var stored = Ordinary();
        var harness = new Harness(stored);
        var request = EditDescription(stored);
        request.SpentAmount += 0.01m;
        request.RevenueAmount += 0.01m;
        request.AccountId = OtherAccountId;
        request.TransactionDate = request.TransactionDate.AddTicks(1);
        request.Deleted = "1";

        // Act
        var result = await harness.Service.UpdateAsync(TransactionId, request);

        // Assert
        result.Should().NotBeNull();
        var written = harness.Updated.Should().ContainSingle().Subject;
        written.SpentAmount.Should().Be(125.51m);
        written.RevenueAmount.Should().Be(20.26m);
        written.AccountId.Should().Be(OtherAccountId);
        written.TransactionDate.Should().Be(StoredDate.AddTicks(1));
        written.Description.Should().Be("Edited description");
    }

    /// <summary>
    ///     (EN) A transaction that kept its debt id but holds no link is not locked: the locked fields can change.<br />
    ///     (VI) Giao dịch còn debt id nhưng không giữ liên kết thì không bị khóa: các trường khóa vẫn đổi được.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldApplyEveryChange_WhenTransactionHasADebtButNoLink()
    {
        // Arrange
        var stored = Released();
        var harness = new Harness(stored);
        var request = EditDescription(stored);
        request.SpentAmount += 0.01m;
        request.AccountId = OtherAccountId;

        // Act
        var result = await harness.Service.UpdateAsync(TransactionId, request);

        // Assert
        result.Should().NotBeNull();
        var written = harness.Updated.Should().ContainSingle().Subject;
        written.SpentAmount.Should().Be(125.51m);
        written.AccountId.Should().Be(OtherAccountId);
    }

    /// <summary>
    ///     (EN) A missing row (or one the owner cannot see) still fails with the not-found exception, never with the
    ///     lock exception.<br />
    ///     (VI) Row không tồn tại (hoặc owner không thấy) vẫn lỗi bằng exception không tìm thấy, không bao giờ bằng
    ///     exception khóa.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldThrowEntityNotFound_WhenTheTransactionIsMissing()
    {
        // Arrange
        var harness = new Harness(null);
        var request = EditDescription(Ordinary());

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(TransactionId, request);

        // Assert
        await act.Should().ThrowAsync<EntityNotFoundException>();
        harness.ShouldHaveWrittenNothing();
    }

    /// <summary>
    ///     (EN) Soft delete of a linked transaction of each kind and permanence is rejected with the message of the link
    ///     and no repository write.<br />
    ///     (VI) Xóa mềm giao dịch đang gắn nợ thuộc mọi loại và mức khóa bị từ chối với thông báo theo liên kết và không có
    ///     lần ghi repository nào.
    /// </summary>
    [Theory]
    [MemberData(nameof(LockMessages))]
    public async Task DeleteSoftAsync_ShouldThrowLockedException_WhenTheTransactionIsLinked(
        DebtLinkKind kind, bool permanent, string expectedMessage)
    {
        // Arrange
        var stored = Linked(kind, permanent);
        var harness = new Harness(stored);

        // Act
        Func<Task> act = () => harness.Service.DeleteSoftAsync(TransactionId);

        // Assert
        (await act.Should().ThrowAsync<DebtLinkedTransactionLockedException>()).Which.Message
            .Should().Be(expectedMessage);
        harness.ShouldHaveWrittenNothing();
        stored.IsDeleted.Should().BeNull();
    }

    /// <summary>
    ///     (EN) Soft delete of a transaction without a link, with or without a leftover debt id, still deletes it once.<br />
    ///     (VI) Xóa mềm giao dịch không có liên kết, có hoặc không còn debt id, vẫn xóa đúng một lần.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteSoftAsync_ShouldDeleteOnce_WhenTheTransactionIsNotLinked(bool keepsDebtId)
    {
        // Arrange
        var harness = new Harness(keepsDebtId ? Released() : Ordinary());

        // Act
        var result = await harness.Service.DeleteSoftAsync(TransactionId);

        // Assert
        result.Should().Be(1);
        harness.Repository.Invocations.Count(call =>
                call.Method.Name.StartsWith("DeleteSoft", StringComparison.Ordinal))
            .Should().Be(1);
    }

    /// <summary>
    ///     (EN) Soft delete of an id the owner cannot see fails with the not-found exception and no delete call, so another
    ///     owner's row is never deleted.<br />
    ///     (VI) Xóa mềm id mà owner không thấy lỗi bằng exception không tìm thấy và không gọi xóa, nên row của owner khác
    ///     không bao giờ bị xóa.
    /// </summary>
    [Fact]
    public async Task DeleteSoftAsync_ShouldThrowEntityNotFound_WhenTheTransactionIsMissing()
    {
        // Arrange
        var harness = new Harness(null);

        // Act
        Func<Task> act = () => harness.Service.DeleteSoftAsync(TransactionId);

        // Assert
        await act.Should().ThrowAsync<EntityNotFoundException>();
        harness.DeleteCalls().Should().Be(0);
    }

    /// <summary>
    ///     (EN) Hard delete of a linked transaction of each kind and permanence is rejected with the message of the link
    ///     and no repository write.<br />
    ///     (VI) Xóa cứng giao dịch đang gắn nợ thuộc mọi loại và mức khóa bị từ chối với thông báo theo liên kết và không có
    ///     lần ghi repository nào.
    /// </summary>
    [Theory]
    [MemberData(nameof(LockMessages))]
    public async Task DeleteHardAsync_ShouldThrowLockedException_WhenTheTransactionIsLinked(
        DebtLinkKind kind, bool permanent, string expectedMessage)
    {
        // Arrange
        var harness = new Harness(Linked(kind, permanent));

        // Act
        Func<Task> act = () => harness.Service.DeleteHardAsync(TransactionId);

        // Assert
        (await act.Should().ThrowAsync<DebtLinkedTransactionLockedException>()).Which.Message
            .Should().Be(expectedMessage);
        harness.ShouldHaveWrittenNothing();
    }

    /// <summary>
    ///     (EN) Hard delete of a transaction without a link, with or without a leftover debt id, still deletes it once.<br />
    ///     (VI) Xóa cứng giao dịch không có liên kết, có hoặc không còn debt id, vẫn xóa đúng một lần.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteHardAsync_ShouldDeleteOnce_WhenTheTransactionIsNotLinked(bool keepsDebtId)
    {
        // Arrange
        var harness = new Harness(keepsDebtId ? Released() : Ordinary());

        // Act
        var result = await harness.Service.DeleteHardAsync(TransactionId);

        // Assert
        result.Should().Be(1);
        harness.Repository.Invocations.Count(call =>
                call.Method.Name.StartsWith("DeleteHard", StringComparison.Ordinal))
            .Should().Be(1);
    }

    /// <summary>
    ///     (EN) Hard delete of an id the owner cannot see returns zero and deletes nothing.<br />
    ///     (VI) Xóa cứng id mà owner không thấy trả về không và không xóa gì.
    /// </summary>
    [Fact]
    public async Task DeleteHardAsync_ShouldReturnZeroWithoutDeleting_WhenTheTransactionIsMissing()
    {
        // Arrange
        var harness = new Harness(null);

        // Act
        var result = await harness.Service.DeleteHardAsync(TransactionId);

        // Assert
        result.Should().Be(0);
        harness.DeleteCalls().Should().Be(0);
    }
}
