using AutoMapper;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Interfaces;
using CoreFinance.Application.Services.Base;
using CoreFinance.Application.Utilities;
using Shared.EntityFramework.DTOs;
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
using Shared.EntityFramework.Enums;

namespace CoreFinance.Application.Services;

/// <summary>
///     (EN) Service for managing transactions.<br />
///     (VI) Dịch vụ quản lý giao dịch.
/// </summary>
public class TransactionService(
    IMapper mapper,
    IUnitOfWork unitOfWork,
    ILogger<TransactionService> logger,
    IValidator<TransactionCreateRequest> createValidator,
    IValidator<TransactionUpdateRequest> updateValidator,
    TransactionWriteGuard writeGuard)
    : BaseService<Transaction, TransactionCreateRequest, TransactionUpdateRequest, TransactionViewModel, Guid>(mapper,
            unitOfWork, logger, createValidator, updateValidator),
        ITransactionService
{
    private readonly IUnitOfWork _unitOfWork = unitOfWork;

    /// <summary>
    ///     (EN) Gets a paginated list of transactions based on a filter request. A request without orders is listed by
    ///     TransactionDate, then No, then Id, all descending; sent orders are kept as they are.<br />
    ///     (VI) Lấy danh sách giao dịch có phân trang dựa trên yêu cầu lọc. Request không gửi orders được xếp theo
    ///     TransactionDate, rồi No, rồi Id, đều giảm dần; orders đã gửi được giữ nguyên.
    /// </summary>
    /// <param name="request">The filter request body.</param>
    /// <returns>A paginated list of transaction view models.</returns>
    public async Task<IBasePaging<TransactionViewModel>?> GetPagingAsync(IFilterBodyRequest request)
    {
        var query =
            Mapper.ProjectTo<TransactionViewModel>(_unitOfWork.Repository<Transaction, Guid>()
                .GetNoTrackingEntities());

        // Example: filter by Description or other fields if needed
        if (!string.IsNullOrEmpty(request.SearchValue))
            query = query.Where(e => e.Description != null
                                     && (e.Description.ToLower().Contains(request.SearchValue.ToLower())
                                         || e.CategorySummary!.ToLower().Contains(request.SearchValue.ToLower())));

        // Without orders the query has no ORDER BY, so pages could repeat or skip rows.
        if (request.Orders?.Any() != true)
            request.Orders =
            [
                new SortDescriptor { Field = nameof(TransactionViewModel.TransactionDate), Direction = SortDirection.Desc },
                new SortDescriptor { Field = nameof(TransactionViewModel.No), Direction = SortDirection.Desc },
                new SortDescriptor { Field = nameof(TransactionViewModel.Id), Direction = SortDirection.Desc }
            ];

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

    /// <summary>
    ///     (EN) Creates a transaction under the account lock and assigns a No when the request has none. It joins the
    ///     transaction the caller already opened, otherwise it opens and commits its own. On a credit card the sent
    ///     AvailableLimit is ignored and the row is stored without one.<br />
    ///     (VI) Tạo giao dịch dưới khóa account và gán No khi request không gửi. Dùng lại transaction bên gọi đã mở, nếu
    ///     chưa có thì tự mở và commit. Với thẻ tín dụng, AvailableLimit được gửi bị bỏ qua và dòng được lưu để trống.
    /// </summary>
    /// <param name="request">The transaction creation request.</param>
    /// <returns>The created transaction view model.</returns>
    /// <exception cref="ValidationException">
    ///     (EN) The account is not the owner's, or the request is invalid.<br />
    ///     (VI) Account không thuộc owner, hoặc request không hợp lệ.
    /// </exception>
    /// <exception cref="TransactionBeforeInitDateException">
    ///     (EN) The date is before the account's InitDate.<br />(VI) Ngày trước InitDate của account.
    /// </exception>
    /// <exception cref="BalanceLockException">
    ///     (EN) The position is in the locked region.<br />(VI) Vị trí nằm trong đoạn khóa.
    /// </exception>
    /// <exception cref="ResourceLockTimeoutException">
    ///     (EN) The account is busy.<br />(VI) Account đang bận.
    /// </exception>
    public override Task<TransactionViewModel?> CreateAsync(TransactionCreateRequest request) =>
        // Record payment already holds a transaction: join it instead of nesting one.
        _unitOfWork.HasActiveTransaction
            ? CreateUnderAccountLockAsync(request)
            : InTransactionAsync(() => CreateUnderAccountLockAsync(request));

    private async Task<TransactionViewModel?> CreateUnderAccountLockAsync(TransactionCreateRequest request)
    {
        await writeGuard.LockAccountsAsync([request.AccountId]);
        var account = await writeGuard.RequireOwnedAccountAsync(request.AccountId);
        // The system computes AvailableLimit of a card: the sent one is dropped before it is validated.
        if (account?.Type == AccountType.CreditCard) request.AvailableLimit = null;
        ValidateCreate(request);
        TransactionWriteGuard.EnsureNotBeforeInitDate(account, request.TransactionDate);

        var entity = Mapper.Map<Transaction>(request);
        // The id is the last part of the position, so it is set before the position is checked.
        entity.Id = Guid.CreateVersion7();
        entity.No ??= await writeGuard.NextNoAsync(request.AccountId, request.TransactionDate);
        await writeGuard.EnsureAfterLockAsync(entity.AccountId, entity.TransactionDate, entity.No, entity.Id);

        await _unitOfWork.Repository<Transaction, Guid>().CreateAsync(entity);
        await _unitOfWork.SaveChangesAsync();
        await writeGuard.MarkForRecalculationAsync(entity.AccountId, entity.TransactionDate);

        return Mapper.Map<TransactionViewModel>(entity);
    }

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Checks run in this order: the transaction and the target account belong to the owner, the request is valid,
    ///     the debt lock, then InitDate when the account or the business day changes, then the balance lock of the old and
    ///     the new position when the account, date or No changes. Both accounts are locked. A request
    ///     without No keeps the stored one. A transaction that holds a debt link rejects a different amount, account or
    ///     date and any deleted marker; its other fields stay editable. Every transaction keeps its stored owner; an owner
    ///     in the request is ignored. A transaction may stay on its account after that account is soft deleted, and that
    ///     account's InitDate still applies; a move needs an account that is not deleted.<br />
    ///     (VI) Thứ tự kiểm: giao dịch và account đích thuộc owner, request hợp lệ, khóa nợ, rồi InitDate khi đổi account
    ///     hoặc ngày nghiệp vụ, rồi đoạn khóa của vị trí cũ và mới khi đổi account, ngày hoặc No. Cả hai account được
    ///     khóa. Request không gửi No thì giữ No đang lưu. Giao dịch đang giữ liên
    ///     kết nợ từ chối số tiền, tài khoản hoặc ngày khác giá trị đang lưu và mọi dấu xóa; các trường còn lại vẫn sửa
    ///     được. Mọi giao dịch đều giữ owner đang lưu; owner trong request bị bỏ qua. Giao dịch được giữ nguyên account
    ///     sau khi account đó bị xóa mềm, và InitDate của account đó vẫn áp dụng; chuyển account thì account đích phải chưa
    ///     bị xóa.
    /// </remarks>
    /// <exception cref="EntityNotFoundException">
    ///     (EN) The transaction is missing or outside owner scope.<br />
    ///     (VI) Giao dịch không tồn tại hoặc ngoài phạm vi owner.
    /// </exception>
    /// <exception cref="DebtLinkedTransactionLockedException">
    ///     (EN) The request changes a locked field of a debt-linked transaction; nothing is written.<br />
    ///     (VI) Request đổi trường bị khóa của giao dịch đang gắn nợ; không ghi gì.
    /// </exception>
    /// <exception cref="BalanceLockException">
    ///     (EN) The old or the new position is in the locked region; nothing is written.<br />
    ///     (VI) Vị trí cũ hoặc mới nằm trong đoạn khóa; không ghi gì.
    /// </exception>
    public override async Task<TransactionViewModel?> UpdateAsync(Guid id, TransactionUpdateRequest request)
    {
        if (id != request.Id)
            throw new KeyNotFoundException();

        return await InTransactionAsync<TransactionViewModel?>(async () =>
        {
            // Read before the lock to learn the current account: a write made while waiting fails the save on xmin.
            var entity = await _unitOfWork.Repository<Transaction, Guid>().GetByIdAsync(id);
            if (entity == null)
            {
                logger.LogError("{UpdateAsync} Entity not found for ID: {id}", nameof(UpdateAsync), id);
                throw new EntityNotFoundException(string.Format(CoreFinanceMessages.EntityNotFoundFormat, id));
            }

            await writeGuard.LockAccountsAsync([entity.AccountId, request.AccountId]);
            // The kept account may be soft deleted: its transaction stays editable and its InitDate still applies.
            var account = await writeGuard.RequireOwnedAccountAsync(request.AccountId,
                includeDeleted: request.AccountId == entity.AccountId);
            // The system owns AvailableLimit of a card, so the sent one is replaced before it is validated: a row that
            // stays on its card keeps the stored value, a move from or to a card empties it.
            var toCard = account?.Type == AccountType.CreditCard;
            if (request.AccountId == entity.AccountId)
            {
                if (toCard) request.AvailableLimit = entity.AvailableLimit;
            }
            else if (toCard || await _unitOfWork.Repository<Account, Guid>().GetNoTrackingEntities()
                         .IgnoreQueryFilters()
                         .AnyAsync(old => old.Id == entity.AccountId && old.Type == AccountType.CreditCard))
            {
                request.AvailableLimit = null;
            }

            ValidateUpdate(request);

            // Exact comparison on purpose: any difference from the stored value, however small, is a change.
            if (entity.DebtLinkId != null && (request.SpentAmount != entity.SpentAmount
                || request.RevenueAmount != entity.RevenueAmount || request.AccountId != entity.AccountId
                || request.TransactionDate != entity.TransactionDate || request.Deleted != null))
                throw new DebtLinkedTransactionLockedException(entity.DebtLinkKind, entity.DebtLinkPermanent);

            if (request.AccountId != entity.AccountId || BusinessCalendar.DateOf(request.TransactionDate) !=
                BusinessCalendar.DateOf(entity.TransactionDate))
                TransactionWriteGuard.EnsureNotBeforeInitDate(account, request.TransactionDate);

            // Read before mapping: the request overwrites the tracked entity.
            var (oldAccountId, oldDate) = (entity.AccountId, entity.TransactionDate);
            var (oldSpent, oldRevenue, oldNo) = (entity.SpentAmount, entity.RevenueAmount, entity.No);
            var oldIncreaseCreditLimit = entity.IncreaseCreditLimit;
            Mapper.Map(request, entity);

            // Only a move is checked here: which columns a locked row may change is the rule of the trigger.
            if (entity.AccountId != oldAccountId || entity.TransactionDate != oldDate || entity.No != oldNo)
            {
                await writeGuard.EnsureAfterLockAsync(oldAccountId, oldDate, oldNo, entity.Id);
                await writeGuard.EnsureAfterLockAsync(entity.AccountId, entity.TransactionDate, entity.No, entity.Id);
            }

            if (await _unitOfWork.Repository<Transaction, Guid>().UpdateAsync(entity) == 0)
                throw new UpdateFailedException(CoreFinanceMessages.EntityUpdateFailed);

            if (entity.AccountId != oldAccountId)
            {
                await writeGuard.MarkForRecalculationAsync(oldAccountId, oldDate);
                await writeGuard.MarkForRecalculationAsync(entity.AccountId, entity.TransactionDate);
            }
            else if (entity.SpentAmount != oldSpent || entity.RevenueAmount != oldRevenue ||
                     entity.TransactionDate != oldDate || entity.No != oldNo ||
                     entity.IncreaseCreditLimit != oldIncreaseCreditLimit)
            {
                await writeGuard.MarkForRecalculationAsync(entity.AccountId,
                    entity.TransactionDate < oldDate ? entity.TransactionDate : oldDate);
            }

            return Mapper.Map<TransactionViewModel>(entity);
        });
    }

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Reads the transaction within owner scope first, then deletes under its account lock; one that holds a debt
    ///     link or is in the locked region is never deleted.<br />
    ///     (VI) Đọc giao dịch trong phạm vi owner trước, rồi xóa dưới khóa account của nó; giao dịch đang giữ liên kết nợ
    ///     hoặc nằm trong đoạn khóa không bao giờ bị xóa.
    /// </remarks>
    /// <exception cref="EntityNotFoundException">
    ///     (EN) The transaction is missing or outside owner scope.<br />
    ///     (VI) Giao dịch không tồn tại hoặc ngoài phạm vi owner.
    /// </exception>
    /// <exception cref="DebtLinkedTransactionLockedException">
    ///     (EN) The transaction holds a debt link.<br />
    ///     (VI) Giao dịch đang giữ liên kết nợ.
    /// </exception>
    /// <exception cref="BalanceLockException">
    ///     (EN) The transaction is in the locked region.<br />(VI) Giao dịch nằm trong đoạn khóa.
    /// </exception>
    public override Task<int?> DeleteSoftAsync(Guid id) => InTransactionAsync(async () =>
    {
        var entity = await _unitOfWork.Repository<Transaction, Guid>().GetByIdAsync(id)
                     ?? throw new EntityNotFoundException(string.Format(CoreFinanceMessages.EntityNotFoundFormat, id));
        ThrowIfDebtLinked(entity);
        await writeGuard.LockAccountsAsync([entity.AccountId]);
        await writeGuard.EnsureAfterLockAsync(entity.AccountId, entity.TransactionDate, entity.No, entity.Id);
        var affected = await base.DeleteSoftAsync(id);
        await writeGuard.MarkForRecalculationAsync(entity.AccountId, entity.TransactionDate);
        return affected;
    });

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Reads the transaction within owner scope first: returns 0 when it is missing or foreign, and never deletes
    ///     one that holds a debt link or is in the locked region. It deletes under the account lock.<br />
    ///     (VI) Đọc giao dịch trong phạm vi owner trước: trả 0 khi không tồn tại hoặc khác owner, và không bao giờ xóa giao
    ///     dịch đang giữ liên kết nợ hoặc nằm trong đoạn khóa. Xóa dưới khóa account.
    /// </remarks>
    /// <exception cref="DebtLinkedTransactionLockedException">
    ///     (EN) The transaction holds a debt link.<br />
    ///     (VI) Giao dịch đang giữ liên kết nợ.
    /// </exception>
    /// <exception cref="BalanceLockException">
    ///     (EN) The transaction is in the locked region.<br />(VI) Giao dịch nằm trong đoạn khóa.
    /// </exception>
    public override Task<int?> DeleteHardAsync(Guid id) => InTransactionAsync<int?>(async () =>
    {
        var entity = await _unitOfWork.Repository<Transaction, Guid>().GetByIdAsync(id);
        if (entity == null)
            return 0;
        ThrowIfDebtLinked(entity);
        await writeGuard.LockAccountsAsync([entity.AccountId]);
        await writeGuard.EnsureAfterLockAsync(entity.AccountId, entity.TransactionDate, entity.No, entity.Id);
        var affected = await base.DeleteHardAsync(id);
        await writeGuard.MarkForRecalculationAsync(entity.AccountId, entity.TransactionDate);
        return affected;
    });

    private async Task<TResult> InTransactionAsync<TResult>(Func<Task<TResult>> write)
    {
        await using var trans = await _unitOfWork.BeginTransactionAsync();
        try
        {
            var result = await write();
            await trans.CommitAsync();
            return result;
        }
        catch
        {
            await trans.RollbackAsync();
            throw;
        }
    }

    private static void ThrowIfDebtLinked(Transaction entity)
    {
        if (entity.DebtLinkId != null)
            throw new DebtLinkedTransactionLockedException(entity.DebtLinkKind, entity.DebtLinkPermanent);
    }
}