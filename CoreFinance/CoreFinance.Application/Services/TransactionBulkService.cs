using AutoMapper;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Interfaces;
using CoreFinance.Application.Utilities;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;
using FluentValidation.Results;

namespace CoreFinance.Application.Services;

/// <inheritdoc />
public class TransactionBulkService(
    IMapper mapper,
    IUnitOfWork unitOfWork,
    IValidator<TransactionBulkCreateRequest> batchValidator,
    IValidator<TransactionCreateRequest> rowValidator,
    TransactionWriteGuard writeGuard) : ITransactionBulkService
{
    /// <inheritdoc />
    public async Task<TransactionBulkCreateResponse> CreateAsync(TransactionBulkCreateRequest request)
    {
        await batchValidator.ValidateAndThrowAsync(request);

        await using var transaction = await unitOfWork.BeginTransactionAsync();
        try
        {
            var response = await CreateUnderAccountLockAsync(request);
            await transaction.CommitAsync();
            return response;
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    private async Task<TransactionBulkCreateResponse> CreateUnderAccountLockAsync(TransactionBulkCreateRequest request)
    {
        var accountId = request.AccountId;
        await writeGuard.LockAccountsAsync([accountId]);
        // The guard leaves an empty id to input validation; here it is the same error as a missing account.
        var account = await writeGuard.RequireOwnedAccountAsync(accountId)
                      ?? throw new ValidationException([
                          new ValidationFailure(nameof(request.AccountId), CoreFinanceMessages.AccountNotFound)
                      ]);
        var rows = ValidateRows(request);
        EnsureNotBeforeInitDate(account, rows);

        var entities = mapper.Map<List<Transaction>>(rows);
        var nextNumbers = new Dictionary<DateOnly, double>();
        foreach (var entity in entities)
        {
            var day = BusinessCalendar.DateOf(entity.TransactionDate);
            if (!nextNumbers.TryGetValue(day, out var number))
                number = await writeGuard.NextNoAsync(accountId, entity.TransactionDate);
            entity.No = number;
            entity.UserId = null; // The repository sets the owner.
            nextNumbers[day] = number + 1;
        }

        await unitOfWork.Repository<Transaction, Guid>().CreateAsync(entities);
        await writeGuard.MarkForRecalculationAsync(accountId, entities.Min(entity => entity.TransactionDate));

        return new TransactionBulkCreateResponse { Ids = entities.Select(entity => entity.Id).ToList() };
    }

    // Every row error of the batch in one exception; a value that could not be read reports only that.
    private List<TransactionCreateRequest> ValidateRows(TransactionBulkCreateRequest request)
    {
        var errors = request.ReadErrors.ToList();
        var unreadable = errors.Select(error => error.PropertyName).ToHashSet();
        var rows = new List<TransactionCreateRequest>(request.Items.Count);

        for (var index = 0; index < request.Items.Count; index++)
        {
            var path = $"{nameof(request.Items)}[{index}]";
            if (request.Items[index] is not { } row)
            {
                Add(path, CoreFinanceMessages.TransactionBulkRowInvalid);
                continue;
            }

            if (row.AccountId == Guid.Empty) row.AccountId = request.AccountId;
            foreach (var failure in rowValidator.Validate(row).Errors)
                Add($"{path}.{failure.PropertyName}", failure.ErrorMessage);
            if (row.AccountId != request.AccountId)
                Add($"{path}.{nameof(row.AccountId)}", CoreFinanceMessages.TransactionBulkRowAccountMismatch);
            rows.Add(row);
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        return rows;

        void Add(string propertyName, string message)
        {
            if (!unreadable.Contains(propertyName)) errors.Add(new ValidationFailure(propertyName, message));
        }
    }

    private static void EnsureNotBeforeInitDate(Account account, List<TransactionCreateRequest> rows)
    {
        if (account.InitDate is not { } initDate) return;
        var early = rows.Select((row, index) => (row, index))
            .Where(item => BusinessCalendar.DateOf(item.row.TransactionDate) < initDate)
            .Select(item => item.index)
            .ToList();
        if (early.Count > 0) throw new TransactionBeforeInitDateException(initDate, early);
    }
}
