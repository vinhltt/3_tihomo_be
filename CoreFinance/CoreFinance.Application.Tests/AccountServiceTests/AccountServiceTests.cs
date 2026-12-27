using AutoMapper;
using CoreFinance.Application.Services;
using CoreFinance.Application.Tests.Helpers;
using CoreFinance.Application.Utilities;
using CoreFinance.Application.Validators;
using CoreFinance.Domain.UnitOfWorks;
using Microsoft.Extensions.Logging;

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
        return new AccountService(mapper, unitOfWork, logger, new CreateAccountRequestValidator(),
            new UpdateAccountRequestValidator(), new TransactionWriteGuard(unitOfWork),
            new BusinessCalendar(new FixedTimeProvider(ClockInstant)));
    }
}
