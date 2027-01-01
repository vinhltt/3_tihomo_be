using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoMapper;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Interfaces;
using CoreFinance.Application.Utilities;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CoreFinance.Application.Services;

/// <inheritdoc />
public class TransactionBulkService(
    IMapper mapper,
    IUnitOfWork unitOfWork,
    IValidator<TransactionBulkCreateRequest> batchValidator,
    IValidator<TransactionCreateRequest> rowValidator,
    TransactionWriteGuard writeGuard) : ITransactionBulkService
{
    private const string IdempotencyKeyIndex = "ux_idempotency_records_user_source_key";

    // Own options: a change of the API options must not change stored hashes. Leaving nulls out keeps the hash of a
    // stored batch when an optional field is added later.
    private static readonly JsonSerializerOptions HashOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new PlainDecimalConverter() }
    };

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
        // Two sends of one key to different accounts share no lock: only the unique index stops the second record.
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
               { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: IdempotencyKeyIndex })
        {
            await transaction.RollbackAsync();
            throw new IdempotencyKeyReusedException();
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
        Normalize(request);
        string? requestHash = null;
        if (request.IdempotencyKey is { } key)
        {
            requestHash = HashOf(request);
            var record = await unitOfWork.Repository<IdempotencyRecord, Guid>().GetNoTrackingEntities()
                .SingleOrDefaultAsync(candidate =>
                    candidate.Source == request.Source && candidate.IdempotencyKey == key);
            if (record != null)
            {
                // A value that could not be read left its field empty, so the hash alone could match by mistake.
                if (record.AccountId != accountId || record.RequestHash != requestHash || request.ReadErrors.Count > 0)
                    throw new IdempotencyKeyReusedException();
                return new TransactionBulkCreateResponse { Ids = [.. record.TransactionIds] };
            }
        }

        // The system computes AvailableLimit of a card. It is dropped after the hash, which covers the content as sent,
        // and before the rows are validated.
        if (account.Type == AccountType.CreditCard)
            foreach (var row in request.Items.OfType<TransactionCreateRequest>())
                row.AvailableLimit = null;

        // Checks against the state of the account come after the key lookup: a resend must not run them again.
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
            // The id is the last part of the position, so it is set before the position is checked.
            entity.Id = Guid.CreateVersion7();
            nextNumbers[day] = number + 1;
        }

        await writeGuard.EnsureRowsAfterLockAsync(account, entities);
        await unitOfWork.Repository<Transaction, Guid>().CreateAsync(entities);
        await writeGuard.MarkForRecalculationAsync(accountId, entities.Min(entity => entity.TransactionDate));

        var ids = entities.Select(entity => entity.Id).ToList();
        if (request.IdempotencyKey != null)
            await unitOfWork.Repository<IdempotencyRecord, Guid>().CreateAsync(new IdempotencyRecord
            {
                Source = request.Source,
                IdempotencyKey = request.IdempotencyKey,
                AccountId = accountId,
                RequestHash = requestHash!,
                TransactionIds = [.. ids]
            });

        return new TransactionBulkCreateResponse { Ids = ids };
    }

    // Values that are ignored or read the same way must not change the content: an empty account of a row is the account
    // of the batch, the server sets UserId (from the token) and No, and a date is stored without its kind.
    private static void Normalize(TransactionBulkCreateRequest request)
    {
        foreach (var row in request.Items.OfType<TransactionCreateRequest>())
        {
            if (row.AccountId == Guid.Empty) row.AccountId = request.AccountId;
            row.UserId = null;
            row.No = null;
            row.TransactionDate = DateTime.SpecifyKind(row.TransactionDate, DateTimeKind.Unspecified);
        }
    }

    // SHA-256 of the account and the normalized rows in their order, as 64 hex characters.
    private static string HashOf(TransactionBulkCreateRequest request) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { request.AccountId, request.Items }, HashOptions)));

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

    // Writes 10, 10.0 and 10.00 the same way: a decimal keeps its trailing zeros, but they are the same amount.
    private sealed class PlainDecimalConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetDecimal();

        // Dividing by a one with the largest scale drops the trailing zeros and keeps the value.
        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value / 1.0000000000000000000000000000m);
    }
}
