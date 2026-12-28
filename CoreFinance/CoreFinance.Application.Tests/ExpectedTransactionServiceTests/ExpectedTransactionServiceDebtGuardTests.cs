using System.Linq.Expressions;
using CoreFinance.Application.DTOs.ExpectedTransaction;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Enums;
using CoreFinance.Application.Interfaces;
using CoreFinance.Application.Services;
using CoreFinance.Application.Tests.Helpers;
using CoreFinance.Application.Utilities;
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

namespace CoreFinance.Application.Tests.ExpectedTransactionServiceTests;

/// <summary>
///     Contains test cases for the debt guards of ExpectedTransactionService: periods that belong to a debt reject the
///     period operations, and a debt-linked actual transaction cannot be confirmed. (EN)<br />
///     Chứa các trường hợp kiểm thử cho guard nợ của ExpectedTransactionService: kỳ thuộc khoản nợ từ chối các thao tác
///     kỳ, và giao dịch thực đang gắn nợ không thể được xác nhận. (VI)
/// </summary>
/// <remarks>
///     (EN) The repositories are mocked, so these tests prove service logic only; the HTTP mapping and the database state
///     are proven against PostgreSQL in the integration tests.<br />
///     (VI) Repository được mock nên các test này chỉ chứng minh logic dịch vụ; ánh xạ HTTP và trạng thái database được
///     chứng minh trên PostgreSQL trong integration test.
/// </remarks>
public class ExpectedTransactionServiceDebtGuardTests
{
    /// <summary>
    ///     (EN) The five period operations that return an action result; the sixth, the PUT edit, throws instead.<br />
    ///     (VI) Năm thao tác kỳ trả về kết quả hành động; thao tác thứ sáu, sửa bằng PUT, ném exception.
    /// </summary>
    public enum PeriodOperation
    {
        RecordPayment,
        Confirm,
        Cancel,
        Adjust,
        Delete
    }

    private static readonly DateTime Today = new(2026, 10, 9);
    private static readonly DateTimeOffset ClockInstant = new(2026, 10, 8, 17, 30, 0, TimeSpan.Zero);
    private static readonly Guid OwnerId = Id(900);
    private static readonly Guid AccountId = Id(901);
    private static readonly Guid PeriodId = Id(902);
    private static readonly Guid ActualId = Id(903);
    private static readonly Guid DebtId = Id(904);
    private static readonly Guid LinkId = Id(905);
    private static readonly Guid CreatedActualId = Id(906);

    public static TheoryData<PeriodOperation> Operations
    {
        get
        {
            var data = new TheoryData<PeriodOperation>();
            foreach (var operation in Enum.GetValues<PeriodOperation>()) data.Add(operation);
            return data;
        }
    }

    private static Guid Id(int value) => new(value, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private static ExpectedTransaction Period(Guid? debtId, ExpectedTransactionStatus status = ExpectedTransactionStatus.Pending,
        Guid? actualTransactionId = null) => new()
    {
        Id = PeriodId,
        UserId = OwnerId,
        AccountId = AccountId,
        ExpectedDate = Today,
        ExpectedAmount = 100m,
        Status = status,
        TransactionType = RecurringTransactionType.Expense,
        Description = "Installment",
        Category = "Debt",
        Notes = "Keep the receipt",
        GeneratedAt = Today.AddDays(-10),
        CreatedAt = Today.AddDays(-10),
        UpdatedAt = Today.AddDays(-10),
        IsAdjusted = false,
        ActualTransactionId = actualTransactionId,
        ProcessedAt = actualTransactionId == null ? null : Today,
        DebtId = debtId,
        DebtScheduleVersion = debtId == null ? null : 1,
        DebtInstallmentNo = debtId == null ? null : 1,
        PrincipalAmount = debtId == null ? null : 80m,
        InterestAmount = debtId == null ? null : 20m
    };

    private static Transaction OwnedActual(Guid? debtLinkId = null, Guid? debtId = null) => new()
    {
        Id = ActualId,
        UserId = OwnerId,
        AccountId = AccountId,
        DebtId = debtId,
        DebtLinkId = debtLinkId,
        DebtLinkKind = debtLinkId == null ? null : DebtLinkKind.Payment
    };

    private static Task<ExpectedTransactionActionResult> InvokeAsync(ExpectedTransactionService service,
        PeriodOperation operation) => operation switch
    {
        PeriodOperation.RecordPayment => service.RecordPaymentAsync(PeriodId,
            new RecordPaymentRequest { AccountId = AccountId }),
        PeriodOperation.Confirm => service.ConfirmExpectedTransactionAsync(PeriodId, ActualId),
        PeriodOperation.Cancel => service.CancelExpectedTransactionAsync(PeriodId, "No longer needed"),
        PeriodOperation.Adjust => service.AdjustExpectedTransactionAsync(PeriodId, 150m, "Meter reading"),
        PeriodOperation.Delete => service.DeletePendingAsync(PeriodId),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    /// <summary>
    ///     (EN) Persistence-boundary mocks for service rules, not database isolation, SQL, or rollback proof.<br />
    ///     (VI) Mock biên lưu trữ để kiểm tra quy tắc dịch vụ, không chứng minh cách ly, SQL hay rollback cơ sở dữ liệu.
    /// </summary>
    private sealed class Harness
    {
        public List<ExpectedTransaction> Periods { get; }

        public List<Account> Accounts { get; } =
        [
            new() { Id = AccountId, UserId = OwnerId, Name = "Daily account", CurrentBalance = 5000m, IsActive = true }
        ];

        public List<Transaction> Actuals { get; } = [];
        public Mock<IBaseRepository<ExpectedTransaction, Guid>> PeriodRepository { get; }
        public Mock<ITransactionService> Transactions { get; } = new();
        public Mock<IUnitOfWork> UnitOfWork { get; } = new();
        public Mock<IDbContextTransaction> DbTransaction { get; } = new();
        public ExpectedTransactionService Service { get; }

        public Harness(params ExpectedTransaction[] periods)
        {
            Periods = periods.ToList();
            PeriodRepository = RepositoryMock(Periods);
            var accountRepository = RepositoryMock(Accounts);
            var actualRepository = RepositoryMock(Actuals);
            // Confirm marks the account of the actual transaction.
            var markRepository = RepositoryMock(new List<AccountBalanceState>());
            markRepository.Setup(r => r.CreateAsync(It.IsAny<AccountBalanceState>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(1);

            PeriodRepository.Setup(r => r.UpdateAsync(It.IsAny<ExpectedTransaction>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(1);
            Transactions.Setup(t => t.CreateAsync(It.IsAny<TransactionCreateRequest>()))
                .ReturnsAsync(new TransactionViewModel { Id = CreatedActualId });

            UnitOfWork.Setup(u => u.Repository<ExpectedTransaction, Guid>()).Returns(PeriodRepository.Object);
            UnitOfWork.Setup(u => u.Repository<Account, Guid>()).Returns(accountRepository.Object);
            UnitOfWork.Setup(u => u.Repository<Transaction, Guid>()).Returns(actualRepository.Object);
            UnitOfWork.Setup(u => u.Repository<AccountBalanceState, Guid>()).Returns(markRepository.Object);
            UnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
            UnitOfWork.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(DbTransaction.Object);
            DbTransaction.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            DbTransaction.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            DbTransaction.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);

            Service = new ExpectedTransactionService(TestHelpers.CreateMapper(), UnitOfWork.Object,
                new Mock<ILogger<ExpectedTransactionService>>().Object, Transactions.Object,
                new BusinessCalendar(new FixedTimeProvider(ClockInstant)),
                new ExpectedTransactionCreateRequestValidator(), new ExpectedTransactionUpdateRequestValidator(),
                new ConfirmTransactionRequestValidator(), new CancelTransactionRequestValidator(),
                new AdjustTransactionRequestValidator(), new RecordPaymentRequestValidator(),
                new TransactionWriteGuard(UnitOfWork.Object, TimeProvider.System));
        }

        public void ShouldHaveWrittenNothing()
        {
            PeriodRepository.Verify(r => r.UpdateAsync(It.IsAny<ExpectedTransaction>(), It.IsAny<CancellationToken>()),
                Times.Never);
            UnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
            DbTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
            Transactions.Verify(t => t.CreateAsync(It.IsAny<TransactionCreateRequest>()), Times.Never);
        }

        private static Mock<IBaseRepository<TEntity, Guid>> RepositoryMock<TEntity>(List<TEntity> rows)
            where TEntity : UserOwnedEntity<Guid>
        {
            var repository = new Mock<IBaseRepository<TEntity, Guid>>();
            repository.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .Returns(() => rows.BuildMock());
            repository.Setup(r => r.GetQueryableTable(It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .Returns(() => rows.BuildMock());
            repository.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .ReturnsAsync((Guid id, Expression<Func<TEntity, object>>[] _) =>
                    rows.SingleOrDefault(row => row.Id == id));
            repository.Setup(r => r.GetByIdNoTrackingAsync(It.IsAny<Guid>(),
                    It.IsAny<Expression<Func<TEntity, object>>[]>()))
                .ReturnsAsync((Guid id, Expression<Func<TEntity, object>>[] _) =>
                    rows.SingleOrDefault(row => row.Id == id));
            return repository;
        }
    }

    private static void AssertRejectedByDebtGuard(ExpectedTransactionActionResult result)
    {
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtInstallmentLocked);
        result.Message.Should().Be(CoreFinanceMessages.DebtInstallmentManagedByDebt);
        result.ExpectedTransactionId.Should().Be(PeriodId);
    }

    /// <summary>
    ///     (EN) Record-payment, confirm, cancel, adjust and delete on a Pending debt period return the debt installment
    ///     conflict, write nothing and leave the period untouched, although the same call would succeed on a period
    ///     without a debt.<br />
    ///     (VI) Ghi nhận thanh toán, xác nhận, hủy, điều chỉnh và xóa trên kỳ nợ đang chờ trả về xung đột kỳ nợ, không
    ///     ghi gì và giữ nguyên kỳ, dù cùng lời gọi đó sẽ thành công trên kỳ không có khoản nợ.
    /// </summary>
    [Theory]
    [MemberData(nameof(Operations))]
    public async Task PeriodOperation_ShouldReturnDebtInstallmentConflictWithoutWriting_WhenThePeriodBelongsToADebt(
        PeriodOperation operation)
    {
        // Arrange
        var period = Period(DebtId);
        var harness = new Harness(period);
        harness.Actuals.Add(OwnedActual());

        // Act
        var result = await InvokeAsync(harness.Service, operation);

        // Assert
        AssertRejectedByDebtGuard(result);
        harness.ShouldHaveWrittenNothing();
        period.Should().BeEquivalentTo(Period(DebtId));
    }

    /// <summary>
    ///     (EN) The PUT edit of a Pending debt period throws the state conflict exception with the debt installment
    ///     message, writes nothing and leaves the period untouched.<br />
    ///     (VI) Sửa bằng PUT kỳ nợ đang chờ ném exception xung đột trạng thái với thông báo kỳ nợ, không ghi gì và giữ
    ///     nguyên kỳ.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldThrowConflictWithoutWriting_WhenThePeriodBelongsToADebt()
    {
        // Arrange
        var period = Period(DebtId);
        var harness = new Harness(period);
        var request = new ExpectedTransactionUpdateRequest { Id = PeriodId, Description = "Edited description" };

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(PeriodId, request);

        // Assert
        (await act.Should().ThrowAsync<ExpectedTransactionConflictException>()).Which.Message
            .Should().Be(CoreFinanceMessages.DebtInstallmentManagedByDebt);
        harness.ShouldHaveWrittenNothing();
        period.Should().BeEquivalentTo(Period(DebtId));
    }

    /// <summary>
    ///     (EN) A confirmed debt period that already links an actual transaction still reports the debt installment
    ///     conflict, not the generic state conflict, for each of the five operations.<br />
    ///     (VI) Kỳ nợ đã xác nhận và đã liên kết giao dịch thực vẫn báo xung đột kỳ nợ, không phải xung đột trạng thái
    ///     chung, với từng thao tác trong năm thao tác.
    /// </summary>
    [Theory]
    [MemberData(nameof(Operations))]
    public async Task PeriodOperation_ShouldReturnDebtInstallmentConflict_WhenTheDebtPeriodIsNotPending(
        PeriodOperation operation)
    {
        // Arrange
        var period = Period(DebtId, ExpectedTransactionStatus.Confirmed, ActualId);
        var harness = new Harness(period);
        harness.Actuals.Add(OwnedActual());

        // Act
        var result = await InvokeAsync(harness.Service, operation);

        // Assert
        AssertRejectedByDebtGuard(result);
        harness.ShouldHaveWrittenNothing();
    }

    /// <summary>
    ///     (EN) The PUT edit of a confirmed debt period throws the debt installment message, not the pending-edit message.<br />
    ///     (VI) Sửa bằng PUT kỳ nợ đã xác nhận ném thông báo kỳ nợ, không phải thông báo yêu cầu kỳ đang chờ.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldThrowTheDebtInstallmentConflict_WhenTheDebtPeriodIsNotPending()
    {
        // Arrange
        var harness = new Harness(Period(DebtId, ExpectedTransactionStatus.Confirmed, ActualId));
        var request = new ExpectedTransactionUpdateRequest { Id = PeriodId, Description = "Edited description" };

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(PeriodId, request);

        // Assert
        (await act.Should().ThrowAsync<ExpectedTransactionConflictException>()).Which.Message
            .Should().Be(CoreFinanceMessages.DebtInstallmentManagedByDebt);
    }

    /// <summary>
    ///     (EN) A soft-deleted debt period is still reported as not found by the five operations: the not-found check
    ///     runs before the debt guard.<br />
    ///     (VI) Kỳ nợ đã xóa mềm vẫn được năm thao tác báo là không tìm thấy: kiểm tra không tìm thấy chạy trước guard nợ.
    /// </summary>
    [Theory]
    [MemberData(nameof(Operations))]
    public async Task PeriodOperation_ShouldReturnNotFound_WhenTheDebtPeriodIsSoftDeleted(PeriodOperation operation)
    {
        // Arrange
        var period = Period(DebtId);
        period.IsDeleted = "20261001000000";
        var harness = new Harness(period);
        harness.Actuals.Add(OwnedActual());

        // Act
        var result = await InvokeAsync(harness.Service, operation);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.NotFound);
        result.Code.Should().Be(CoreFinanceErrorCodes.ExpectedTransactionNotFound);
        harness.ShouldHaveWrittenNothing();
    }

    /// <summary>
    ///     (EN) The PUT edit of a soft-deleted debt period throws the not-found exception, not the debt conflict.<br />
    ///     (VI) Sửa bằng PUT kỳ nợ đã xóa mềm ném exception không tìm thấy, không phải xung đột nợ.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldThrowEntityNotFound_WhenTheDebtPeriodIsSoftDeleted()
    {
        // Arrange
        var period = Period(DebtId);
        period.IsDeleted = "20261001000000";
        var harness = new Harness(period);
        var request = new ExpectedTransactionUpdateRequest { Id = PeriodId, Description = "Edited description" };

        // Act
        Func<Task> act = () => harness.Service.UpdateAsync(PeriodId, request);

        // Assert
        await act.Should().ThrowAsync<EntityNotFoundException>();
    }

    /// <summary>
    ///     (EN) The same five operations on a Pending period without a debt are not rejected by the guard: each commits
    ///     one period write and succeeds.<br />
    ///     (VI) Năm thao tác trên kỳ đang chờ không có khoản nợ không bị guard từ chối: mỗi thao tác ghi kỳ đúng một lần
    ///     và thành công.
    /// </summary>
    [Theory]
    [MemberData(nameof(Operations))]
    public async Task PeriodOperation_ShouldSucceed_WhenThePeriodHasNoDebt(PeriodOperation operation)
    {
        // Arrange
        var harness = new Harness(Period(null));
        harness.Actuals.Add(OwnedActual());

        // Act
        var result = await InvokeAsync(harness.Service, operation);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        harness.PeriodRepository.Verify(
            r => r.UpdateAsync(It.IsAny<ExpectedTransaction>(), It.IsAny<CancellationToken>()), Times.Once);
        harness.DbTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    ///     (EN) The PUT edit of a Pending period without a debt is not rejected by the guard and applies the new
    ///     description.<br />
    ///     (VI) Sửa bằng PUT kỳ đang chờ không có khoản nợ không bị guard từ chối và áp dụng mô tả mới.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_ShouldApplyTheEdit_WhenThePeriodHasNoDebt()
    {
        // Arrange
        var harness = new Harness(Period(null));
        var request = new ExpectedTransactionUpdateRequest { Id = PeriodId, Description = "Edited description" };

        // Act
        var result = await harness.Service.UpdateAsync(PeriodId, request);

        // Assert
        result.Should().NotBeNull();
        result!.Description.Should().Be("Edited description");
        harness.PeriodRepository.Verify(
            r => r.UpdateAsync(It.IsAny<ExpectedTransaction>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    ///     (EN) Confirming a period with an owned actual that holds a debt link returns the linked-transaction conflict;
    ///     the period stays Pending and unlinked, the actual is unchanged and nothing is written.<br />
    ///     (VI) Xác nhận kỳ bằng giao dịch thực cùng owner đang giữ liên kết nợ trả về xung đột giao dịch đang gắn nợ; kỳ
    ///     vẫn đang chờ và chưa liên kết, giao dịch thực không đổi và không ghi gì.
    /// </summary>
    [Fact]
    public async Task ConfirmExpectedTransactionAsync_ShouldReturnLinkedTransactionConflict_WhenTheActualHoldsADebtLink()
    {
        // Arrange
        var period = Period(null);
        var actual = OwnedActual(LinkId, DebtId);
        var harness = new Harness(period);
        harness.Actuals.Add(actual);

        // Act
        var result = await harness.Service.ConfirmExpectedTransactionAsync(PeriodId, ActualId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtLinkedTransaction);
        result.Message.Should().Be(CoreFinanceMessages.DebtLinkedTransactionCannotConfirm);
        harness.ShouldHaveWrittenNothing();
        period.Should().BeEquivalentTo(Period(null));
        actual.Should().BeEquivalentTo(OwnedActual(LinkId, DebtId));
    }

    /// <summary>
    ///     (EN) Confirming a period with an owned actual that kept its debt id but holds no link still succeeds: only the
    ///     link locks the transaction.<br />
    ///     (VI) Xác nhận kỳ bằng giao dịch thực cùng owner còn debt id nhưng không giữ liên kết vẫn thành công: chỉ liên
    ///     kết mới khóa giao dịch.
    /// </summary>
    [Fact]
    public async Task ConfirmExpectedTransactionAsync_ShouldSucceed_WhenTheActualHasADebtButNoLink()
    {
        // Arrange
        var period = Period(null);
        var harness = new Harness(period);
        harness.Actuals.Add(OwnedActual(null, DebtId));

        // Act
        var result = await harness.Service.ConfirmExpectedTransactionAsync(PeriodId, ActualId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        period.Status.Should().Be(ExpectedTransactionStatus.Confirmed);
        period.ActualTransactionId.Should().Be(ActualId);
    }
}
