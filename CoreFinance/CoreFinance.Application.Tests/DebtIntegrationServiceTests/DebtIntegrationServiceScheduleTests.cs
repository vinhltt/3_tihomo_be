using System.Text.Json;
using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Application.Enums;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using FluentAssertions;
using FluentValidation;

namespace CoreFinance.Application.Tests.DebtIntegrationServiceTests;

/// <summary>
///     (EN) Service-level rules of the debt installment service: schedule versions and their replay, numbering after
///     processed installments, the empty schedule, the order of the 404, validation and state steps of an adjustment,
///     the original amounts kept, and which rows settle, restore and labels reach. The repositories are mocks, so soft
///     delete filters, xmin conflicts, unique indexes and rollback are proven on PostgreSQL.<br />
///     (VI) Quy tắc tầng service của service kỳ nợ: version lịch và việc gửi lại, đánh số sau các kỳ đã xử lý, lịch rỗng,
///     thứ tự bước 404, validate và trạng thái khi chỉnh kỳ, số tiền gốc được giữ, và các row mà tất toán, khôi phục và
///     nhãn chạm tới. Repository là mock nên bộ lọc xóa mềm, xung đột xmin, unique index và rollback được chứng minh trên
///     PostgreSQL.
/// </summary>
public sealed class DebtIntegrationServiceScheduleTests
{
    private static readonly Guid DebtId = DebtServiceHarness.DebtId;
    private static readonly Guid OtherDebtId = DebtServiceHarness.OtherDebtId;

    private static readonly DateTime[] MonthEndsFrom31January =
    [
        new(2026, 1, 31), new(2026, 2, 28), new(2026, 3, 31), new(2026, 4, 30), new(2026, 5, 31), new(2026, 6, 30),
        new(2026, 7, 31), new(2026, 8, 31), new(2026, 9, 30), new(2026, 10, 31), new(2026, 11, 30), new(2026, 12, 31)
    ];

    public static TheoryData<string> AllowedReplayChanges => new() { "label", "counterparty", "direction" };

    public static TheoryData<string> ConflictingReplayChanges => new()
    {
        "principal", "interest", "first due date", "extra installment", "missing installment", "swapped order"
    };

    public static TheoryData<string> InvalidSchedules => new() { "one bad installment", "2401 installments", "no first date" };

    // ------------------------------------------------------------------ schedule: creation

    /// <summary>
    ///     (EN) A schedule that starts on the 31st lands on the last day of each shorter month and returns to the 31st,
    ///     over twelve months, without drifting.<br />
    ///     (VI) Lịch bắt đầu ngày 31 rơi vào ngày cuối của các tháng ngắn hơn rồi quay lại ngày 31, qua mười hai tháng,
    ///     không bị trôi.
    /// </summary>
    [Fact]
    public async Task ReplaceScheduleAsync_ShouldKeepTheMonthEndAnchor_WhenTheFirstDueDateIsThe31st()
    {
        // Arrange
        var harness = new DebtServiceHarness();

        // Act
        var result = await harness.Schedules.ReplaceScheduleAsync(DebtId, 1, ScheduleRequest(Installments(12)));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        harness.CreatedPeriods.OrderBy(period => period.DebtInstallmentNo).Select(period => period.ExpectedDate.Date)
            .Should().Equal(MonthEndsFrom31January);
        result.Data!.Version.Should().Be(1);
        result.Data.Installments.Should().HaveCount(12);
    }

    /// <summary>
    ///     (EN) Every installment is a pending, unaccounted installment of the debt on the side of the direction (borrow
    ///     pays out, lend receives), numbered from one, with the sum of principal and interest and the debt labels.<br />
    ///     (VI) Mỗi kỳ là kỳ đang chờ, chưa gắn tài khoản của khoản, đúng phía của chiều (đi vay chi, cho vay thu), đánh
    ///     số từ một, với tổng gốc cộng lãi và nhãn của khoản.
    /// </summary>
    [Theory]
    [InlineData("borrow", RecurringTransactionType.Expense)]
    [InlineData("lend", RecurringTransactionType.Income)]
    public async Task ReplaceScheduleAsync_ShouldWritePendingInstallmentsOnTheSideOfTheDirection_WhenTheDebtHasNoSchedule(
        string direction, RecurringTransactionType type)
    {
        // Arrange
        var harness = new DebtServiceHarness();

        // Act
        var result = await harness.Schedules.ReplaceScheduleAsync(DebtId, 1,
            ScheduleRequest(new[] { (100m, 10m), (200m, 20m), (300m, 30m) }, direction));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        var created = harness.CreatedPeriods.OrderBy(period => period.DebtInstallmentNo).ToList();
        created.Select(period => period.DebtInstallmentNo).Should().Equal(1, 2, 3);
        created.Select(period => period.PrincipalAmount).Should().Equal(100m, 200m, 300m);
        created.Select(period => period.InterestAmount).Should().Equal(10m, 20m, 30m);
        created.Select(period => period.ExpectedAmount).Should().Equal(110m, 220m, 330m);
        created.Should().OnlyContain(period =>
            period.DebtId == DebtId && period.DebtScheduleVersion == 1 && period.Status == ExpectedTransactionStatus.Pending &&
            period.TransactionType == type && period.Category == "Debt" && period.AccountId == null &&
            !period.IsAdjusted && period.DebtName == "Car loan" && period.DebtCounterparty == "Bank A");
    }

    /// <summary>
    ///     (EN) The largest accepted schedule of 2400 installments is written whole.<br />
    ///     (VI) Lịch lớn nhất được chấp nhận gồm 2400 kỳ được ghi đủ.
    /// </summary>
    [Fact]
    public async Task ReplaceScheduleAsync_ShouldWriteEveryInstallment_WhenTheScheduleHas2400()
    {
        // Arrange
        var harness = new DebtServiceHarness();

        // Act
        var result = await harness.Schedules.ReplaceScheduleAsync(DebtId, 1, ScheduleRequest(Installments(2400)));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        harness.CreatedPeriods.Should().HaveCount(2400);
        harness.CreatedPeriods.Select(period => period.DebtInstallmentNo).Should().OnlyHaveUniqueItems();
    }

    /// <summary>
    ///     (EN) A new version replaces only the pending installments and numbers its own from the highest processed
    ///     number plus one; a cancelled installment does not count as processed and processed ones stay as they are.<br />
    ///     (VI) Version mới chỉ thay các kỳ đang chờ và đánh số từ số cao nhất đã xử lý cộng một; kỳ đã hủy không tính là đã
    ///     xử lý và các kỳ đã xử lý giữ nguyên.
    /// </summary>
    [Fact]
    public async Task ReplaceScheduleAsync_ShouldContinueNumberingAfterProcessedInstallments_WhenANewVersionReplacesThePending()
    {
        // Arrange
        var confirmedOne = Row(10, 1, ExpectedTransactionStatus.Confirmed);
        var confirmedTwo = Row(11, 2, ExpectedTransactionStatus.Confirmed);
        var completed = Row(12, 3, ExpectedTransactionStatus.Completed);
        var pendingOne = Row(13, 4, ExpectedTransactionStatus.Pending);
        var pendingTwo = Row(14, 5, ExpectedTransactionStatus.Pending);
        var cancelled = Row(15, 9, ExpectedTransactionStatus.Cancelled);
        var harness = new DebtServiceHarness(periods: [confirmedOne, confirmedTwo, completed, pendingOne, pendingTwo, cancelled]);
        var processedBefore = JsonSerializer.Serialize(new[] { confirmedOne, confirmedTwo, completed, cancelled });

        // Act
        var result = await harness.Schedules.ReplaceScheduleAsync(DebtId, 2, ScheduleRequest(Installments(3)));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        harness.CreatedPeriods.Select(period => period.DebtInstallmentNo).Should().BeEquivalentTo(new int?[] { 4, 5, 6 });
        harness.CreatedPeriods.Should().OnlyContain(period => period.DebtScheduleVersion == 2);
        new[] { pendingOne, pendingTwo }.Should().OnlyContain(period => period.IsDeleted != null);
        JsonSerializer.Serialize(new[] { confirmedOne, confirmedTwo, completed, cancelled }).Should().Be(processedBefore);
    }

    /// <summary>
    ///     (EN) An empty list cancels nothing and creates nothing: it only removes the pending installments, keeps the
    ///     processed ones, and answers an empty schedule, again on a repeat.<br />
    ///     (VI) Danh sách rỗng không hủy và không tạo gì: nó chỉ gỡ các kỳ đang chờ, giữ các kỳ đã xử lý và trả lịch rỗng,
    ///     lặp lại cũng vậy.
    /// </summary>
    [Fact]
    public async Task ReplaceScheduleAsync_ShouldOnlyRemoveThePendingInstallments_WhenTheListIsEmpty()
    {
        // Arrange
        var confirmed = Row(10, 1, ExpectedTransactionStatus.Confirmed);
        var pending = Row(11, 2, ExpectedTransactionStatus.Pending);
        var harness = new DebtServiceHarness(periods: [confirmed, pending]);
        var confirmedBefore = JsonSerializer.Serialize(confirmed);

        // Act
        var first = await harness.Schedules.ReplaceScheduleAsync(DebtId, 2, ScheduleRequest(Installments(0), firstDueDate: null));
        var second = await harness.Schedules.ReplaceScheduleAsync(DebtId, 2, ScheduleRequest(Installments(0), firstDueDate: null));

        // Assert
        first.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        second.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        first.Data!.Installments.Should().BeEmpty();
        harness.CreatedPeriods.Should().BeEmpty();
        pending.IsDeleted.Should().NotBeNullOrEmpty();
        JsonSerializer.Serialize(confirmed).Should().Be(confirmedBefore);
    }

    /// <summary>
    ///     (EN) A request that breaks a rule is a validation exception and removes nothing: the pending installments of the
    ///     previous version stay and no installment is created.<br />
    ///     (VI) Request vi phạm rule là validation exception và không gỡ gì: các kỳ đang chờ của version trước còn nguyên và
    ///     không kỳ nào được tạo.
    /// </summary>
    [Theory]
    [MemberData(nameof(InvalidSchedules))]
    public async Task ReplaceScheduleAsync_ShouldThrowValidationExceptionAndWriteNothing_WhenTheScheduleBreaksARule(
        string breach)
    {
        // Arrange
        var harness = new DebtServiceHarness(periods: ExistingSchedule());
        var before = harness.Snapshot();
        var request = breach switch
        {
            "one bad installment" => ScheduleRequest(Installments(12).Select((part, index) =>
                index == 7 ? (part.Principal, -1m) : part)),
            "2401 installments" => ScheduleRequest(Installments(2401)),
            _ => ScheduleRequest(Installments(3), firstDueDate: null)
        };

        // Act
        Func<Task> act = () => harness.Schedules.ReplaceScheduleAsync(DebtId, 2, request);

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
        harness.ShouldHaveWrittenNothing(before);
    }

    // ------------------------------------------------------------------ schedule: versions and replay

    /// <summary>
    ///     (EN) A version that is lower than the highest one and has no rows is a conflict, and nothing is written.<br />
    ///     (VI) Version thấp hơn version cao nhất mà không có row nào là conflict, và không ghi gì.
    /// </summary>
    [Fact]
    public async Task ReplaceScheduleAsync_ShouldReturnConflict_WhenTheVersionIsBelowTheHighestAndHasNoRows()
    {
        // Arrange
        var harness = new DebtServiceHarness(periods:
        [
            Row(10, 1, ExpectedTransactionStatus.Confirmed, version: 1),
            Row(11, 2, ExpectedTransactionStatus.Pending, version: 3)
        ]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Schedules.ReplaceScheduleAsync(DebtId, 2, ScheduleRequest(Installments(2)));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtScheduleVersionConflict);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) Sending a version again with the same installments, first date and amounts answers the stored schedule and
    ///     writes nothing.<br />
    ///     (VI) Gửi lại một version với cùng số kỳ, ngày đầu và số tiền trả lịch đã lưu và không ghi gì.
    /// </summary>
    [Fact]
    public async Task ReplaceScheduleAsync_ShouldReturnTheStoredSchedule_WhenTheSamePayloadIsSentAgain()
    {
        // Arrange
        var stored = ExistingSchedule();
        var harness = new DebtServiceHarness(periods: stored);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Schedules.ReplaceScheduleAsync(DebtId, 1, ExistingScheduleRequest());

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        result.Data!.Version.Should().Be(1);
        result.Data.Installments.Select(item => item.Id).Should().BeEquivalentTo(stored.Select(period => period.Id));
        harness.ShouldHaveChangedNothing(before);
    }

    /// <summary>
    ///     (EN) A label, a counterparty or a direction that differs is not part of the comparison: the replay still
    ///     answers the stored schedule and nothing is written.<br />
    ///     (VI) Nhãn, đối tác hay chiều khác nhau không nằm trong phép so sánh: lần gửi lại vẫn trả lịch đã lưu và không ghi gì.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllowedReplayChanges))]
    public async Task ReplaceScheduleAsync_ShouldReturnTheStoredSchedule_WhenOnlyALabelOrTheDirectionChanged(string change)
    {
        // Arrange
        var harness = new DebtServiceHarness(periods: ExistingSchedule());
        var before = harness.Snapshot();
        var request = change switch
        {
            "label" => ExistingScheduleRequest(debtName: "Renamed loan"),
            "counterparty" => ExistingScheduleRequest(counterparty: "Another bank"),
            _ => ExistingScheduleRequest(direction: "lend")
        };

        // Act
        var result = await harness.Schedules.ReplaceScheduleAsync(DebtId, 1, request);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        harness.ShouldHaveChangedNothing(before);
    }

    /// <summary>
    ///     (EN) A different amount, count, order or first date for a version that exists is a conflict and nothing is
    ///     written.<br />
    ///     (VI) Số tiền, số kỳ, thứ tự hoặc ngày đầu khác với version đã có là conflict và không ghi gì.
    /// </summary>
    [Theory]
    [MemberData(nameof(ConflictingReplayChanges))]
    public async Task ReplaceScheduleAsync_ShouldReturnConflict_WhenTheSameVersionIsSentWithADifferentPayload(string change)
    {
        // Arrange
        var harness = new DebtServiceHarness(periods: ExistingSchedule());
        var before = harness.Snapshot();
        var parts = new List<(decimal Principal, decimal Interest)> { (100m, 10m), (200m, 20m), (300m, 30m) };
        var firstDueDate = "2026-01-31";
        switch (change)
        {
            case "principal": parts[1] = (201m, 20m); break;
            case "interest": parts[2] = (300m, 31m); break;
            case "first due date": firstDueDate = "2026-01-30"; break;
            case "extra installment": parts.Add((400m, 40m)); break;
            case "missing installment": parts.RemoveAt(2); break;
            default: (parts[0], parts[1]) = (parts[1], parts[0]); break;
        }

        // Act
        var result = await harness.Schedules.ReplaceScheduleAsync(DebtId, 1, ScheduleRequest(parts, firstDueDate: firstDueDate));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtScheduleVersionConflict);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) An adjusted installment is compared by the amounts it had before the first adjustment: the original
    ///     payload replays, the adjusted amounts are a conflict.<br />
    ///     (VI) Kỳ đã chỉnh được so theo số tiền trước lần chỉnh đầu: payload gốc được gửi lại thành công, số đã chỉnh là
    ///     conflict.
    /// </summary>
    [Fact]
    public async Task ReplaceScheduleAsync_ShouldCompareAnAdjustedInstallmentByItsOriginalAmounts_WhenTheVersionIsSentAgain()
    {
        // Arrange
        var stored = ExistingSchedule();
        var adjusted = stored[1];
        adjusted.IsAdjusted = true;
        adjusted.PrincipalAmount = 250m;
        adjusted.InterestAmount = 25m;
        adjusted.ExpectedAmount = 275m;
        adjusted.OriginalPrincipalAmount = 200m;
        adjusted.OriginalInterestAmount = 20m;
        var harness = new DebtServiceHarness(periods: stored);
        var before = harness.Snapshot();

        // Act
        var original = await harness.Schedules.ReplaceScheduleAsync(DebtId, 1, ExistingScheduleRequest());
        var afterOriginal = harness.Snapshot();
        var adjustedPayload = await harness.Schedules.ReplaceScheduleAsync(DebtId, 1,
            ScheduleRequest(new[] { (100m, 10m), (250m, 25m), (300m, 30m) }));

        // Assert
        original.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        afterOriginal.Should().Be(before);
        adjustedPayload.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        adjustedPayload.Code.Should().Be(CoreFinanceErrorCodes.DebtScheduleVersionConflict);
    }

    // ------------------------------------------------------------------ adjustment

    /// <summary>
    ///     (EN) An installment of another debt, or none at all, answers not found before the body is validated: a bad body
    ///     still gets the 404 code and nothing is written or thrown.<br />
    ///     (VI) Kỳ của khoản khác, hoặc không có kỳ nào, trả not found trước khi validate body: body sai vẫn nhận mã 404 và
    ///     không ghi hay ném gì.
    /// </summary>
    [Theory]
    [InlineData("another debt")]
    [InlineData("missing")]
    public async Task AdjustAsync_ShouldReturnNotFoundBeforeValidating_WhenTheInstallmentIsNotOfThisDebt(string where)
    {
        // Arrange
        var foreign = DebtServiceHarness.Installment(DebtServiceHarness.Id(20), debtId: OtherDebtId);
        var harness = new DebtServiceHarness(periods: [foreign]);
        var before = harness.Snapshot();
        var installmentId = where == "another debt" ? foreign.Id : DebtServiceHarness.Id(21);

        // Act
        var result = await harness.Schedules.AdjustAsync(DebtId, installmentId, Adjustment(0m, 0m, ""));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.NotFound);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtInstallmentNotFound);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) On an installment of the debt, a missing reason, a reason of 501 characters or a zero total is a validation
    ///     exception and the installment is untouched.<br />
    ///     (VI) Với kỳ của khoản, thiếu lý do, lý do 501 ký tự hoặc tổng bằng 0 là validation exception và kỳ không đổi.
    /// </summary>
    [Theory]
    [InlineData("", 700, 150)]
    [InlineData("   ", 700, 150)]
    [InlineData("reason too long", 700, 150)]
    [InlineData("Rate change", 0, 0)]
    public async Task AdjustAsync_ShouldThrowValidationException_WhenTheBodyBreaksARule(string reason, int principal,
        int interest)
    {
        // Arrange
        var installment = DebtServiceHarness.Installment(DebtServiceHarness.Id(20), debtId: DebtId);
        var harness = new DebtServiceHarness(periods: [installment]);
        var before = harness.Snapshot();
        var text = reason == "reason too long" ? new string('r', 501) : reason;

        // Act
        Func<Task> act = () => harness.Schedules.AdjustAsync(DebtId, installment.Id, Adjustment(principal, interest, text));

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) An installment that is no longer pending cannot be adjusted: conflict with the not-pending code.<br />
    ///     (VI) Kỳ không còn chờ không chỉnh được: conflict với mã không còn chờ.
    /// </summary>
    [Theory]
    [InlineData(ExpectedTransactionStatus.Confirmed)]
    [InlineData(ExpectedTransactionStatus.Cancelled)]
    [InlineData(ExpectedTransactionStatus.Completed)]
    public async Task AdjustAsync_ShouldReturnConflict_WhenTheInstallmentIsNotPending(ExpectedTransactionStatus status)
    {
        // Arrange
        var installment = DebtServiceHarness.Installment(DebtServiceHarness.Id(20), status: status, debtId: DebtId);
        var harness = new DebtServiceHarness(periods: [installment]);
        var before = harness.Snapshot();

        // Act
        var result = await harness.Schedules.AdjustAsync(DebtId, installment.Id, Adjustment(700m, 150m, "Rate change"));

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Conflict);
        result.Code.Should().Be(CoreFinanceErrorCodes.DebtInstallmentNotPending);
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) An adjustment stores the new parts, their sum, the reason and the adjusted mark, and keeps the amounts of
    ///     before the first adjustment through every later one; the other installments are not touched.<br />
    ///     (VI) Chỉnh kỳ lưu các phần mới, tổng của chúng, lý do và dấu đã chỉnh, và giữ số trước lần chỉnh đầu qua mọi lần
    ///     chỉnh sau; các kỳ khác không bị đụng tới.
    /// </summary>
    [Fact]
    public async Task AdjustAsync_ShouldKeepTheOriginalAmountsOfTheFirstAdjustment_WhenAdjustedTwice()
    {
        // Arrange
        var installment = DebtServiceHarness.Installment(DebtServiceHarness.Id(20), debtId: DebtId);
        var sibling = DebtServiceHarness.Installment(DebtServiceHarness.Id(21), number: 2, debtId: DebtId);
        var harness = new DebtServiceHarness(periods: [installment, sibling]);
        var siblingBefore = JsonSerializer.Serialize(sibling);

        // Act
        var first = await harness.Schedules.AdjustAsync(DebtId, installment.Id, Adjustment(700m, 200m, "Rate change"));
        var second = await harness.Schedules.AdjustAsync(DebtId, installment.Id, Adjustment(650m, 300m, "Second change"));

        // Assert
        first.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        first.Data!.Principal.Should().Be(700m);
        first.Data.Interest.Should().Be(200m);
        first.Data.Amount.Should().Be(900m);
        first.Data.IsAdjusted.Should().BeTrue();
        first.Data.AdjustmentReason.Should().Be("Rate change");
        first.Data.OriginalPrincipal.Should().Be(800m);
        first.Data.OriginalInterest.Should().Be(50m);
        second.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        installment.PrincipalAmount.Should().Be(650m);
        installment.InterestAmount.Should().Be(300m);
        installment.ExpectedAmount.Should().Be(950m);
        installment.AdjustmentReason.Should().Be("Second change");
        installment.OriginalPrincipalAmount.Should().Be(800m);
        installment.OriginalInterestAmount.Should().Be(50m);
        installment.Status.Should().Be(ExpectedTransactionStatus.Pending);
        JsonSerializer.Serialize(sibling).Should().Be(siblingBefore);
    }

    // ------------------------------------------------------------------ labels, settle, restore

    /// <summary>
    ///     (EN) Labels reach the pending installments and the ones cancelled by settlement, and no other row: not a
    ///     processed installment, not an ordinary cancelled one, not another debt's. A repeat changes nothing more.<br />
    ///     (VI) Nhãn chạm tới các kỳ đang chờ và kỳ bị hủy do tất toán, không row nào khác: không kỳ đã xử lý, không kỳ hủy
    ///     thường, không kỳ của khoản khác. Lặp lại không đổi thêm gì.
    /// </summary>
    [Fact]
    public async Task UpdateLabelsAsync_ShouldReachOnlyPendingAndSettlementCancelledInstallments_WhenTheLabelsChange()
    {
        // Arrange
        var rows = MixedRows();
        var harness = new DebtServiceHarness(periods: rows.All);
        var untouchedBefore = JsonSerializer.Serialize(rows.Untouched);

        // Act
        var result = await harness.Schedules.UpdateLabelsAsync(DebtId,
            new DebtLabelsRequest { DebtName = "Renamed loan", DebtCounterparty = "Another bank" });
        var afterFirst = harness.Snapshot();
        var again = await harness.Schedules.UpdateLabelsAsync(DebtId,
            new DebtLabelsRequest { DebtName = "Renamed loan", DebtCounterparty = "Another bank" });

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        again.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        rows.Reached.Should().OnlyContain(period =>
            period.DebtName == "Renamed loan" && period.DebtCounterparty == "Another bank");
        JsonSerializer.Serialize(rows.Untouched).Should().Be(untouchedBefore);
        harness.Snapshot().Should().Be(afterFirst);
    }

    /// <summary>
    ///     (EN) A label of 201 characters is a validation exception and changes nothing.<br />
    ///     (VI) Nhãn 201 ký tự là validation exception và không đổi gì.
    /// </summary>
    [Fact]
    public async Task UpdateLabelsAsync_ShouldThrowValidationException_WhenALabelIsTooLong()
    {
        // Arrange
        var harness = new DebtServiceHarness(periods: MixedRows().All);
        var before = harness.Snapshot();

        // Act
        Func<Task> act = () => harness.Schedules.UpdateLabelsAsync(DebtId,
            new DebtLabelsRequest { DebtName = new string('l', 201), DebtCounterparty = null });

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
        harness.ShouldHaveWrittenNothing(before);
    }

    /// <summary>
    ///     (EN) Settling cancels the pending installments of the debt with the settlement mark and keeps their reasons;
    ///     processed, ordinary cancelled and other debts' rows stay; settling again changes nothing.<br />
    ///     (VI) Tất toán hủy các kỳ đang chờ của khoản kèm dấu tất toán và giữ lý do của chúng; kỳ đã xử lý, kỳ hủy thường
    ///     và row của khoản khác giữ nguyên; tất toán lần nữa không đổi gì.
    /// </summary>
    [Fact]
    public async Task SettleAsync_ShouldCancelPendingInstallmentsWithTheMarkAndKeepTheirReason_WhenCalledTwice()
    {
        // Arrange
        var rows = MixedRows();
        var harness = new DebtServiceHarness(periods: rows.All);
        var untouchedBefore = JsonSerializer.Serialize(rows.Untouched);

        // Act
        var first = await harness.Schedules.SettleAsync(DebtId);
        var afterFirst = harness.Snapshot();
        var second = await harness.Schedules.SettleAsync(DebtId);

        // Assert
        first.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        second.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        rows.Pending.Should().OnlyContain(period =>
            period.Status == ExpectedTransactionStatus.Cancelled && period.CancelledBySettlement);
        rows.Pending[0].AdjustmentReason.Should().Be("Rate change");
        rows.Pending[1].AdjustmentReason.Should().BeNull();
        rows.Pending[0].ExpectedAmount.Should().Be(850m);
        JsonSerializer.Serialize(rows.Untouched).Should().Be(untouchedBefore);
        harness.Snapshot().Should().Be(afterFirst);
    }

    /// <summary>
    ///     (EN) Restoring puts the settlement-cancelled installments back to pending, clears the mark and the processed
    ///     time and keeps their amounts and reasons; an ordinary cancelled installment stays cancelled; restoring again
    ///     changes nothing.<br />
    ///     (VI) Khôi phục đưa các kỳ bị hủy do tất toán về chờ, xóa dấu và thời điểm xử lý, giữ số tiền và lý do; kỳ hủy
    ///     thường vẫn đã hủy; khôi phục lần nữa không đổi gì.
    /// </summary>
    [Fact]
    public async Task RestoreAsync_ShouldReopenOnlyTheSettlementCancelledInstallmentsWithTheirAmounts_WhenCalledTwice()
    {
        // Arrange
        var rows = MixedRows();
        var harness = new DebtServiceHarness(periods: rows.All);
        await harness.Schedules.SettleAsync(DebtId);
        var cancelledOrdinary = rows.OrdinaryCancelled;
        var ordinaryBefore = JsonSerializer.Serialize(cancelledOrdinary);

        // Act
        var first = await harness.Schedules.RestoreAsync(DebtId);
        var afterFirst = harness.Snapshot();
        var second = await harness.Schedules.RestoreAsync(DebtId);

        // Assert
        first.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        second.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        rows.Reached.Should().OnlyContain(period =>
            period.Status == ExpectedTransactionStatus.Pending && !period.CancelledBySettlement &&
            period.ProcessedAt == null);
        rows.Pending[0].ExpectedAmount.Should().Be(850m);
        rows.Pending[0].AdjustmentReason.Should().Be("Rate change");
        JsonSerializer.Serialize(cancelledOrdinary).Should().Be(ordinaryBefore);
        cancelledOrdinary.Status.Should().Be(ExpectedTransactionStatus.Cancelled);
        harness.Snapshot().Should().Be(afterFirst);
    }

    // ------------------------------------------------------------------ read

    /// <summary>
    ///     (EN) Reading the installments returns the rows of this debt of every status and version, with the stored parts,
    ///     and none of another debt's.<br />
    ///     (VI) Đọc các kỳ trả về row của khoản này ở mọi trạng thái và version, với các phần đã lưu, và không có row khoản khác.
    /// </summary>
    [Fact]
    public async Task GetInstallmentsAsync_ShouldReturnEveryRowOfTheDebtAndNoneOfAnother_WhenTheDebtHasManyVersions()
    {
        // Arrange
        var rows = MixedRows();
        var harness = new DebtServiceHarness(periods: rows.All);

        // Act
        var result = await harness.Schedules.GetInstallmentsAsync(DebtId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        result.Data!.Select(item => item.Id).Should().BeEquivalentTo(
            rows.All.Where(period => period.DebtId == DebtId).Select(period => period.Id));
        var confirmed = result.Data!.Single(item => item.Id == rows.Confirmed.Id);
        confirmed.Status.ToString().Should().Be("Confirmed");
        confirmed.Principal.Should().Be(800m);
        confirmed.Interest.Should().Be(50m);
        confirmed.Amount.Should().Be(850m);
    }

    /// <summary>
    ///     (EN) A debt that has no installments is an empty list and a success, not a 404, because the service keeps no
    ///     record of the debt itself; another debt's rows are not returned in its place.<br />
    ///     (VI) Khoản chưa có kỳ nào là danh sách rỗng và thành công, không phải 404, vì service không giữ bản ghi của chính
    ///     khoản nợ; row của khoản khác không được trả thay thế.
    /// </summary>
    [Fact]
    public async Task GetInstallmentsAsync_ShouldReturnAnEmptyListAsSuccess_WhenTheDebtHasNoInstallments()
    {
        // Arrange
        var harness = new DebtServiceHarness(periods: [MixedRows().Foreign]);

        // Act
        var result = await harness.Schedules.GetInstallmentsAsync(DebtId);

        // Assert
        result.Outcome.Should().Be(ExpectedTransactionActionOutcome.Success);
        result.Data.Should().NotBeNull().And.BeEmpty();
    }

    // ------------------------------------------------------------------ lock order

    /// <summary>
    ///     (EN) Every write opens its transaction and takes the debt lock before it reads anything.<br />
    ///     (VI) Mọi thao tác ghi mở transaction và lấy khóa khoản trước khi đọc bất cứ thứ gì.
    /// </summary>
    [Fact]
    public async Task EveryScheduleWrite_ShouldTakeTheDebtLockInsideTheTransaction_BeforeReadingAnything()
    {
        // Arrange
        var operations = new Dictionary<string, Func<DebtServiceHarness, Task>>
        {
            ["replace"] = harness => harness.Schedules.ReplaceScheduleAsync(DebtId, 2, ScheduleRequest(Installments(2))),
            ["adjust"] = harness => harness.Schedules.AdjustAsync(DebtId, DebtServiceHarness.Id(20),
                Adjustment(700m, 150m, "Rate change")),
            ["settle"] = harness => harness.Schedules.SettleAsync(DebtId),
            ["restore"] = harness => harness.Schedules.RestoreAsync(DebtId),
            ["labels"] = harness => harness.Schedules.UpdateLabelsAsync(DebtId,
                new DebtLabelsRequest { DebtName = "Renamed loan", DebtCounterparty = "Bank A" })
        };

        foreach (var (name, run) in operations)
        {
            var harness = new DebtServiceHarness(periods:
                [DebtServiceHarness.Installment(DebtServiceHarness.Id(20), debtId: DebtId)]);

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

    // ------------------------------------------------------------------ builders

    private static (decimal Principal, decimal Interest)[] Installments(int count) =>
        [.. Enumerable.Range(0, count).Select(_ => (100m, 10m))];

    private static DebtScheduleRequest ScheduleRequest(IEnumerable<(decimal Principal, decimal Interest)> parts,
        string direction = "borrow", string? firstDueDate = "2026-01-31", string debtName = "Car loan",
        string? counterparty = "Bank A") => new()
    {
        Direction = direction,
        FirstDueDate = firstDueDate,
        DebtName = debtName,
        DebtCounterparty = counterparty,
        Installments = [.. parts.Select(part => new DebtScheduleInstallmentRequest
        {
            Principal = part.Principal, Interest = part.Interest
        })]
    };

    private static DebtScheduleRequest ExistingScheduleRequest(string direction = "borrow", string debtName = "Car loan",
        string? counterparty = "Bank A") =>
        ScheduleRequest(new[] { (100m, 10m), (200m, 20m), (300m, 30m) }, direction, "2026-01-31", debtName, counterparty);

    private static DebtInstallmentAdjustRequest Adjustment(decimal principal, decimal interest, string reason) =>
        new() { Principal = principal, Interest = interest, Reason = reason };

    // Version 1 of the existing schedule: three pending installments with distinct amounts on the month-end anchor.
    private static List<ExpectedTransaction> ExistingSchedule()
    {
        var parts = new[] { (100m, 10m), (200m, 20m), (300m, 30m) };
        var dates = new[] { new DateTime(2026, 1, 31), new DateTime(2026, 2, 28), new DateTime(2026, 3, 31) };
        return
        [
            .. parts.Select((part, index) =>
            {
                var row = DebtServiceHarness.Installment(DebtServiceHarness.Id(30 + index), number: index + 1,
                    debtId: DebtId, principal: part.Item1, interest: part.Item2);
                row.ExpectedDate = dates[index];
                return row;
            })
        ];
    }

    private static ExpectedTransaction Row(int id, int number, ExpectedTransactionStatus status, int version = 1) =>
        DebtServiceHarness.Installment(DebtServiceHarness.Id(id), version, number, status, debtId: DebtId);

    // Pending (one adjusted, with a reason), settlement-cancelled, confirmed, ordinary cancelled and another debt's row.
    private static MixedSet MixedRows()
    {
        var adjusted = DebtServiceHarness.Installment(DebtServiceHarness.Id(40), number: 1, debtId: DebtId);
        adjusted.AdjustmentReason = "Rate change";
        adjusted.IsAdjusted = true;
        var plain = DebtServiceHarness.Installment(DebtServiceHarness.Id(41), number: 2, debtId: DebtId);
        var settled = DebtServiceHarness.Installment(DebtServiceHarness.Id(42), number: 3,
            status: ExpectedTransactionStatus.Cancelled, debtId: DebtId);
        settled.CancelledBySettlement = true;
        var confirmed = DebtServiceHarness.Installment(DebtServiceHarness.Id(43), version: 2, number: 4,
            status: ExpectedTransactionStatus.Confirmed, debtId: DebtId);
        var ordinaryCancelled = DebtServiceHarness.Installment(DebtServiceHarness.Id(44), number: 5,
            status: ExpectedTransactionStatus.Cancelled, debtId: DebtId);
        var foreign = DebtServiceHarness.Installment(DebtServiceHarness.Id(45), debtId: OtherDebtId);
        return new MixedSet([adjusted, plain], settled, confirmed, ordinaryCancelled, foreign);
    }

    private sealed record MixedSet(
        ExpectedTransaction[] Pending,
        ExpectedTransaction Settled,
        ExpectedTransaction Confirmed,
        ExpectedTransaction OrdinaryCancelled,
        ExpectedTransaction Foreign)
    {
        public List<ExpectedTransaction> All => [.. Pending, Settled, Confirmed, OrdinaryCancelled, Foreign];
        public ExpectedTransaction[] Reached => [.. Pending, Settled];
        public ExpectedTransaction[] Untouched => [Confirmed, OrdinaryCancelled, Foreign];
    }
}
