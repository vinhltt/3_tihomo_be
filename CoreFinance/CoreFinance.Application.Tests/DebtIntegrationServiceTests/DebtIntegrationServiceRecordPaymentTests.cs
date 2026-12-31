using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Enums;
using CoreFinance.Application.Services;
using CoreFinance.Application.Tests.Helpers;
using CoreFinance.Application.Validators;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentAssertions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using MockQueryable;
using Moq;
using Npgsql;
using Shared.EntityFramework.BaseEfModels;

namespace CoreFinance.Application.Tests.DebtIntegrationServiceTests;

/// <summary>
///     (EN) Service-level rules of the debt integration service: the order of the idempotency, 404 and validation
///     steps, the direction taken from the amounts, the guard codes, and the exact rows a decision touches. The
///     repositories are mocks, so uniqueness, owner scoping, rollback and soft-delete filters are proven on PostgreSQL.<br />
///     (VI) Quy tắc tầng service của service tích hợp nợ: thứ tự bước idempotent, 404 và validate, chiều lấy từ số tiền,
///     mã guard và đúng các row mà một quyết định chạm tới. Repository là mock nên tính duy nhất, phạm vi owner, rollback
///     và bộ lọc xóa mềm được chứng minh trên PostgreSQL.
/// </summary>
public sealed class DebtIntegrationServiceRecordPaymentTests
{
    private static readonly Guid DebtId = DebtServiceHarness.DebtId;
    private static readonly Guid OtherDebtId = DebtServiceHarness.OtherDebtId;
    private static readonly Guid PaymentId = DebtServiceHarness.PaymentId;
    private static readonly Guid AccountId = DebtServiceHarness.AccountId;
    private static readonly Guid InstallmentId = DebtServiceHarness.InstallmentId;
    private static readonly Guid ExistingId = DebtServiceHarness.ExistingTransactionId;

    public enum UnknownReference
    {
        InstallmentOfAnotherDebt,
        MissingInstallment,
        MissingAccount,
        MissingTransaction
    }

    public static TheoryData<string, decimal, decimal> WrongDirectionShapes => new()
    {
        { "borrow", 0m, 850m }, { "lend", 850m, 0m }, { "borrow", 500m, 350m }, { "lend", 500m, 350m },
        { "borrow", 0m, 0m }, { "lend", 0m, 0m }
    };

    public static TheoryData<string, ExpectedTransactionStatus, RecurringTransactionType, string> InstallmentGuards => new()
    {
        { "create", ExpectedTransactionStatus.Confirmed, RecurringTransactionType.Expense, CoreFinanceErrorCodes.DebtInstallmentNotPending },
        { "create", ExpectedTransactionStatus.Cancelled, RecurringTransactionType.Expense, CoreFinanceErrorCodes.DebtInstallmentNotPending },
        { "create", ExpectedTransactionStatus.Pending, RecurringTransactionType.Income, CoreFinanceErrorCodes.DebtInstallmentDirectionMismatch },
        { "link", ExpectedTransactionStatus.Confirmed, RecurringTransactionType.Expense, CoreFinanceErrorCodes.DebtInstallmentNotPending },
        { "link", ExpectedTransactionStatus.Pending, RecurringTransactionType.Income, CoreFinanceErrorCodes.DebtInstallmentDirectionMismatch }
    };

    // ------------------------------------------------------------------ record: create

    /// <summary>
    ///     (EN) Mode create writes one transaction on the side of the direction (borrow spends, lend receives) with the
    ///     sum of principal and interest, an empty balance, the debt link columns, and the creation reference.<br />
    ///     (VI) Mode create ghi một giao dịch đúng phía của chiều (đi vay chi, cho vay thu) với tổng gốc và lãi, số dư trống,
    ///     các cột liên kết nợ và tham chiếu tạo.
    /// </summary>
    [Theory]
    [InlineData("borrow", 850, 0, CategoryType.Expense)]
    [InlineData("lend", 0, 850, CategoryType.Income)]
    public async Task RecordPaymentAsync_ShouldCreateTheTransactionOnTheSideOfTheDirection_WhenModeIsCreate(
        string direction, int spent, int revenue, CategoryType category)
    {
        // Arrange
        var harness = new DebtServiceHarness();

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest(direction));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        var created = harness.CreatedTransactions.Should().ContainSingle().Subject;
        created.SpentAmount.Should().Be(spent);
        created.RevenueAmount.Should().Be(revenue);
        created.CategoryType.Should().Be(category);
        created.CategorySummary.Should().Be("Debt");
        created.Balance.Should().BeNull();
        created.AccountId.Should().Be(AccountId);
        created.TransactionDate.Should().Be(new DateTime(2026, 11, 23));
        created.Description.Should().Be("Car loan");
        created.DebtId.Should().Be(DebtId);
        created.DebtLinkId.Should().Be(PaymentId);
        created.DebtLinkKind.Should().Be(DebtLinkKind.Payment);
        created.DebtCreationRef.Should().Be(PaymentId);
        created.DebtLinkPermanent.Should().BeFalse();
        result.Data!.TransactionId.Should().Be(created.Id);
        result.Data.Amount.Should().Be(850m);
        result.Data.PaymentDate.Should().Be("2026-11-23");
    }

    /// <summary>
    ///     (EN) A matching pending installment is confirmed with the created transaction and a processed time.<br />
    ///     (VI) Kỳ đang chờ đúng chiều được xác nhận bằng giao dịch vừa tạo và có thời điểm xử lý.
    /// </summary>
    [Theory]
    [InlineData("borrow", RecurringTransactionType.Expense)]
    [InlineData("lend", RecurringTransactionType.Income)]
    public async Task RecordPaymentAsync_ShouldConfirmTheInstallmentWithTheNewTransaction_WhenTheInstallmentMatchesTheDirection(
        string direction, RecurringTransactionType type)
    {
        // Arrange
        var installment = DebtServiceHarness.Installment(InstallmentId, type: type, debtId: DebtId);
        var harness = new DebtServiceHarness(periods: [installment]);

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId,
            CreateRequest(direction, installmentId: InstallmentId));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        var created = harness.CreatedTransactions.Should().ContainSingle().Subject;
        installment.Status.Should().Be(ExpectedTransactionStatus.Confirmed);
        installment.ActualTransactionId.Should().Be(created.Id);
        installment.ProcessedAt.Should().NotBeNull();
        result.Data!.InstallmentId.Should().Be(InstallmentId);
    }

    // ------------------------------------------------------------------ record: link

    /// <summary>
    ///     (EN) Mode link takes the direction from the amounts only: a spent-only transaction pays a borrowed debt and a
    ///     revenue-only one pays a lent debt, whatever its category type says; nothing new is created.<br />
    ///     (VI) Mode link chỉ lấy chiều từ số tiền: giao dịch chỉ có chi trả khoản đi vay, giao dịch chỉ có thu trả khoản
    ///     cho vay, bất kể loại danh mục ghi gì; không tạo giao dịch mới.
    /// </summary>
    [Theory]
    [InlineData("borrow", 850, 0, CategoryType.Income)]
    [InlineData("lend", 0, 850, CategoryType.Expense)]
    public async Task RecordPaymentAsync_ShouldLinkTheTransactionByItsAmounts_WhenModeIsLink(string direction,
        int spent, int revenue, CategoryType misleadingCategory)
    {
        // Arrange
        var existing = DebtServiceHarness.ExistingTransaction(spent: spent, revenue: revenue);
        existing.CategoryType = misleadingCategory;
        var harness = new DebtServiceHarness(transactions: [existing]);

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, LinkRequest(ExistingId, direction));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        harness.CreatedTransactions.Should().BeEmpty();
        existing.DebtId.Should().Be(DebtId);
        existing.DebtLinkId.Should().Be(PaymentId);
        existing.DebtLinkKind.Should().Be(DebtLinkKind.Payment);
        existing.DebtCreationRef.Should().BeNull("a transaction the user already had is not created by the system");
        result.Data!.TransactionId.Should().Be(ExistingId);
        result.Data.PaymentDate.Should().Be("2026-11-23");
    }

    /// <summary>
    ///     (EN) Linking confirms the matching pending installment with the existing transaction.<br />
    ///     (VI) Liên kết xác nhận kỳ đang chờ phù hợp bằng giao dịch có sẵn.
    /// </summary>
    [Fact]
    public async Task RecordPaymentAsync_ShouldConfirmTheInstallmentWithTheExistingTransaction_WhenModeIsLinkWithAnInstallment()
    {
        // Arrange
        var installment = DebtServiceHarness.Installment(InstallmentId, debtId: DebtId);
        var harness = new DebtServiceHarness(transactions: [DebtServiceHarness.ExistingTransaction()],
            periods: [installment]);

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId,
            LinkRequest(ExistingId, installmentId: InstallmentId));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        installment.Status.Should().Be(ExpectedTransactionStatus.Confirmed);
        installment.ActualTransactionId.Should().Be(ExistingId);
        installment.ProcessedAt.Should().NotBeNull();
    }

    /// <summary>
    ///     (EN) An amount counted in the initial balance links the transaction and leaves every installment untouched.<br />
    ///     (VI) Khoản đã tính trong dư nợ ban đầu liên kết giao dịch và không đụng tới kỳ nào.
    /// </summary>
    [Fact]
    public async Task RecordPaymentAsync_ShouldLinkWithoutTouchingInstallments_WhenModeIsCountedInInitialBalance()
    {
        // Arrange
        var installment = DebtServiceHarness.Installment(InstallmentId, debtId: DebtId);
        var harness = new DebtServiceHarness(transactions: [DebtServiceHarness.ExistingTransaction()],
            periods: [installment]);
        var before = JsonSerializer.Serialize(harness.Periods);

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId,
            LinkRequest(ExistingId, mode: "countedInInitialBalance"));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        harness.Transactions.Single().DebtLinkId.Should().Be(PaymentId);
        JsonSerializer.Serialize(harness.Periods).Should().Be(before);
    }

    /// <summary>
    ///     (EN) A transaction whose spent and revenue sides do not form one side of the direction is rejected with the
    ///     direction code, and nothing is written.<br />
    ///     (VI) Giao dịch có hai phía chi và thu không tạo thành một phía của chiều bị từ chối với mã chiều, và không ghi gì.
    /// </summary>
    [Theory]
    [MemberData(nameof(WrongDirectionShapes))]
    public async Task RecordPaymentAsync_ShouldRejectTheDirection_WhenTheAmountsAreNotOnTheSideOfTheDirection(
        string direction, decimal spent, decimal revenue)
    {
        // Arrange
        var harness = new DebtServiceHarness(transactions:
            [DebtServiceHarness.ExistingTransaction(spent: spent, revenue: revenue)]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, LinkRequest(ExistingId, direction));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.InvalidRequest);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtTransactionDirectionMismatch);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) A transaction on the right side whose amount differs from principal plus interest is rejected with the
    ///     amount code, and nothing is written.<br />
    ///     (VI) Giao dịch đúng phía nhưng số tiền khác gốc cộng lãi bị từ chối với mã số tiền, và không ghi gì.
    /// </summary>
    [Fact]
    public async Task RecordPaymentAsync_ShouldRejectTheAmount_WhenTheTransactionDiffersFromPrincipalPlusInterest()
    {
        // Arrange
        var harness = new DebtServiceHarness(transactions: [DebtServiceHarness.ExistingTransaction(spent: 800m)]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, LinkRequest(ExistingId));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.InvalidRequest);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtTransactionAmountMismatch);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) Currency is compared without case: vnd, VND and Vnd are accepted for both modes.<br />
    ///     (VI) Tiền tệ được so sánh không phân biệt hoa thường: vnd, VND và Vnd đều được chấp nhận ở cả hai mode.
    /// </summary>
    [Theory]
    [InlineData("VND")]
    [InlineData("vnd")]
    [InlineData("Vnd")]
    public async Task RecordPaymentAsync_ShouldAcceptTheAccount_WhenTheCurrencyIsVndInAnyCase(string currency)
    {
        // Arrange
        var created = new DebtServiceHarness();
        created.Accounts.Single(account => account.Id == AccountId).Currency = currency;
        var linked = new DebtServiceHarness(transactions: [DebtServiceHarness.ExistingTransaction()]);
        linked.Accounts.Single(account => account.Id == AccountId).Currency = currency;

        // Act
        var createResult = await created.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest());
        var linkResult = await linked.Integration.RecordPaymentAsync(DebtId, PaymentId, LinkRequest(ExistingId));

        // Assert
        createResult.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        linkResult.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
    }

    /// <summary>
    ///     (EN) An account that is not VND is rejected with the currency code for both modes, and nothing is written.<br />
    ///     (VI) Tài khoản không phải VND bị từ chối với mã tiền tệ ở cả hai mode, và không ghi gì.
    /// </summary>
    [Theory]
    [InlineData("create")]
    [InlineData("link")]
    public async Task RecordPaymentAsync_ShouldRejectTheAccount_WhenItIsNotVnd(string mode)
    {
        // Arrange
        var existing = DebtServiceHarness.ExistingTransaction(accountId: DebtServiceHarness.UsdAccountId);
        var harness = new DebtServiceHarness(transactions: [existing]);
        var before = harness.Snapshot();
        var request = mode == "create"
            ? CreateRequest(accountId: DebtServiceHarness.UsdAccountId)
            : LinkRequest(ExistingId);

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, request);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.InvalidRequest);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtAccountNotVnd);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) A transaction that already holds a debt link, or that a period already points at, is rejected as already
    ///     linked, and nothing is written.<br />
    ///     (VI) Giao dịch đã giữ liên kết nợ, hoặc đã có kỳ trỏ tới, bị từ chối vì đã liên kết, và không ghi gì.
    /// </summary>
    [Theory]
    [InlineData("debt link")]
    [InlineData("period")]
    public async Task RecordPaymentAsync_ShouldRejectAsAlreadyLinked_WhenTheTransactionIsLinkedElsewhere(string heldBy)
    {
        // Arrange
        var existing = DebtServiceHarness.ExistingTransaction();
        List<ExpectedTransaction> periods = [];
        if (heldBy == "debt link")
            DebtServiceHarness.Linked(existing, OtherDebtId, DebtServiceHarness.Id(950), DebtLinkKind.Payment);
        else
            periods.Add(DebtServiceHarness.Installment(DebtServiceHarness.Id(951), actualTransactionId: ExistingId));
        var harness = new DebtServiceHarness(transactions: [existing], periods: periods);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, LinkRequest(ExistingId));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.AlreadyLinked);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) The transaction is checked again under the account lock: an amount, direction, debt link, period, soft
    ///     delete or account that changes while the link takes the lock is answered with its own code, and nothing is
    ///     written. The change replaces the stored row, so what was read before the lock stays as it was.<br />
    ///     (VI) Giao dịch được kiểm lại dưới khóa account: số tiền, chiều, liên kết nợ, kỳ, xóa mềm hoặc account đổi trong
    ///     lúc lấy khóa được trả đúng mã của nó, và không ghi gì. Thay đổi thay hẳn row đang lưu nên dữ liệu đọc trước khóa
    ///     giữ nguyên.
    /// </summary>
    [Theory]
    [InlineData("amount", ExpectedTransactionActionOutcome.InvalidRequest, CoreFinanceErrorCodes.DebtTransactionAmountMismatch)]
    [InlineData("direction", ExpectedTransactionActionOutcome.InvalidRequest, CoreFinanceErrorCodes.DebtTransactionDirectionMismatch)]
    [InlineData("debt link", ExpectedTransactionActionOutcome.Conflict, CoreFinanceErrorCodes.AlreadyLinked)]
    [InlineData("period", ExpectedTransactionActionOutcome.Conflict, CoreFinanceErrorCodes.AlreadyLinked)]
    [InlineData("soft delete", ExpectedTransactionActionOutcome.NotFound, CoreFinanceErrorCodes.ActualTransactionNotFound)]
    [InlineData("account", ExpectedTransactionActionOutcome.Conflict, CoreFinanceErrorCodes.ConcurrencyConflict)]
    public async Task RecordPaymentAsync_ShouldRefuseTheLink_WhenTheTransactionChangesBeforeTheAccountLockIsGranted(
        string change, ExpectedTransactionActionOutcome outcome, string code)
    {
        // Arrange
        var harness = new DebtServiceHarness(transactions: [DebtServiceHarness.ExistingTransaction()]);
        var movedTo = DebtServiceHarness.Id(908);
        harness.Accounts.Add(new Account
        {
            Id = movedTo, UserId = DebtServiceHarness.OwnerId, Name = "Second account", Type = AccountType.Bank,
            Currency = "VND", IsActive = true
        });
        var changed = string.Empty;
        harness.UnitOfWork.Setup(u => u.AcquireOwnerResourceLockAsync("account", AccountId, It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                var stored = DebtServiceHarness.ExistingTransaction(spent: change switch
                {
                    "amount" => 900m,
                    "direction" => 0m,
                    _ => 850m
                }, revenue: change == "direction" ? 850m : 0m, accountId: change == "account" ? movedTo : AccountId);
                if (change == "debt link")
                    DebtServiceHarness.Linked(stored, OtherDebtId, DebtServiceHarness.Id(950), DebtLinkKind.Payment);
                if (change == "period")
                    harness.Periods.Add(DebtServiceHarness.Installment(DebtServiceHarness.Id(951),
                        actualTransactionId: ExistingId));
                harness.Transactions.Clear();
                if (change != "soft delete") harness.Transactions.Add(stored);
                changed = harness.Snapshot();
            })
            .Returns(Task.CompletedTask);

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, LinkRequest(ExistingId));

        // Assert
        result.Outcome.Should().Be(outcome);
        result.Code.Should().Be(code);
        harness.ShouldHaveWrittenNothing(changed);
    }

    // ------------------------------------------------------------------ record: installment guards

    /// <summary>
    ///     (EN) An installment that is no longer pending, or that runs the other way, is rejected with its own code and
    ///     nothing is written, in both modes.<br />
    ///     (VI) Kỳ không còn chờ, hoặc ngược chiều, bị từ chối với mã riêng và không ghi gì, ở cả hai mode.
    /// </summary>
    [Theory]
    [MemberData(nameof(InstallmentGuards))]
    public async Task RecordPaymentAsync_ShouldRejectTheInstallment_WhenItIsNotPendingOrRunsTheOtherWay(string mode,
        ExpectedTransactionStatus status, RecurringTransactionType type, string expectedCode)
    {
        // Arrange
        var installment = DebtServiceHarness.Installment(InstallmentId, status: status, type: type, debtId: DebtId);
        var harness = new DebtServiceHarness(transactions: [DebtServiceHarness.ExistingTransaction()],
            periods: [installment]);
        var before = harness.Snapshot();
        var request = mode == "create"
            ? CreateRequest(installmentId: InstallmentId)
            : LinkRequest(ExistingId, installmentId: InstallmentId);

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, request);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(expectedCode);
        harness.ShouldHaveWrittenNothing(before);
    }

    // ------------------------------------------------------------------ record: order of the steps

    /// <summary>
    ///     (EN) A missing reference answers not found before the body is validated: a request that is also invalid still
    ///     gets the 404 code and writes nothing.<br />
    ///     (VI) Tham chiếu không có trả về not found trước khi validate body: request vừa sai vẫn nhận mã 404 và không ghi gì.
    /// </summary>
    [Theory]
    [InlineData(UnknownReference.InstallmentOfAnotherDebt, CoreFinanceErrorCodes.DebtInstallmentNotFound)]
    [InlineData(UnknownReference.MissingInstallment, CoreFinanceErrorCodes.DebtInstallmentNotFound)]
    [InlineData(UnknownReference.MissingAccount, CoreFinanceErrorCodes.AccountNotFound)]
    [InlineData(UnknownReference.MissingTransaction, CoreFinanceErrorCodes.ActualTransactionNotFound)]
    public async Task RecordPaymentAsync_ShouldReturnNotFoundBeforeValidating_WhenAReferenceDoesNotExist(
        UnknownReference reference, string expectedCode)
    {
        // Arrange
        var foreignInstallment = DebtServiceHarness.Installment(InstallmentId, debtId: OtherDebtId);
        var harness = new DebtServiceHarness(periods: [foreignInstallment]);
        var before = harness.Snapshot();
        var invalidAmount = -1m;
        var request = reference switch
        {
            UnknownReference.InstallmentOfAnotherDebt => CreateRequest(principal: invalidAmount, installmentId: InstallmentId),
            UnknownReference.MissingInstallment => CreateRequest(principal: invalidAmount,
                installmentId: DebtServiceHarness.Id(990)),
            UnknownReference.MissingAccount => CreateRequest(principal: invalidAmount, accountId: DebtServiceHarness.Id(991)),
            _ => LinkRequest(DebtServiceHarness.Id(992), principal: invalidAmount)
        };

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, request);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.NotFound);
        result.Code.Should().Be(expectedCode);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) When every reference exists, an invalid body is a validation exception and nothing is written.<br />
    ///     (VI) Khi mọi tham chiếu đều có, body sai là validation exception và không ghi gì.
    /// </summary>
    [Fact]
    public async Task RecordPaymentAsync_ShouldThrowValidationException_WhenTheBodyBreaksARuleAndEveryReferenceExists()
    {
        // Arrange
        var harness = new DebtServiceHarness();
        var before = harness.Snapshot();

        // Act
        Func<Task> act = () => harness.Integration.RecordPaymentAsync(DebtId, PaymentId,
            CreateRequest(principal: 10.001m));

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) A counted amount that names an installment of the same debt passes the 404 step and is then rejected by the
    ///     validator, with nothing written.<br />
    ///     (VI) Khoản đã tính trong dư nợ ban đầu mà nêu kỳ của cùng khoản qua bước 404 rồi bị validator từ chối, không ghi gì.
    /// </summary>
    [Fact]
    public async Task RecordPaymentAsync_ShouldThrowValidationException_WhenACountedAmountNamesAnInstallment()
    {
        // Arrange
        var harness = new DebtServiceHarness(
            transactions: [DebtServiceHarness.ExistingTransaction()],
            periods: [DebtServiceHarness.Installment(InstallmentId, debtId: DebtId)]);
        var before = harness.Snapshot();

        // Act
        Func<Task> act = () => harness.Integration.RecordPaymentAsync(DebtId, PaymentId,
            LinkRequest(ExistingId, installmentId: InstallmentId, mode: "countedInInitialBalance"));

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) The transaction the service builds goes through the transaction validator before any write: a rejection
    ///     there is an invalid-request outcome or a validation exception, never a written row.<br />
    ///     (VI) Giao dịch service tự dựng đi qua validator giao dịch trước mọi lần ghi: bị từ chối ở đó là kết quả
    ///     invalid-request hoặc validation exception, không bao giờ có row được ghi.
    /// </summary>
    [Fact]
    public async Task RecordPaymentAsync_ShouldWriteNothing_WhenTheBuiltTransactionIsRejectedByItsValidator()
    {
        // Arrange
        var rejecting = new InlineValidator<TransactionCreateRequest>();
        rejecting.RuleFor(request => request.AccountId).Must(_ => false).WithMessage("The transaction is not valid.");
        var installment = DebtServiceHarness.Installment(InstallmentId, debtId: DebtId);
        var harness = new DebtServiceHarness(periods: [installment], transactionValidator: rejecting);
        var before = harness.Snapshot();
        ExpectedTransactionActionOutcome? outcome = null;
        string? code = null;

        // Act
        try
        {
            var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId,
                CreateRequest(installmentId: InstallmentId));
            outcome = result.Outcome;
            code = result.Code;
        }
        catch (ValidationException)
        {
            // The service lets the validator's exception leave; the controller maps it to the same 400.
        }

        // Assert
        if (outcome != null)
        {
            outcome.Should().Be(ExpectedTransactionActionOutcome.InvalidRequest);
            code.Should().Be(CoreFinanceErrorCodes.InvalidRequest);
        }

        harness.ShouldHaveWrittenNothing(before);
    }

    // ------------------------------------------------------------------ record: idempotency

    /// <summary>
    ///     (EN) A payment that already has its transaction answers it before anything else: an invalid body, an unknown
    ///     installment or a status that would now be rejected no longer matter, and nothing new is written.<br />
    ///     (VI) Thanh toán đã có giao dịch trả giao dịch đó trước mọi bước khác: body sai, kỳ không có hay trạng thái mà bây
    ///     giờ sẽ bị từ chối đều không còn ảnh hưởng, và không ghi thêm gì.
    /// </summary>
    [Theory]
    [InlineData("created")]
    [InlineData("linked")]
    public async Task RecordPaymentAsync_ShouldReturnTheExistingTransaction_WhenThePaymentWasAlreadyRecorded(string how)
    {
        // Arrange
        var existing = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(), DebtId, PaymentId,
            DebtLinkKind.Payment, creationRef: how == "created" ? PaymentId : null);
        var harness = new DebtServiceHarness(transactions: [existing]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId,
            CreateRequest(principal: -1m, installmentId: DebtServiceHarness.Id(990)));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        result.Data!.TransactionId.Should().Be(ExistingId);
        result.Data.Amount.Should().Be(850m);
        harness.ShouldHaveChangedNothing(before);
    }

    /// <summary>
    ///     (EN) A transaction found by the payment reference that belongs to another debt answers not found, and nothing is
    ///     written.<br />
    ///     (VI) Giao dịch tìm theo tham chiếu thanh toán mà thuộc khoản khác trả not found và không ghi gì.
    /// </summary>
    [Theory]
    [InlineData("creation reference")]
    [InlineData("link id")]
    public async Task RecordPaymentAsync_ShouldReturnNotFound_WhenTheReferencedTransactionBelongsToAnotherDebt(string foundBy)
    {
        // Arrange
        var existing = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(), OtherDebtId, PaymentId,
            DebtLinkKind.Payment, creationRef: foundBy == "creation reference" ? PaymentId : null);
        var harness = new DebtServiceHarness(transactions: [existing]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest());

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.NotFound);
        harness.ShouldHaveWrittenNothing(before);
    }

    // ------------------------------------------------------------------ release

    /// <summary>
    ///     (EN) Release unlinks the transaction but keeps it and its creation reference, and puts the installment back to
    ///     pending without its transaction or processed time.<br />
    ///     (VI) Release gỡ liên kết nhưng giữ giao dịch và tham chiếu tạo, và đưa kỳ về chờ, không còn giao dịch và thời điểm xử lý.
    /// </summary>
    [Fact]
    public async Task ReleasePaymentAsync_ShouldUnlinkTheTransactionAndReopenTheInstallment_WhenThePaymentIsRecorded()
    {
        // Arrange
        var existing = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(), DebtId, PaymentId,
            DebtLinkKind.Payment, creationRef: PaymentId);
        var installment = DebtServiceHarness.Installment(InstallmentId, status: ExpectedTransactionStatus.Confirmed,
            debtId: DebtId, actualTransactionId: ExistingId);
        var harness = new DebtServiceHarness(transactions: [existing], periods: [installment]);

        // Act
        var result = await harness.Integration.ReleasePaymentAsync(DebtId, PaymentId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        result.Data.Should().BeTrue();
        existing.DebtId.Should().BeNull();
        existing.DebtLinkId.Should().BeNull();
        existing.DebtLinkKind.Should().BeNull();
        existing.DebtCreationRef.Should().Be(PaymentId);
        existing.IsDeleted.Should().BeNull();
        installment.Status.Should().Be(ExpectedTransactionStatus.Pending);
        installment.ActualTransactionId.Should().BeNull();
        installment.ProcessedAt.Should().BeNull();
    }

    /// <summary>
    ///     (EN) Releasing a payment that has no transaction, or whose transaction is already unlinked, succeeds and
    ///     changes nothing.<br />
    ///     (VI) Release thanh toán không có giao dịch, hoặc giao dịch đã gỡ liên kết, thành công và không đổi gì.
    /// </summary>
    [Theory]
    [InlineData("no transaction")]
    [InlineData("already unlinked")]
    public async Task ReleasePaymentAsync_ShouldSucceedWithoutChanges_WhenThereIsNothingLinked(string state)
    {
        // Arrange
        var harness = state == "no transaction"
            ? new DebtServiceHarness()
            : new DebtServiceHarness(transactions:
            [
                DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(), debtId: null, linkId: null,
                    kind: null, creationRef: PaymentId)
            ]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.ReleasePaymentAsync(DebtId, PaymentId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        harness.Snapshot().Should().Be(before);
    }

    /// <summary>
    ///     (EN) A transaction linked to another debt answers not found for the payment and stays linked.<br />
    ///     (VI) Giao dịch đang gắn khoản khác trả not found cho thanh toán và vẫn giữ liên kết.
    /// </summary>
    [Fact]
    public async Task ReleasePaymentAsync_ShouldReturnNotFound_WhenTheTransactionIsLinkedToAnotherDebt()
    {
        // Arrange
        var existing = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(), OtherDebtId, PaymentId,
            DebtLinkKind.Payment);
        var harness = new DebtServiceHarness(transactions: [existing]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.ReleasePaymentAsync(DebtId, PaymentId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.NotFound);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtPaymentNotFound);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) A permanently locked transaction cannot be released: conflict with the lock code, nothing changes.<br />
    ///     (VI) Giao dịch bị khóa vĩnh viễn không release được: conflict với mã khóa, không đổi gì.
    /// </summary>
    [Fact]
    public async Task ReleasePaymentAsync_ShouldReturnConflict_WhenTheLinkIsPermanent()
    {
        // Arrange
        var existing = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(), DebtId, PaymentId,
            DebtLinkKind.Payment, permanent: true);
        var installment = DebtServiceHarness.Installment(InstallmentId, status: ExpectedTransactionStatus.Confirmed,
            debtId: DebtId, actualTransactionId: ExistingId);
        var harness = new DebtServiceHarness(transactions: [existing], periods: [installment]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.ReleasePaymentAsync(DebtId, PaymentId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtLinkedTransactionLocked);
        harness.ShouldHaveWrittenNothing(before);
    }

    // ------------------------------------------------------------------ disbursement

    /// <summary>
    ///     (EN) A created disbursement is the reverse of a payment (borrow receives, lend spends), carries the debt id as
    ///     link id and creation reference, and reports its origin as created.<br />
    ///     (VI) Giải ngân tạo mới ngược với thanh toán (đi vay thu, cho vay chi), mang id khoản làm link id và tham chiếu
    ///     tạo, và báo nguồn gốc là created.
    /// </summary>
    [Theory]
    [InlineData("borrow", 0, 5000, CategoryType.Income)]
    [InlineData("lend", 5000, 0, CategoryType.Expense)]
    public async Task RecordDisbursementAsync_ShouldCreateTheReverseSide_WhenModeIsCreate(string direction, int spent,
        int revenue, CategoryType category)
    {
        // Arrange
        var harness = new DebtServiceHarness();

        // Act
        var result = await harness.Integration.RecordDisbursementAsync(DebtId, new DebtDisbursementRequest
        {
            Mode = "create", Direction = direction, Amount = 5000m, AccountId = AccountId, Date = "2026-11-20",
            DebtName = "Car loan"
        });

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        var created = harness.CreatedTransactions.Should().ContainSingle().Subject;
        created.SpentAmount.Should().Be(spent);
        created.RevenueAmount.Should().Be(revenue);
        created.CategoryType.Should().Be(category);
        created.Balance.Should().BeNull();
        created.DebtId.Should().Be(DebtId);
        created.DebtLinkId.Should().Be(DebtId);
        created.DebtLinkKind.Should().Be(DebtLinkKind.Disbursement);
        created.DebtCreationRef.Should().Be(DebtId);
        result.Data!.Origin.Should().Be("created");
        result.Data.Amount.Should().Be(5000m);
        result.Data.Date.Should().Be("2026-11-20");
    }

    /// <summary>
    ///     (EN) Linking a disbursement needs the reverse side: a borrowed debt takes a revenue-only transaction and
    ///     reports the origin as linked, while a spent-only one is rejected with the direction code.<br />
    ///     (VI) Liên kết giải ngân cần phía ngược lại: khoản đi vay nhận giao dịch chỉ có thu và báo nguồn gốc linked,
    ///     còn giao dịch chỉ có chi bị từ chối với mã chiều.
    /// </summary>
    [Fact]
    public async Task RecordDisbursementAsync_ShouldLinkOnlyTheReverseSide_WhenModeIsLink()
    {
        // Arrange
        var revenueOnly = DebtServiceHarness.ExistingTransaction(spent: 0m, revenue: 5000m);
        var spentOnly = DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(960), spent: 5000m);
        var harness = new DebtServiceHarness(transactions: [revenueOnly, spentOnly]);

        // Act
        var wrong = await harness.Integration.RecordDisbursementAsync(DebtId, LinkDisbursement(spentOnly.Id));
        var right = await harness.Integration.RecordDisbursementAsync(DebtId, LinkDisbursement(revenueOnly.Id));

        // Assert
        wrong.Outcome.Should().Be(ExpectedTransactionActionOutcome.InvalidRequest);
        wrong.Code.Should().Be(CoreFinanceErrorCodes.DebtTransactionDirectionMismatch);
        spentOnly.DebtLinkId.Should().BeNull();
        right.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        right.Data!.Origin.Should().Be("linked");
        revenueOnly.DebtLinkId.Should().Be(DebtId);
        revenueOnly.DebtLinkKind.Should().Be(DebtLinkKind.Disbursement);
        revenueOnly.DebtCreationRef.Should().BeNull();
        harness.CreatedTransactions.Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) A disbursement that already exists answers itself again, even for an invalid body, and writes nothing.<br />
    ///     (VI) Giải ngân đã có trả lại chính nó, kể cả với body sai, và không ghi gì.
    /// </summary>
    [Fact]
    public async Task RecordDisbursementAsync_ShouldReturnTheExistingTransaction_WhenTheDisbursementWasAlreadyRecorded()
    {
        // Arrange
        var existing = DebtServiceHarness.Linked(
            DebtServiceHarness.ExistingTransaction(spent: 0m, revenue: 5000m), DebtId, DebtId,
            DebtLinkKind.Disbursement, creationRef: DebtId);
        var harness = new DebtServiceHarness(transactions: [existing]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.RecordDisbursementAsync(DebtId, new DebtDisbursementRequest
        {
            Mode = "create", Direction = "borrow", Amount = -1m, AccountId = AccountId, Date = "not a date"
        });

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        result.Data!.TransactionId.Should().Be(ExistingId);
        result.Data.Origin.Should().Be("created");
        harness.ShouldHaveChangedNothing(before);
    }

    /// <summary>
    ///     (EN) Reading the disbursement of a debt that has none answers not found; one that exists reports its date,
    ///     account, amount and origin, linked when the system did not create it.<br />
    ///     (VI) Đọc giải ngân của khoản không có trả not found; giải ngân có thì báo ngày, tài khoản, số tiền và nguồn gốc,
    ///     là linked khi hệ thống không tạo ra nó.
    /// </summary>
    [Fact]
    public async Task GetDisbursementAsync_ShouldReportItsOrigin_WhenTheDebtHasADisbursement()
    {
        // Arrange
        var none = new DebtServiceHarness();
        var linked = new DebtServiceHarness(transactions:
        [
            DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(spent: 0m, revenue: 5000m), DebtId, DebtId,
                DebtLinkKind.Disbursement)
        ]);

        // Act
        var missing = await none.Integration.GetDisbursementAsync(DebtId);
        var found = await linked.Integration.GetDisbursementAsync(DebtId);

        // Assert
        missing.Outcome.Should().Be(ExpectedTransactionActionOutcome.NotFound);
        missing.Code.Should().Be(CoreFinanceErrorCodes.DebtDisbursementNotFound);
        found.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        found.Data!.Origin.Should().Be("linked");
        found.Data.TransactionId.Should().Be(ExistingId);
        found.Data.AccountId.Should().Be(AccountId);
        found.Data.Amount.Should().Be(5000m);
        found.Data.Date.Should().Be("2026-11-23");
    }

    // ------------------------------------------------------------------ delete and close

    /// <summary>
    ///     (EN) Deleting a debt cancels its pending installments and only soft deletes the disbursement the system created
    ///     for it; every other transaction of the debt, a payment the system created included, is merely unlinked and
    ///     keeps its creation reference; other debts and ordinary transactions are untouched.<br />
    ///     (VI) Xóa khoản hủy các kỳ chờ và chỉ xóa mềm giải ngân do hệ thống tạo cho chính khoản; mọi giao dịch khác của
    ///     khoản, kể cả thanh toán do hệ thống tạo, chỉ bị gỡ liên kết và giữ tham chiếu tạo; khoản khác và giao dịch thường
    ///     không bị đụng tới.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_ShouldSoftDeleteOnlyTheSystemDisbursementAndUnlinkTheRest_WhenTheDebtHasTransactions()
    {
        // Arrange
        var paymentOne = DebtServiceHarness.Id(970);
        var paymentTwo = DebtServiceHarness.Id(971);
        var systemDisbursement = DebtServiceHarness.Linked(
            DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(980), 0m, 5000m), DebtId, DebtId,
            DebtLinkKind.Disbursement, creationRef: DebtId);
        var systemPayment = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(981)),
            DebtId, paymentOne, DebtLinkKind.Payment, creationRef: paymentOne);
        var ownPayment = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(982)),
            DebtId, paymentTwo, DebtLinkKind.Payment);
        var otherDebtPayment = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(983)),
            OtherDebtId, DebtServiceHarness.Id(972), DebtLinkKind.Payment, creationRef: DebtServiceHarness.Id(972));
        var ordinary = DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(984));
        var pending = DebtServiceHarness.Installment(DebtServiceHarness.Id(990), number: 2, debtId: DebtId);
        var confirmed = DebtServiceHarness.Installment(DebtServiceHarness.Id(991), status: ExpectedTransactionStatus.Confirmed,
            debtId: DebtId, actualTransactionId: systemPayment.Id);
        var otherPending = DebtServiceHarness.Installment(DebtServiceHarness.Id(992), debtId: OtherDebtId);
        var harness = new DebtServiceHarness(
            transactions: [systemDisbursement, systemPayment, ownPayment, otherDebtPayment, ordinary],
            periods: [pending, confirmed, otherPending]);
        var untouched = JsonSerializer.Serialize(new object[] { otherDebtPayment, ordinary, confirmed, otherPending });

        // Act
        var result = await harness.Integration.DeleteAsync(DebtId);
        var again = await harness.Integration.DeleteAsync(DebtId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        again.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        systemDisbursement.IsDeleted.Should().NotBeNullOrEmpty();
        systemDisbursement.DebtLinkId.Should().BeNull();
        new[] { systemPayment, ownPayment }.Should().OnlyContain(transaction =>
            transaction.IsDeleted == null && transaction.DebtId == null && transaction.DebtLinkId == null &&
            transaction.DebtLinkKind == null);
        systemPayment.DebtCreationRef.Should().Be(paymentOne);
        pending.Status.Should().Be(ExpectedTransactionStatus.Cancelled);
        JsonSerializer.Serialize(new object[] { otherDebtPayment, ordinary, confirmed, otherPending })
            .Should().Be(untouched);
    }

    /// <summary>
    ///     (EN) A disbursement the user already had is unlinked and kept, not deleted.<br />
    ///     (VI) Giải ngân mà người dùng đã có sẵn chỉ bị gỡ liên kết và được giữ, không bị xóa.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_ShouldKeepTheTransaction_WhenTheDisbursementWasLinkedNotCreated()
    {
        // Arrange
        var linked = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(spent: 0m, revenue: 5000m), DebtId,
            DebtId, DebtLinkKind.Disbursement);
        var harness = new DebtServiceHarness(transactions: [linked]);

        // Act
        var result = await harness.Integration.DeleteAsync(DebtId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        linked.IsDeleted.Should().BeNull();
        linked.DebtId.Should().BeNull();
        linked.DebtLinkId.Should().BeNull();
        linked.DebtLinkKind.Should().BeNull();
    }

    /// <summary>
    ///     (EN) A debt that still has a permanently locked transaction cannot be deleted: conflict with the lock code and
    ///     no row changes.<br />
    ///     (VI) Khoản còn giao dịch bị khóa vĩnh viễn không xóa được: conflict với mã khóa và không row nào đổi.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_ShouldReturnConflictAndChangeNothing_WhenATransactionIsPermanentlyLocked()
    {
        // Arrange
        var locked = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(), DebtId, PaymentId,
            DebtLinkKind.Payment, permanent: true);
        var disbursement = DebtServiceHarness.Linked(
            DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(980), 0m, 5000m), DebtId, DebtId,
            DebtLinkKind.Disbursement, creationRef: DebtId, permanent: true);
        var pending = DebtServiceHarness.Installment(DebtServiceHarness.Id(990), debtId: DebtId);
        var harness = new DebtServiceHarness(transactions: [locked, disbursement], periods: [pending]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.DeleteAsync(DebtId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtLinkedTransactionLocked);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) Deleting a debt with a permanently locked transaction answers the lock code while another writer holds the
    ///     account: the permanent links are checked before the account lock. Nothing changes.<br />
    ///     (VI) Xóa khoản có giao dịch bị khóa vĩnh viễn trả mã khóa khi bên ghi khác đang giữ account: liên kết vĩnh viễn
    ///     được kiểm trước khóa account. Không gì đổi.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_ShouldReturnTheLockedLinkConflict_WhenALinkIsPermanentAndTheAccountIsBusy()
    {
        // Arrange
        var locked = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(), DebtId, PaymentId,
            DebtLinkKind.Payment, permanent: true);
        var harness = new DebtServiceHarness(transactions: [locked]);
        harness.UnitOfWork.Setup(u => u.AcquireOwnerResourceLockAsync("account", AccountId, It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ResourceLockTimeoutException());
        var before = harness.Snapshot();

        // Act
        var result = await harness.Integration.DeleteAsync(DebtId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtLinkedTransactionLocked);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) Closing locks permanently every linked transaction, the disbursement included, only when a payment
    ///     transaction is still linked, and always cancels the pending installments; closing again changes nothing more.<br />
    ///     (VI) Đóng khoản khóa vĩnh viễn mọi giao dịch đang gắn, gồm cả giải ngân, chỉ khi còn giao dịch thanh toán đang
    ///     gắn, và luôn hủy các kỳ chờ; đóng lần nữa không đổi thêm gì.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloseAsync_ShouldLockEveryLinkedTransaction_OnlyWhenAPaymentTransactionIsStillLinked(
        bool paymentLinked)
    {
        // Arrange
        var disbursement = DebtServiceHarness.Linked(
            DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(980), 0m, 5000m), DebtId, DebtId,
            DebtLinkKind.Disbursement, creationRef: DebtId);
        var payment = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(981)), DebtId,
            PaymentId, DebtLinkKind.Payment);
        var otherDebt = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(982)),
            OtherDebtId, DebtServiceHarness.Id(972), DebtLinkKind.Payment);
        var pending = DebtServiceHarness.Installment(DebtServiceHarness.Id(990), debtId: DebtId);
        List<Transaction> transactions = paymentLinked ? [disbursement, payment, otherDebt] : [disbursement, otherDebt];
        var harness = new DebtServiceHarness(transactions: transactions, periods: [pending]);

        // Act
        var first = await harness.Integration.CloseAsync(DebtId);
        var afterFirst = harness.Snapshot();
        var second = await harness.Integration.CloseAsync(DebtId);

        // Assert
        first.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        second.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        disbursement.DebtLinkPermanent.Should().Be(paymentLinked);
        payment.DebtLinkPermanent.Should().Be(paymentLinked);
        otherDebt.DebtLinkPermanent.Should().BeFalse("another debt is never locked by this close");
        pending.Status.Should().Be(ExpectedTransactionStatus.Cancelled);
        harness.Snapshot().Should().Be(afterFirst);
    }

    // ------------------------------------------------------------------ lock order

    /// <summary>
    ///     (EN) Every write opens its transaction and takes the debt lock before it reads anything.<br />
    ///     (VI) Mọi thao tác ghi mở transaction và lấy khóa khoản trước khi đọc bất cứ thứ gì.
    /// </summary>
    [Fact]
    public async Task EveryWrite_ShouldTakeTheDebtLockInsideTheTransaction_BeforeReadingAnything()
    {
        // Arrange
        var operations = new Dictionary<string, Func<DebtServiceHarness, Task>>
        {
            ["record"] = harness => harness.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest()),
            ["release"] = harness => harness.Integration.ReleasePaymentAsync(DebtId, PaymentId),
            ["disbursement"] = harness => harness.Integration.RecordDisbursementAsync(DebtId, LinkDisbursement(ExistingId)),
            ["delete"] = harness => harness.Integration.DeleteAsync(DebtId),
            ["close"] = harness => harness.Integration.CloseAsync(DebtId)
        };

        foreach (var (name, run) in operations)
        {
            var harness = new DebtServiceHarness(transactions: [DebtServiceHarness.ExistingTransaction(spent: 0m, revenue: 5000m)]);

            // Act
            await run(harness);

            // Assert
            var lockAt = harness.Calls.IndexOf($"lock:debt:{DebtId}");
            lockAt.Should().BeGreaterThan(-1, name);
            harness.Calls.IndexOf("begin").Should().BeLessThan(lockAt, name);
            var firstRead = harness.Calls.IndexOf("read");
            if (firstRead >= 0) lockAt.Should().BeLessThan(firstRead, name);
        }
    }

    // ------------------------------------------------------------------ account lock and InitDate

    /// <summary>
    ///     (EN) Creating a debt transaction, linking an existing one, releasing a payment, deleting the debt's disbursement
    ///     and closing the debt take the debt lock first and then the account lock with a five-second limit, both before
    ///     the save.<br />
    ///     (VI) Tạo giao dịch nợ, liên kết giao dịch có sẵn, hủy thanh toán, xóa giải ngân của khoản và đóng khoản nợ lấy
    ///     khóa khoản trước, rồi khóa account với giới hạn năm giây, cả hai trước khi lưu.
    /// </summary>
    [Theory]
    [InlineData("payment")]
    [InlineData("disbursement")]
    [InlineData("link payment")]
    [InlineData("link disbursement")]
    [InlineData("release")]
    [InlineData("delete")]
    [InlineData("close")]
    public async Task DebtWrite_ShouldLockTheDebtThenTheAccount_WhenItCreatesLinksReleasesDeletesOrCloses(
        string operation)
    {
        // Arrange
        var harness = DebtHarnessFor(operation);

        // Act
        var outcome = await RunAccountWriteAsync(harness, operation);

        // Assert
        outcome.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        var debtLock = harness.Calls.IndexOf($"lock:debt:{DebtId}");
        var accountLock = harness.Calls.IndexOf($"lock:account:{AccountId}");
        debtLock.Should().BeGreaterThan(-1);
        accountLock.Should().BeGreaterThan(debtLock);
        harness.Calls.IndexOf("save").Should().BeGreaterThan(accountLock);
        harness.LockTimeouts.Should().OnlyContain(timeout => timeout == TimeSpan.FromSeconds(5))
            .And.NotBeEmpty();
    }

    /// <summary>
    ///     (EN) A release that is refused, or that finds nothing linked, never locks an account.<br />
    ///     (VI) Hủy thanh toán bị từ chối, hoặc không có gì đang liên kết, không bao giờ khóa account.
    /// </summary>
    [Theory]
    [InlineData("permanent link", ExpectedTransactionActionOutcome.Conflict)]
    [InlineData("another debt", ExpectedTransactionActionOutcome.NotFound)]
    [InlineData("nothing linked", ExpectedTransactionActionOutcome.Success)]
    public async Task ReleasePaymentAsync_ShouldNotLockAnAccount_WhenItIsRefusedOrHasNothingToRelease(string state,
        ExpectedTransactionActionOutcome outcome)
    {
        // Arrange
        var linked = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(),
            state == "another debt" ? OtherDebtId : DebtId, PaymentId, DebtLinkKind.Payment,
            permanent: state == "permanent link");
        var harness = new DebtServiceHarness(transactions: state == "nothing linked" ? [] : [linked]);

        // Act
        var result = await harness.Integration.ReleasePaymentAsync(DebtId, PaymentId);

        // Assert
        result.Outcome.Should().Be(outcome);
        harness.Calls.Should().NotContain(call => call.StartsWith("lock:account:", StringComparison.Ordinal));
    }

    /// <summary>
    ///     (EN) An account lock that is not granted in time answers a concurrency conflict, which the caller treats as
    ///     temporary, and writes nothing.<br />
    ///     (VI) Khóa account không lấy được kịp giờ trả xung đột đồng thời, bên gọi coi là tạm thời, và không ghi gì.
    /// </summary>
    [Theory]
    [InlineData("payment")]
    [InlineData("disbursement")]
    [InlineData("link payment")]
    [InlineData("link disbursement")]
    [InlineData("release")]
    [InlineData("delete")]
    [InlineData("close")]
    public async Task DebtWrite_ShouldReturnConcurrencyConflictAndWriteNothing_WhenTheAccountIsBusy(string operation)
    {
        // Arrange
        var harness = DebtHarnessFor(operation);
        harness.UnitOfWork.Setup(u => u.AcquireOwnerResourceLockAsync("account", AccountId, It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ResourceLockTimeoutException());
        var before = harness.Snapshot();

        // Act
        var outcome = await RunAccountWriteAsync(harness, operation);

        // Assert
        outcome.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        outcome.Code.Should().Be("concurrency_conflict");
        harness.ShouldHaveWrittenNothing(before);
        harness.ShouldHaveRolledBackOnly();
    }

    /// <summary>
    ///     (EN) A debt transaction dated the day before the account's InitDate is refused with its own conflict code and a
    ///     message naming the date, and writes nothing.<br />
    ///     (VI) Giao dịch nợ có ngày liền trước InitDate của account bị từ chối bằng mã xung đột riêng và message nêu ngày,
    ///     và không ghi gì.
    /// </summary>
    [Theory]
    [InlineData("payment", "2026-11-24")]
    [InlineData("disbursement", "2026-11-21")]
    public async Task DebtWrite_ShouldReturnTheInitDateConflictAndWriteNothing_WhenTheDayIsBeforeInitDate(
        string operation, string initDate)
    {
        // Arrange
        var harness = DebtHarnessFor(operation);
        harness.Accounts.Single(account => account.Id == AccountId).InitDate =
            DateOnly.ParseExact(initDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var before = harness.Snapshot();

        // Act
        var outcome = await RunAccountWriteAsync(harness, operation);

        // Assert
        outcome.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        outcome.Code.Should().Be("transaction_before_init_date");
        outcome.Message.Should().Contain(initDate);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) A debt transaction dated on the account's InitDate is accepted.<br />
    ///     (VI) Giao dịch nợ đúng ngày InitDate của account được chấp nhận.
    /// </summary>
    [Theory]
    [InlineData("payment", "2026-11-23")]
    [InlineData("disbursement", "2026-11-20")]
    public async Task DebtWrite_ShouldSucceed_WhenTheDayIsTheInitDate(string operation, string initDate)
    {
        // Arrange
        var harness = DebtHarnessFor(operation);
        harness.Accounts.Single(account => account.Id == AccountId).InitDate =
            DateOnly.ParseExact(initDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        // Act
        var outcome = await RunAccountWriteAsync(harness, operation);

        // Assert
        outcome.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        harness.CreatedTransactions.Should().ContainSingle();
    }

    // Delete starts from the disbursement the system created, a release and close from a linked payment, a link from an
    // unlinked transaction, and the two records that create from an empty ledger.
    private static DebtServiceHarness DebtHarnessFor(string operation) => operation switch
    {
        "delete" => new DebtServiceHarness(transactions:
        [
            DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(spent: 0m, revenue: 5000m), DebtId, DebtId,
                DebtLinkKind.Disbursement, DebtId)
        ]),
        "close" or "release" => new DebtServiceHarness(transactions:
        [
            DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(), DebtId, PaymentId, DebtLinkKind.Payment,
                PaymentId)
        ]),
        "link payment" => new DebtServiceHarness(transactions: [DebtServiceHarness.ExistingTransaction()]),
        "link disbursement" => new DebtServiceHarness(transactions:
            [DebtServiceHarness.ExistingTransaction(spent: 0m, revenue: 5000m)]),
        _ => new DebtServiceHarness()
    };

    private static async Task<(ExpectedTransactionActionOutcome Outcome, string? Code, string? Message)>
        RunAccountWriteAsync(DebtServiceHarness harness, string operation)
    {
        switch (operation)
        {
            case "payment":
                var payment = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest());
                return (payment.Outcome, payment.Code, payment.Message);
            case "disbursement":
                var disbursement = await harness.Integration.RecordDisbursementAsync(DebtId,
                    new DebtDisbursementRequest
                    {
                        Mode = "create", Direction = "borrow", Amount = 5000m, AccountId = AccountId,
                        Date = "2026-11-20", DebtName = "Car loan"
                    });
                return (disbursement.Outcome, disbursement.Code, disbursement.Message);
            case "link payment":
                var linked = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, LinkRequest(ExistingId));
                return (linked.Outcome, linked.Code, linked.Message);
            case "link disbursement":
                var linkedDisbursement = await harness.Integration.RecordDisbursementAsync(DebtId,
                    LinkDisbursement(ExistingId));
                return (linkedDisbursement.Outcome, linkedDisbursement.Code, linkedDisbursement.Message);
            case "release":
                var released = await harness.Integration.ReleasePaymentAsync(DebtId, PaymentId);
                return (released.Outcome, released.Code, released.Message);
            case "delete":
                var deleted = await harness.Integration.DeleteAsync(DebtId);
                return (deleted.Outcome, deleted.Code, deleted.Message);
            case "close":
                var closed = await harness.Integration.CloseAsync(DebtId);
                return (closed.Outcome, closed.Code, closed.Message);
            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }

    // ------------------------------------------------------------------ write failures

    /// <summary>
    ///     (EN) A save that loses a unique-index race on a debt link index answers the row that won instead of an error:
    ///     the losing attempt is rolled back, never committed, and its own row is not the one answered.<br />
    ///     (VI) Lần lưu thua cuộc đua unique index của liên kết nợ trả về row đã thắng thay vì lỗi: lần thử thua bị
    ///     rollback, không bao giờ commit, và row của chính nó không phải là row được trả.
    /// </summary>
    [Theory]
    [InlineData("ux_transactions_user_debt_creation_ref")]
    [InlineData("ux_transactions_user_debt_link")]
    [InlineData("ux_expected_actual_transaction")]
    public async Task RecordPaymentAsync_ShouldAnswerTheRowThatWonTheRace_WhenTheSaveBreaksAUniqueIndexOfTheDebtLink(
        string constraint)
    {
        // Arrange
        var harness = new DebtServiceHarness();
        var winner = DebtServiceHarness.Linked(DebtServiceHarness.ExistingTransaction(DebtServiceHarness.Id(970)), DebtId,
            PaymentId, DebtLinkKind.Payment, creationRef: PaymentId);
        harness.FailSaveWith(UniqueViolation(constraint), winner);

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest());

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        var attempted = harness.CreatedTransactions.Should().ContainSingle().Subject;
        result.Data!.TransactionId.Should().Be(winner.Id).And.NotBe(attempted.Id);
        harness.ShouldHaveRolledBackOnly();
    }

    /// <summary>
    ///     (EN) A unique-index violation with no row standing for this payment is an already-linked conflict, after the
    ///     rollback.<br />
    ///     (VI) Vi phạm unique index mà không có row nào đại diện cho thanh toán này là xung đột đã liên kết, sau rollback.
    /// </summary>
    [Fact]
    public async Task RecordPaymentAsync_ShouldReturnAlreadyLinked_WhenAUniqueIndexIsBrokenAndNoRowStandsForThePayment()
    {
        // Arrange
        var harness = new DebtServiceHarness();
        harness.FailSaveWith(UniqueViolation("ux_expected_actual_transaction"));

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest());

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.AlreadyLinked);
        result.Message.Should().Be(CoreFinanceMessages.DebtTransactionAlreadyLinked);
        harness.ShouldHaveRolledBackOnly();
    }

    /// <summary>
    ///     (EN) Any other save failure, including a unique violation of another index and another database error on a link
    ///     index, is a persistence error after the rollback and is logged as an error, never a 4xx outcome: a 4xx tells
    ///     the caller that nothing was created.<br />
    ///     (VI) Mọi lỗi lưu khác, gồm vi phạm unique của index khác và lỗi database khác trên index liên kết, là lỗi lưu trữ sau
    ///     rollback và được ghi log lỗi, không bao giờ là kết quả 4xx: 4xx báo cho bên gọi rằng chưa tạo gì.
    /// </summary>
    [Theory]
    [InlineData("an unexpected failure")]
    [InlineData("a unique violation of another index")]
    [InlineData("another database error on a link index")]
    public async Task RecordPaymentAsync_ShouldReturnAPersistenceErrorAfterTheRollback_WhenTheSaveFailsForAnyOtherReason(
        string failure)
    {
        // Arrange
        var harness = new DebtServiceHarness();
        Exception exception = failure switch
        {
            "an unexpected failure" => new InvalidOperationException("The save failed."),
            "a unique violation of another index" => UniqueViolation("ux_expected_template_day"),
            _ => new DbUpdateException("The save failed.", new PostgresException("Write rejected", "ERROR", "ERROR",
                PostgresErrorCodes.ForeignKeyViolation, constraintName: "ux_transactions_user_debt_link"))
        };
        harness.FailSaveWith(exception);

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest());

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.PersistenceError);
        result.Code.Should().Be(CoreFinanceErrorCodes.PersistenceError);
        result.Message.Should().Be(CoreFinanceMessages.OperationCouldNotBeSaved);
        harness.ShouldHaveRolledBackOnly();
        harness.ShouldHaveLogged(LogLevel.Error, "Failed debt write", Times.Once());
    }

    /// <summary>
    ///     (EN) A save that finds a row changed by another writer is a concurrency conflict after the rollback.<br />
    ///     (VI) Lần lưu thấy row đã bị bên ghi khác đổi là xung đột đồng thời, sau rollback.
    /// </summary>
    [Fact]
    public async Task RecordPaymentAsync_ShouldReturnAConcurrencyConflictAfterTheRollback_WhenAnotherWriterChangedARow()
    {
        // Arrange
        var harness = new DebtServiceHarness();
        harness.FailSaveWith(new DbUpdateConcurrencyException("The row was changed."));

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest());

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.ConcurrencyConflict);
        result.Message.Should().Be(CoreFinanceMessages.DebtDataChanged);
        harness.ShouldHaveRolledBackOnly();
    }

    /// <summary>
    ///     (EN) A failure while disposing the transaction after a successful commit still answers the committed result, is
    ///     logged as an error, and never rolls back.<br />
    ///     (VI) Lỗi khi dispose transaction sau khi commit thành công vẫn trả kết quả đã commit, được ghi log lỗi, và không
    ///     bao giờ rollback.
    /// </summary>
    [Fact]
    public async Task RecordPaymentAsync_ShouldStillAnswerTheCommittedResult_WhenDisposingTheTransactionFailsAfterTheCommit()
    {
        // Arrange
        var harness = new DebtServiceHarness();
        harness.DbTransaction.Setup(t => t.DisposeAsync())
            .Returns(ValueTask.FromException(new InvalidOperationException("The connection was already closed.")));

        // Act
        var result = await harness.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest());

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        var created = harness.CreatedTransactions.Should().ContainSingle().Subject;
        result.Data!.TransactionId.Should().Be(created.Id);
        harness.DbTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        harness.DbTransaction.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Never);
        harness.ShouldHaveLogged(LogLevel.Error, "Error disposing committed debt write", Times.Once());
    }

    /// <summary>
    ///     (EN) A cancelled request is rolled back with a token that is not cancelled and the cancellation reaches the
    ///     caller; it is neither logged as a failure nor turned into a persistence error.<br />
    ///     (VI) Request bị hủy được rollback bằng token chưa hủy và việc hủy tới được bên gọi; nó không bị ghi log như lỗi
    ///     và không bị biến thành lỗi lưu trữ.
    /// </summary>
    [Fact]
    public async Task RecordPaymentAsync_ShouldRollBackAndPropagateTheCancellation_WhenTheRequestIsCancelledDuringTheSave()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var harness = new DebtServiceHarness();
        harness.FailSaveWith(new OperationCanceledException(cancellation.Token));

        // Act
        Func<Task> act = () => harness.Integration.RecordPaymentAsync(DebtId, PaymentId, CreateRequest(),
            cancellation.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        harness.DbTransaction.Verify(t => t.RollbackAsync(CancellationToken.None), Times.Once);
        harness.DbTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        harness.ShouldHaveLogged(LogLevel.Error, "Failed debt write", Times.Never());
    }

    // ------------------------------------------------------------------ builders

    private static DbUpdateException UniqueViolation(string constraint) => new(
        "The save failed.", new PostgresException("Write rejected", "ERROR", "ERROR",
            PostgresErrorCodes.UniqueViolation, constraintName: constraint));

    private static DebtPaymentRecordRequest CreateRequest(string direction = "borrow", decimal principal = 800m,
        decimal interest = 50m, Guid? installmentId = null, Guid? accountId = null) => new()
    {
        Mode = "create",
        Direction = direction,
        Principal = principal,
        Interest = interest,
        AccountId = accountId ?? AccountId,
        PaymentDate = "2026-11-23",
        InstallmentId = installmentId,
        DebtName = "Car loan"
    };

    private static DebtPaymentRecordRequest LinkRequest(Guid transactionId, string direction = "borrow",
        decimal principal = 800m, decimal interest = 50m, Guid? installmentId = null, string mode = "link") => new()
    {
        Mode = mode,
        Direction = direction,
        Principal = principal,
        Interest = interest,
        TransactionId = transactionId,
        InstallmentId = installmentId
    };

    private static DebtDisbursementRequest LinkDisbursement(Guid transactionId) => new()
    {
        Mode = "link", Direction = "borrow", Amount = 5000m, TransactionId = transactionId
    };
}

/// <summary>
///     (EN) Persistence-boundary mocks shared by the debt integration service tests: list-backed repositories that
///     capture every create, a call log for the order of begin, lock, read and save, and a snapshot of every row. It is
///     not database isolation, SQL, owner scoping or rollback proof.<br />
///     (VI) Mock biên lưu trữ dùng chung cho test service tích hợp nợ: repository dựa trên list ghi lại mọi lần tạo, nhật
///     ký lời gọi cho thứ tự begin, lock, read và save, và ảnh chụp mọi row. Không chứng minh cách ly database, SQL, phạm
///     vi owner hay rollback.
/// </summary>
internal sealed class DebtServiceHarness
{
    private const string DeletedMarker = "20261123000000";

    public static readonly Guid OwnerId = Id(900);
    public static readonly Guid AccountId = Id(901);
    public static readonly Guid UsdAccountId = Id(902);
    public static readonly Guid DebtId = Id(903);
    public static readonly Guid OtherDebtId = Id(904);
    public static readonly Guid PaymentId = Id(905);
    public static readonly Guid ExistingTransactionId = Id(906);
    public static readonly Guid InstallmentId = Id(907);

    public DebtServiceHarness(IEnumerable<Transaction>? transactions = null,
        IEnumerable<ExpectedTransaction>? periods = null, IValidator<TransactionCreateRequest>? transactionValidator = null)
    {
        Transactions = transactions?.ToList() ?? [];
        Periods = periods?.ToList() ?? [];
        Accounts =
        [
            new Account
            {
                Id = AccountId, UserId = OwnerId, Name = "Main account", Type = AccountType.Bank, Currency = "VND",
                IsActive = true
            },
            new Account
            {
                Id = UsdAccountId, UserId = OwnerId, Name = "Dollar account", Type = AccountType.Bank, Currency = "USD",
                IsActive = true
            }
        ];
        var transactionRepository = RepositoryMock(Transactions, CreatedTransactions);
        var periodRepository = RepositoryMock(Periods, CreatedPeriods);
        var accountRepository = RepositoryMock(Accounts, []);
        var markRepository = RepositoryMock(Marks, []);

        UnitOfWork.Setup(u => u.Repository<Transaction, Guid>()).Returns(transactionRepository.Object);
        UnitOfWork.Setup(u => u.Repository<ExpectedTransaction, Guid>()).Returns(periodRepository.Object);
        UnitOfWork.Setup(u => u.Repository<Account, Guid>()).Returns(accountRepository.Object);
        UnitOfWork.Setup(u => u.Repository<AccountBalanceState, Guid>()).Returns(markRepository.Object);
        UnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => Calls.Add("save")).ReturnsAsync(1);
        var transactionIsOpen = false;
        UnitOfWork.SetupGet(u => u.HasActiveTransaction).Returns(() => transactionIsOpen);
        UnitOfWork.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                transactionIsOpen = true;
                Calls.Add("begin");
            }).ReturnsAsync(DbTransaction.Object);
        UnitOfWork.Setup(u => u.AcquireOwnerResourceLockAsync(It.IsAny<string>(), It.IsAny<Guid>(),
                It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, TimeSpan, CancellationToken>((resource, id, timeout, _) =>
            {
                Calls.Add($"lock:{resource}:{id}");
                LockTimeouts.Add(timeout);
            })
            .Returns(Task.CompletedTask);
        UnitOfWork.Setup(u => u.AcquireOwnerResourceLockAsync(It.IsAny<string>(), It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, Guid, CancellationToken>((resource, id, _) => Calls.Add($"lock:{resource}:{id}"))
            .Returns(Task.CompletedTask);
        DbTransaction.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        DbTransaction.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        DbTransaction.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);

        Integration = new DebtIntegrationService(UnitOfWork.Object, new DebtPaymentRecordRequestValidator(),
            new DebtDisbursementRequestValidator(), transactionValidator ?? new CreateTransactionRequestValidator(),
            TestHelpers.CreateMapper(), IntegrationLogger.Object,
            new TransactionWriteGuard(UnitOfWork.Object, TimeProvider.System));
        Schedules = new DebtInstallmentService(UnitOfWork.Object, new DebtScheduleRequestValidator(),
            new DebtInstallmentAdjustRequestValidator(), new DebtLabelsRequestValidator(),
            new Mock<ILogger<DebtInstallmentService>>().Object);
    }

    public List<Transaction> Transactions { get; }
    public List<ExpectedTransaction> Periods { get; }
    public List<Account> Accounts { get; }
    public List<AccountBalanceState> Marks { get; } = [];
    public List<Transaction> CreatedTransactions { get; } = [];
    public List<ExpectedTransaction> CreatedPeriods { get; } = [];
    public List<string> Calls { get; } = [];
    public List<TimeSpan> LockTimeouts { get; } = [];
    public Mock<IUnitOfWork> UnitOfWork { get; } = new();
    public Mock<IDbContextTransaction> DbTransaction { get; } = new();
    public Mock<ILogger<DebtIntegrationService>> IntegrationLogger { get; } = new();
    public DebtIntegrationService Integration { get; }
    public DebtInstallmentService Schedules { get; }

    public static Guid Id(int value) => new(value, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    public static Transaction ExistingTransaction(Guid? id = null, decimal spent = 850m, decimal revenue = 0m,
        Guid? accountId = null) => new()
    {
        Id = id ?? ExistingTransactionId,
        UserId = OwnerId,
        AccountId = accountId ?? AccountId,
        TransactionDate = new DateTime(2026, 11, 23, 9, 30, 0),
        SpentAmount = spent,
        RevenueAmount = revenue,
        Balance = 0m,
        CategoryType = spent > 0 ? CategoryType.Expense : CategoryType.Income,
        Description = "Existing transaction",
        CreatedAt = new DateTime(2026, 1, 1),
        UpdatedAt = new DateTime(2026, 1, 1)
    };

    public static Transaction Linked(Transaction transaction, Guid? debtId, Guid? linkId, DebtLinkKind? kind,
        Guid? creationRef = null, bool permanent = false)
    {
        transaction.DebtId = debtId;
        transaction.DebtLinkId = linkId;
        transaction.DebtLinkKind = kind;
        transaction.DebtCreationRef = creationRef;
        transaction.DebtLinkPermanent = permanent;
        return transaction;
    }

    public static ExpectedTransaction Installment(Guid id, int version = 1, int number = 1,
        ExpectedTransactionStatus status = ExpectedTransactionStatus.Pending,
        RecurringTransactionType type = RecurringTransactionType.Expense, Guid? debtId = null, decimal principal = 800m,
        decimal interest = 50m, Guid? actualTransactionId = null) => new()
    {
        Id = id,
        UserId = OwnerId,
        ExpectedDate = new DateTime(2026, 11, 30).AddMonths(number),
        ExpectedAmount = principal + interest,
        TransactionType = type,
        Status = status,
        Category = "Debt",
        Description = "Installment",
        GeneratedAt = new DateTime(2026, 11, 1),
        CreatedAt = new DateTime(2026, 11, 1),
        UpdatedAt = new DateTime(2026, 11, 1),
        ActualTransactionId = actualTransactionId,
        ProcessedAt = status == ExpectedTransactionStatus.Pending ? null : new DateTime(2026, 11, 2),
        DebtId = debtId,
        DebtScheduleVersion = debtId == null ? null : version,
        DebtInstallmentNo = debtId == null ? null : number,
        PrincipalAmount = debtId == null ? null : principal,
        InterestAmount = debtId == null ? null : interest,
        OriginalPrincipalAmount = debtId == null ? null : principal,
        OriginalInterestAmount = debtId == null ? null : interest,
        DebtName = debtId == null ? null : "Car loan",
        DebtCounterparty = debtId == null ? null : "Bank A"
    };

    public string Snapshot() => JsonSerializer.Serialize(new object[] { Transactions, Periods, Accounts, Marks });

    /// <summary>
    ///     (EN) A rejected call: no row changed or created, nothing saved and nothing committed.<br />
    ///     (VI) Lời gọi bị từ chối: không row nào đổi hay được tạo, không lưu và không commit.
    /// </summary>
    public void ShouldHaveWrittenNothing(string before)
    {
        ShouldHaveChangedNothing(before);
        UnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        DbTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    ///     (EN) A repeated successful call: no row changed or created; whether it commits an empty transaction is free.<br />
    ///     (VI) Lời gọi lặp thành công: không row nào đổi hay được tạo; có commit transaction rỗng hay không là tùy.
    /// </summary>
    public void ShouldHaveChangedNothing(string before)
    {
        Snapshot().Should().Be(before, "the call must change no row");
        CreatedTransactions.Should().BeEmpty();
        CreatedPeriods.Should().BeEmpty();
    }

    /// <summary>
    ///     (EN) Makes the save fail with <paramref name="exception" />: the rows this call created are gone, as after a
    ///     rollback, and <paramref name="winner" />, when given, is the row another writer committed meanwhile.<br />
    ///     (VI) Làm lần lưu thất bại với <paramref name="exception" />: các row lời gọi này đã tạo biến mất như sau rollback,
    ///     và <paramref name="winner" />, nếu có, là row mà bên ghi khác đã commit trong lúc đó.
    /// </summary>
    public void FailSaveWith(Exception exception, Transaction? winner = null)
    {
        UnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                Transactions.RemoveAll(CreatedTransactions.Contains);
                if (winner != null) Transactions.Add(winner);
            })
            .ThrowsAsync(exception);
    }

    /// <summary>
    ///     (EN) Verifies how many times the integration service logged a message containing <paramref name="text" /> at
    ///     <paramref name="level" />.<br />
    ///     (VI) Kiểm tra số lần service tích hợp ghi log message chứa <paramref name="text" /> ở mức <paramref name="level" />.
    /// </summary>
    public void ShouldHaveLogged(LogLevel level, string text, Times times) =>
        IntegrationLogger.Verify(logger => logger.Log(level, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains(text)), It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), times);

    /// <summary>
    ///     (EN) The attempt was rolled back and never committed.<br />
    ///     (VI) Lần thử đã bị rollback và không bao giờ commit.
    /// </summary>
    public void ShouldHaveRolledBackOnly()
    {
        DbTransaction.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        DbTransaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private Mock<IBaseRepository<TEntity, Guid>> RepositoryMock<TEntity>(List<TEntity> rows, List<TEntity> created)
        where TEntity : UserOwnedEntity<Guid>
    {
        var repository = new Mock<IBaseRepository<TEntity, Guid>>();
        repository.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<TEntity, object>>[]>()))
            .Returns(() => Read(rows));
        repository.Setup(r => r.GetNoTrackingEntitiesIdentityResolution(It.IsAny<Expression<Func<TEntity, object>>[]>()))
            .Returns(() => Read(rows));
        repository.Setup(r => r.GetQueryableTable(It.IsAny<Expression<Func<TEntity, object>>[]>()))
            .Returns(() => Read(rows));
        repository.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<Expression<Func<TEntity, object>>[]>()))
            .ReturnsAsync((Guid id, Expression<Func<TEntity, object>>[] _) => ReadById(rows, id));
        repository.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>(),
                It.IsAny<Expression<Func<TEntity, object>>[]>()))
            .ReturnsAsync((Guid id, CancellationToken _, Expression<Func<TEntity, object>>[] __) => ReadById(rows, id));
        repository.Setup(r => r.GetByIdNoTrackingAsync(It.IsAny<Guid>(), It.IsAny<Expression<Func<TEntity, object>>[]>()))
            .ReturnsAsync((Guid id, Expression<Func<TEntity, object>>[] _) => ReadById(rows, id));
        repository.Setup(r => r.CreateAsync(It.IsAny<TEntity>(), It.IsAny<CancellationToken>()))
            .Callback<TEntity, CancellationToken>((entity, _) => Capture(rows, created, entity))
            .ReturnsAsync(1);
        repository.Setup(r => r.CreateAsync(It.IsAny<List<TEntity>>()))
            .Callback<List<TEntity>>(entities =>
            {
                foreach (var entity in entities) Capture(rows, created, entity);
            })
            .ReturnsAsync((List<TEntity> entities) => entities.Count);
        repository.Setup(r => r.UpdateAsync(It.IsAny<TEntity>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
        repository.Setup(r => r.UpdateAsync(It.IsAny<IEnumerable<TEntity>>()))
            .ReturnsAsync((IEnumerable<TEntity> entities) => entities.Count());
        repository.Setup(r => r.DeleteSoftAsync(It.IsAny<TEntity>()))
            .Callback<TEntity>(entity => entity.IsDeleted = DeletedMarker)
            .ReturnsAsync(1);
        repository.Setup(r => r.DeleteSoftAsync(It.IsAny<object[]>()))
            .Callback<object[]>(keys =>
            {
                foreach (var row in rows.Where(row => keys.Contains(row.Id!))) row.IsDeleted = DeletedMarker;
            })
            .ReturnsAsync(1);
        return repository;
    }

    private IQueryable<TEntity> Read<TEntity>(List<TEntity> rows) where TEntity : class
    {
        Calls.Add("read");
        return rows.BuildMock();
    }

    private TEntity? ReadById<TEntity>(List<TEntity> rows, Guid id) where TEntity : UserOwnedEntity<Guid>
    {
        Calls.Add("read");
        return rows.SingleOrDefault(row => row.Id == id && row.IsDeleted == null);
    }

    private static void Capture<TEntity>(List<TEntity> rows, List<TEntity> created, TEntity entity)
        where TEntity : UserOwnedEntity<Guid>
    {
        if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
        entity.UserId = OwnerId;
        created.Add(entity);
        rows.Add(entity);
    }
}
