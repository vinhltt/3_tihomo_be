using AutoMapper;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Interfaces;
using CoreFinance.Application.Services.Base;
using Shared.EntityFramework.DTOs;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Contracts.Exceptions;
using Shared.EntityFramework.BaseEfModels;
using Shared.EntityFramework.EntityFrameworkUtilities;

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
    IValidator<TransactionUpdateRequest> updateValidator)
    : BaseService<Transaction, TransactionCreateRequest, TransactionUpdateRequest, TransactionViewModel, Guid>(mapper,
            unitOfWork, logger, createValidator, updateValidator),
        ITransactionService
{
    private readonly IUnitOfWork _unitOfWork = unitOfWork;

    /// <summary>
    ///     (EN) Gets a paginated list of transactions based on a filter request.<br />
    ///     (VI) Lấy danh sách giao dịch có phân trang dựa trên yêu cầu lọc.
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
    ///     (EN) Creates a new transaction with automatic balance calculation.<br />
    ///     (VI) Tạo giao dịch mới với tính toán số dư tự động.
    /// </summary>
    /// <param name="request">The transaction creation request.</param>
    /// <returns>The created transaction view model.</returns>
    public override async Task<TransactionViewModel?> CreateAsync(TransactionCreateRequest request)
    {
        ValidateCreate(request);

        //var calculatedBalance = await CalculateBalanceForTransactionAsync(
        //    request.AccountId,
        //    request.TransactionDate,
        //    request.RevenueAmount,
        //    request.SpentAmount);
        //request.Balance = calculatedBalance;

        var entity = Mapper.Map<Transaction>(request);

        await _unitOfWork.Repository<Transaction, Guid>().CreateAsync(entity);
        await _unitOfWork.SaveChangesAsync();

        // Recalculate subsequent transactions if balance was provided
        //await RecalculateSubsequentBalancesAsync(request.AccountId, request.TransactionDate);

        return Mapper.Map<TransactionViewModel>(entity);
    }

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) A transaction that holds a debt link keeps its owner and rejects a different amount, account, date or owner
    ///     and any deleted marker; its other fields stay editable.<br />
    ///     (VI) Giao dịch đang giữ liên kết nợ giữ nguyên owner và từ chối số tiền, tài khoản, ngày hoặc owner khác giá trị
    ///     đang lưu và mọi dấu xóa; các trường còn lại vẫn sửa được.
    /// </remarks>
    /// <exception cref="DebtLinkedTransactionLockedException">
    ///     (EN) The request changes a locked field of a debt-linked transaction; nothing is written.<br />
    ///     (VI) Request đổi trường bị khóa của giao dịch đang gắn nợ; không ghi gì.
    /// </exception>
    public override async Task<TransactionViewModel?> UpdateAsync(Guid id, TransactionUpdateRequest request)
    {
        if (id != request.Id)
            throw new KeyNotFoundException();
        ValidateUpdate(request);

        await using var trans = await _unitOfWork.BeginTransactionAsync();
        try
        {
            var entity = await _unitOfWork.Repository<Transaction, Guid>().GetByIdAsync(id);
            if (entity == null)
            {
                logger.LogError("{UpdateAsync} Entity not found for ID: {id}", nameof(UpdateAsync), id);
                throw new EntityNotFoundException(string.Format(CoreFinanceMessages.EntityNotFoundFormat, id));
            }

            // Exact comparison on purpose: any difference from the stored value, however small, is a change.
            if (entity.DebtLinkId != null && (request.SpentAmount != entity.SpentAmount
                || request.RevenueAmount != entity.RevenueAmount || request.AccountId != entity.AccountId
                || request.TransactionDate != entity.TransactionDate
                || (request.UserId != null && request.UserId != entity.UserId) || request.Deleted != null))
                throw new DebtLinkedTransactionLockedException(entity.DebtLinkKind, entity.DebtLinkPermanent);

            var storedUserId = entity.UserId;
            Mapper.Map(request, entity);
            // An omitted user id maps to null and would detach a debt-linked row from its owner.
            if (entity.DebtLinkId != null && request.UserId == null)
                entity.UserId = storedUserId;

            if (await _unitOfWork.Repository<Transaction, Guid>().UpdateAsync(entity) == 0)
                throw new UpdateFailedException(CoreFinanceMessages.EntityUpdateFailed);

            var result = Mapper.Map<TransactionViewModel>(entity);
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
    ///     (EN) Reads the transaction within owner scope first; one that holds a debt link is never deleted.<br />
    ///     (VI) Đọc giao dịch trong phạm vi owner trước; giao dịch đang giữ liên kết nợ không bao giờ bị xóa.
    /// </remarks>
    /// <exception cref="ArgumentNullException">
    ///     (EN) The transaction is missing or outside owner scope.<br />
    ///     (VI) Giao dịch không tồn tại hoặc ngoài phạm vi owner.
    /// </exception>
    /// <exception cref="DebtLinkedTransactionLockedException">
    ///     (EN) The transaction holds a debt link.<br />
    ///     (VI) Giao dịch đang giữ liên kết nợ.
    /// </exception>
    public override async Task<int?> DeleteSoftAsync(Guid id)
    {
        var entity = await _unitOfWork.Repository<Transaction, Guid>().GetByIdAsync(id);
        ArgumentNullException.ThrowIfNull(entity);
        ThrowIfDebtLinked(entity);
        return await base.DeleteSoftAsync(id);
    }

    /// <inheritdoc />
    /// <remarks>
    ///     (EN) Reads the transaction within owner scope first: returns 0 when it is missing or foreign, and never deletes
    ///     one that holds a debt link.<br />
    ///     (VI) Đọc giao dịch trong phạm vi owner trước: trả 0 khi không tồn tại hoặc khác owner, và không bao giờ xóa giao
    ///     dịch đang giữ liên kết nợ.
    /// </remarks>
    /// <exception cref="DebtLinkedTransactionLockedException">
    ///     (EN) The transaction holds a debt link.<br />
    ///     (VI) Giao dịch đang giữ liên kết nợ.
    /// </exception>
    public override async Task<int?> DeleteHardAsync(Guid id)
    {
        var entity = await _unitOfWork.Repository<Transaction, Guid>().GetByIdAsync(id);
        if (entity == null)
            return 0;
        ThrowIfDebtLinked(entity);
        return await base.DeleteHardAsync(id);
    }

    private static void ThrowIfDebtLinked(Transaction entity)
    {
        if (entity.DebtLinkId != null)
            throw new DebtLinkedTransactionLockedException(entity.DebtLinkKind, entity.DebtLinkPermanent);
    }

    /// <summary>
    ///     (EN) Calculates balance for a transaction based on previous transactions.<br />
    ///     (VI) Tính toán số dư cho giao dịch dựa trên các giao dịch trước đó.
    /// </summary>
    /// <param name="accountId">The account ID.</param>
    /// <param name="transactionDate">The transaction date.</param>
    /// <param name="revenueAmount">The revenue amount.</param>
    /// <param name="spentAmount">The spent amount.</param>
    /// <returns>The calculated balance or null if cannot be calculated.</returns>
    private async Task<decimal> CalculateBalanceForTransactionAsync(
        Guid accountId,
        DateTime transactionDate,
        decimal revenueAmount,
        decimal spentAmount)
    {
        try
        {
            // Find the most recent transaction before the current transaction date for the same account
            var previousTransaction = await _unitOfWork.Repository<Transaction, Guid>()
                .GetNoTrackingEntities()
                .Where(t => t.AccountId == accountId && t.TransactionDate < transactionDate)
                .OrderByDescending(t => t.TransactionDate)
                .FirstOrDefaultAsync();

            if (previousTransaction == null)
            {
                logger.LogWarning("No previous transaction with balance found for account {AccountId}", accountId);
                return 0;
            }

            // Calculate new balance: previous balance + revenue - spent
            var calculatedBalance = previousTransaction.Balance + revenueAmount - spentAmount;

            logger.LogInformation("Balance calculated for account {AccountId}: {Balance}", accountId,
                calculatedBalance);
            return calculatedBalance;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error calculating balance for account {AccountId}", accountId);
            return 0;
        }
    }

    /// <summary>
    ///     (EN) Recalculates balances for all transactions after a given date for an account.<br />
    ///     (VI) Tính lại số dư cho tất cả giao dịch sau một ngày nhất định của tài khoản.
    /// </summary>
    /// <param name="accountId">The account ID.</param>
    /// <param name="fromDate">The date from which to recalculate.</param>
    private async Task RecalculateSubsequentBalancesAsync(Guid accountId, DateTime fromDate)
    {
        var subsequentTransactions = await _unitOfWork.Repository<Transaction, Guid>()
            .GetNoTrackingEntities()
            .Where(t => t.AccountId == accountId && t.TransactionDate > fromDate)
            .OrderBy(t => t.TransactionDate)
            .ToListAsync();

        foreach (var transaction in subsequentTransactions)
        {
            var calculatedBalance = await CalculateBalanceForTransactionAsync(
                accountId,
                transaction.TransactionDate,
                transaction.RevenueAmount,
                transaction.SpentAmount);
            // Update the transaction entity directly
            var entityToUpdate = await _unitOfWork.Repository<Transaction, Guid>().GetByIdAsync(transaction.Id);
            if (entityToUpdate == null)
                continue;
            entityToUpdate.Balance = calculatedBalance;
            await _unitOfWork.Repository<Transaction, Guid>().UpdateAsync(entityToUpdate);
        }

        await _unitOfWork.SaveChangesAsync();
    }
}