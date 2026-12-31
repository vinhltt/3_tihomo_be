using System.Linq.Expressions;
using AutoMapper;
using CoreFinance.Application.DTOs.Account;
using CoreFinance.Application.Interfaces;
using CoreFinance.Application.Services.Base;
using CoreFinance.Application.Utilities;
using Shared.EntityFramework.DTOs;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Contracts.Exceptions;
using Shared.EntityFramework.BaseEfModels;
using Shared.EntityFramework.EntityFrameworkUtilities;

namespace CoreFinance.Application.Services;

/// <summary>
///     (EN) Service for managing accounts.<br />
///     (VI) Dịch vụ quản lý tài khoản.
/// </summary>
public class AccountService(
    IMapper mapper,
    IUnitOfWork unitOfWork,
    ILogger<AccountService> logger,
    IValidator<AccountCreateRequest> createValidator,
    IValidator<AccountUpdateRequest> updateValidator,
    TransactionWriteGuard writeGuard,
    BusinessCalendar businessCalendar,
    IAccountBalanceRepository accountBalances)
    : BaseService<Account, AccountCreateRequest, AccountUpdateRequest, AccountViewModel, Guid>(mapper, unitOfWork,
            logger, createValidator, updateValidator),
        IAccountService
{
    private readonly IUnitOfWork _unitOfWork = unitOfWork;

    private DateOnly Today => DateOnly.FromDateTime(businessCalendar.Today);

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) An omitted or 0001-01-01 InitDate becomes today (UTC+7). A credit card takes CreditLimit plus
    ///     InitialBalance as AvailableLimit, empty without CreditLimit; the sent AvailableLimit is ignored.<br />
    ///     (VI) InitDate bỏ trống hoặc 0001-01-01 được đặt là hôm nay (UTC+7). Thẻ tín dụng lấy CreditLimit cộng
    ///     InitialBalance làm AvailableLimit, để trống khi không có CreditLimit; AvailableLimit được gửi bị bỏ qua.
    /// </remarks>
    /// <exception cref="ValidationException">
    ///     (EN) The request is invalid, or InitDate is after today.<br />
    ///     (VI) Request không hợp lệ, hoặc InitDate sau hôm nay.
    /// </exception>
    public override Task<AccountViewModel?> CreateAsync(AccountCreateRequest request)
    {
        ApplyInitDate(request);
        return base.CreateAsync(request);
    }

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Returns an <see cref="AccountDetailViewModel" />, which carries the date and balance of the marker
    ///     transaction of a locked account.<br />
    ///     (VI) Trả <see cref="AccountDetailViewModel" />, kèm ngày và số dư của giao dịch mốc của account đang khóa.
    /// </remarks>
    public override async Task<AccountViewModel?> GetByIdAsync(Guid id)
    {
        var account = await _unitOfWork.Repository<Account, Guid>().GetByIdNoTrackingAsync(id);
        if (account == null) return null;
        var result = Mapper.Map<AccountDetailViewModel>(account);
        if (account.LastLockedTransactionId is not { } markerId) return result;

        var marker = await _unitOfWork.Repository<Transaction, Guid>().GetByIdNoTrackingAsync(markerId);
        result.LastLockedDate = marker?.TransactionDate;
        result.LastLockedBalance = marker?.Balance;
        return result;
    }

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Replaces the account under the lock of the transaction writes: an optional field left null is cleared,
    ///     except CreditLimit, which keeps the stored value. InitDate may equal the stored day or be earlier; without a
    ///     stored day, any day up to today (UTC+7). The sent AvailableLimit is ignored for a credit card: one that stays
    ///     a card keeps the stored value, and a change into or out of a card leaves it empty, on every transaction of the
    ///     account too. A new InitialBalance, InitDate or CreditLimit, or a change into or out of a card, marks the
    ///     account for recalculation from its first transaction.<br />
    ///     (VI) Thay toàn bộ account dưới cùng khóa với đường ghi giao dịch: field tùy chọn để null thì bị xóa, trừ
    ///     CreditLimit được giữ số đang lưu. InitDate được bằng hoặc sớm hơn ngày đang lưu; chưa lưu ngày thì nhận mọi
    ///     ngày không muộn hơn hôm nay (UTC+7). AvailableLimit được gửi bị bỏ qua với thẻ tín dụng: vẫn là thẻ thì giữ số
    ///     đang lưu, đổi sang hoặc khỏi thẻ thì để trống, cả trên mọi giao dịch của account. Đổi InitialBalance,
    ///     InitDate hoặc CreditLimit, hoặc đổi sang hay khỏi thẻ, đánh dấu account tính lại từ giao dịch đầu.
    /// </remarks>
    /// <exception cref="ValidationException">
    ///     (EN) The request is invalid, InitDate moves later, or the CreditLimit to be stored plus InitialBalance exceeds
    ///     the storage limit.<br />
    ///     (VI) Request không hợp lệ, InitDate bị dời muộn hơn, hoặc CreditLimit sẽ lưu cộng InitialBalance vượt giới hạn
    ///     lưu.
    /// </exception>
    /// <exception cref="EntityNotFoundException">
    ///     (EN) The account is missing or outside owner scope.<br />
    ///     (VI) Account không tồn tại hoặc ngoài phạm vi owner.
    /// </exception>
    /// <exception cref="BalanceLockException">
    ///     (EN) On an account with locked transactions, InitialBalance, InitDate or a stored CreditLimit changes, or the
    ///     type goes into or out of a credit card.<br />
    ///     (VI) Account còn giao dịch khóa mà đổi InitialBalance, InitDate hoặc CreditLimit đang có, hoặc đổi loại sang
    ///     hay khỏi thẻ tín dụng.
    /// </exception>
    /// <exception cref="ResourceLockTimeoutException">
    ///     (EN) The account is busy.<br />(VI) Account đang bận.
    /// </exception>
    public override async Task<AccountViewModel?> UpdateAsync(Guid id, AccountUpdateRequest request)
    {
        if (id != request.Id)
            throw new KeyNotFoundException();
        ValidateUpdate(request);

        await using var trans = await _unitOfWork.BeginTransactionAsync();
        try
        {
            // Lock before the read: a transaction write must not check InitDate while it moves.
            await writeGuard.LockAccountsAsync([id]);
            var entity = await RequireOwnedAsync(id);
            EnsureInitDateNotAfter(request, account => account.InitDate, entity.InitDate ?? Today);

            var (initialBalance, initDate) = (entity.InitialBalance, entity.InitDate);
            var (type, creditLimit, availableLimit) = (entity.Type, entity.CreditLimit, entity.AvailableLimit);
            Mapper.Map(request, entity);
            // An omitted CreditLimit kept the stored one, so the sum rule runs again on the values to be stored.
            if (request.CreditLimit == null)
            {
                request.CreditLimit = entity.CreditLimit;
                ValidateUpdate(request);
            }

            var wasCard = type == AccountType.CreditCard;
            var isCard = entity.Type == AccountType.CreditCard;
            // The system owns AvailableLimit of a card, and a number does not survive a change into or out of a card.
            if (wasCard || isCard)
                entity.AvailableLimit = wasCard && isCard ? availableLimit : null;
            // These feed every balance or limit of the account, the locked ones included.
            var openingChanged = entity.InitialBalance != initialBalance || entity.InitDate != initDate ||
                                 wasCard != isCard;
            var creditLimitChanged = entity.CreditLimit != creditLimit;
            // The first CreditLimit changes no number a locked row already has, so it passes a lock.
            if (openingChanged || (creditLimitChanged && creditLimit != null))
                await writeGuard.EnsureNothingLockedAsync(entity);
            if (await _unitOfWork.Repository<Account, Guid>().UpdateAsync(entity) == 0)
                throw new UpdateFailedException(CoreFinanceMessages.EntityUpdateFailed);
            // A number a client sent must not stay on a transaction until the recalculation has run, and soft-deleted
            // rows are never recalculated, so a change into or out of a card removes the numbers here.
            if (wasCard != isCard)
                await accountBalances.ClearAvailableLimitsAsync(id);
            // The account is recalculated from its first transaction.
            if (openingChanged || creditLimitChanged)
                await writeGuard.MarkForRecalculationAsync(id, null);

            var result = Mapper.Map<AccountViewModel>(entity);
            await trans.CommitAsync();
            return result;
        }
        catch
        {
            await trans.RollbackAsync();
            throw;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Deletes under the lock of the transaction writes and of PUT: a PUT of the same account cannot save it back
    ///     as not deleted.<br />
    ///     (VI) Xóa dưới cùng khóa với đường ghi giao dịch và PUT: PUT cùng account không thể lưu nó lại thành chưa xóa.
    /// </remarks>
    /// <exception cref="EntityNotFoundException">
    ///     (EN) The account is missing or outside owner scope; nothing is deleted.<br />
    ///     (VI) Account không tồn tại hoặc ngoài phạm vi owner; không xóa gì.
    /// </exception>
    /// <exception cref="BalanceLockException">
    ///     (EN) The account has locked transactions; nothing is deleted.<br />
    ///     (VI) Account còn giao dịch khóa; không xóa gì.
    /// </exception>
    /// <exception cref="ResourceLockTimeoutException">
    ///     (EN) The account is busy; nothing is deleted.<br />(VI) Account đang bận; không xóa gì.
    /// </exception>
    public override async Task<int?> DeleteSoftAsync(Guid id)
    {
        await using var trans = await _unitOfWork.BeginTransactionAsync();
        try
        {
            // Lock before the read: a PUT saves every column, the deletion mark it read included.
            await writeGuard.LockAccountsAsync([id]);
            // The repository delete finds the account by key alone, so the owner-scoped read comes first.
            var entity = await RequireOwnedAsync(id);
            await writeGuard.EnsureNothingLockedAsync(entity);
            var affected = await base.DeleteSoftAsync(id);
            await trans.CommitAsync();
            return affected;
        }
        catch
        {
            await trans.RollbackAsync();
            throw;
        }
    }

    /// <summary>
    ///     (EN) Gets a paginated list of accounts based on a filter request.<br />
    ///     (VI) Lấy danh sách tài khoản có phân trang dựa trên yêu cầu lọc.
    /// </summary>
    /// <param name="request">The filter request body.</param>
    /// <returns>A paginated list of account view models.</returns>
    public async Task<IBasePaging<AccountViewModel>?> GetPagingAsync(IFilterBodyRequest request)
    {
        var query =
            Mapper.ProjectTo<AccountViewModel>(_unitOfWork.Repository<Account, Guid>()
                .GetNoTrackingEntities());

        if (!string.IsNullOrEmpty(request.SearchValue))
            query = query.Where(e => e.Name!.ToLower().Contains(request.SearchValue.ToLower()));

        // Clamp pageIndex: ToPagingAsync throws when the page is past the end. Count after Filter, which it applies internally.
        var total = await query.Filter(request.Filter).CountAsync();
        var pageSize = Math.Max(1, request.Pagination?.PageSize ?? 10);
        var lastPage = total > 0 ? (int)Math.Ceiling(total / (double)pageSize) : 1;
        request.Pagination = new Pagination
        {
            PageIndex = Math.Clamp(request.Pagination?.PageIndex ?? 1, 1, lastPage),
            PageSize = pageSize
        };

        return await query.ToPagingAsync(request);
    }

    public async Task<List<AccountSelectionViewModel>?> GetAccountSelectionAsync()
    {
        var query =
            Mapper.ProjectTo<AccountSelectionViewModel>(_unitOfWork.Repository<Account, Guid>()
                .GetNoTrackingEntities());

        return await query.ToListAsync();
    }

    /// <summary>
    ///     (EN) Gets an account by its unique code identifier.<br />
    ///     (VI) Lấy tài khoản theo mã định danh duy nhất.
    /// </summary>
    /// <param name="code">The unique code of the account.</param>
    /// <returns>The account view model if found, otherwise null.</returns>
    public async Task<AccountViewModel?> GetByCodeAsync(string code)
    {
        // Return null if code is null or whitespace
        if (string.IsNullOrWhiteSpace(code))
            return null;

        // Query accounts with matching code (case-sensitive) and active status
        var query = Mapper.ProjectTo<AccountViewModel>(
            _unitOfWork.Repository<Account, Guid>()
                .GetNoTrackingEntities()
                .Where(a => a.Code == code && a.IsActive)
        );

        // Return first matching account or null
        return await query.FirstOrDefaultAsync();
    }

    private async Task<Account> RequireOwnedAsync(Guid id) =>
        await _unitOfWork.Repository<Account, Guid>().GetByIdAsync(id)
        ?? throw new EntityNotFoundException(string.Format(CoreFinanceMessages.EntityNotFoundFormat, id));

    private void ApplyInitDate(AccountCreateRequest request)
    {
        var today = Today;
        if (request.InitDate.GetValueOrDefault() == default)
            request.InitDate = today;
        EnsureInitDateNotAfter(request, account => account.InitDate, today);
    }

    // Not a rule of the request validators: the limit comes from the clock or from the stored account. The default
    // FluentValidation message names the latest accepted day.
    private static void EnsureInitDateNotAfter<TRequest>(TRequest request,
        Expression<Func<TRequest, DateOnly?>> initDate, DateOnly latest)
    {
        var validator = new InlineValidator<TRequest>();
        validator.RuleFor(initDate).LessThanOrEqualTo(latest);
        validator.ValidateAndThrow(request);
    }
}