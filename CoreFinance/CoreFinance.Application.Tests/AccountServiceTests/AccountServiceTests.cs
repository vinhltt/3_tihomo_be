using System.Linq.Expressions;
using AutoMapper;
using CoreFinance.Application.Services;
using CoreFinance.Application.Tests.Helpers;
using CoreFinance.Application.Utilities;
using CoreFinance.Application.Validators;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.UnitOfWorks;
using Microsoft.Extensions.Logging;
using MockQueryable;
using Moq;

namespace CoreFinance.Application.Tests.AccountServiceTests;

/// <summary>
///     Base partial class for AccountService test classes, providing shared setup like the AutoMapper instance. (EN)<br />
///     Lớp partial cơ sở cho các lớp kiểm thử AccountService, cung cấp các thiết lập chung như thể hiện AutoMapper. (VI)
/// </summary>
public partial class AccountServiceTests
{
    private readonly IMapper _mapper = TestHelpers.CreateMapper();

    // 17:30 UTC on 2026-05-09 is already 2026-05-10 in UTC+7, so a rule that reads the UTC date is told apart.
    private static readonly DateTimeOffset ClockInstant = new(2026, 5, 9, 17, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 5, 10);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    /// <summary>
    ///     Builds an <see cref="AccountService" /> wired with the real validators, the real write guard and a business
    ///     calendar fixed on 2026-05-10 (UTC+7). (EN)<br />
    ///     Dựng <see cref="AccountService" /> với validator thật, write guard thật và lịch nghiệp vụ cố định ở ngày
    ///     2026-05-10 (UTC+7). (VI)
    /// </summary>
    private static AccountService CreateService(IMapper mapper, IUnitOfWork unitOfWork,
        ILogger<AccountService> logger)
    {
        // A changed InitialBalance or InitDate marks the account for recalculation; no account has a mark yet.
        var marks = new Mock<IBaseRepository<AccountBalanceState, Guid>>();
        marks.Setup(r => r.GetQueryableTable(It.IsAny<Expression<Func<AccountBalanceState, object>>[]>()))
            .Returns(() => new List<AccountBalanceState>().BuildMock());
        marks.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<AccountBalanceState, object>>[]>()))
            .Returns(() => new List<AccountBalanceState>().BuildMock());
        marks.Setup(r => r.CreateAsync(It.IsAny<AccountBalanceState>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
        Mock.Get(unitOfWork).Setup(u => u.Repository<AccountBalanceState, Guid>()).Returns(marks.Object);
        var timeProvider = new FixedTimeProvider(ClockInstant);
        return new AccountService(mapper, unitOfWork, logger, new CreateAccountRequestValidator(),
            new UpdateAccountRequestValidator(), new TransactionWriteGuard(unitOfWork, timeProvider),
            new BusinessCalendar(timeProvider),
            Mock.Of<IAccountBalanceRepository>());
    }
}
