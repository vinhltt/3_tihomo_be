using System.Globalization;
using System.Text.RegularExpressions;
using CoreFinance.Api.Middleware;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Interfaces;
using CoreFinance.Application.Utilities;
using CoreFinance.Contracts.Messages;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using CoreFinance.Infrastructure;
using FluentValidation;
using FluentValidation.Results;
using Npgsql;

namespace CoreFinance.Api.Consumers;

/// <summary>
///     (EN) Writes one upload message as one batch of the owner of the message, through the bulk create of
///     transactions, and turns every failure into an <see cref="ImportBatchException" />.<br />
///     (VI) Ghi một message upload thành một lô của owner trong message, qua đường tạo lô giao dịch, và đổi mọi lỗi
///     thành <see cref="ImportBatchException" />.
/// </summary>
/// <param name="scopeFactory">
///     (EN) Creates the scope of one attempt.<br />
///     (VI) Tạo scope cho một lần thử.
/// </param>
public sealed partial class ImportBatchProcessor(IServiceScopeFactory scopeFactory)
{
    // A constant, not the file name: it is part of the content hash, which a renamed file must not change.
    private const string ImportSource = "queue-import";

    /// <summary>
    ///     (EN) Writes the batch of a message, or finds it written under its BatchId.<br />
    ///     (VI) Ghi lô của message, hoặc tìm thấy lô đã ghi theo BatchId của nó.
    /// </summary>
    /// <param name="message">(EN) The upload message.<br />(VI) Message upload.</param>
    /// <param name="cancellationToken">
    ///     (EN) The token of the delivery, cancelled when the host stops.<br />
    ///     (VI) Token của lượt giao message, bị hủy khi host dừng.
    /// </param>
    /// <returns>(EN) The number of rows of the batch.<br />(VI) Số dòng của lô.</returns>
    /// <exception cref="ImportBatchException">
    ///     (EN) The batch was not written.<br />(VI) Lô không được ghi.
    /// </exception>
    public async Task<int> ProcessAsync(UploadTransactionDataMessage message, CancellationToken cancellationToken)
    {
        if (message.OwnerId is not { } ownerId || ownerId == Guid.Empty
            || message.AccountId is not { } accountId || accountId == Guid.Empty
            || message.BatchId is not { } batchId || batchId == Guid.Empty
            // An explicit null in JSON replaces the empty list of the contract.
            || message.TransactionData is null)
            throw Rejected(CoreFinanceErrorCodes.InvalidRequest);

        try
        {
            var request = ToRequest(message, accountId, batchId);
            await using var scope = scopeFactory.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<CurrentUserContext>().InitializeBackgroundOwner(ownerId);
            var response = await scope.ServiceProvider.GetRequiredService<ITransactionBulkService>()
                .CreateAsync(request);
            return response.Ids.Count;
        }
        // A stopping host refuses no batch: unwrapped, the cancellation leaves the message to be delivered again.
        catch (Exception exception) when (exception is not OperationCanceledException
                                          || !cancellationToken.IsCancellationRequested)
        {
            var refusal = Classify(exception);
            throw new ImportBatchException(refusal.Code, refusal.RowIndexes, refusal.IsTransient)
            {
                ErrorType = exception.GetErrorType()
            };
        }
    }

    // Only converts values: the limits of amounts, texts and the number of rows stay with the validators of the service.
    private static TransactionBulkCreateRequest ToRequest(UploadTransactionDataMessage message, Guid accountId,
        Guid batchId)
    {
        var errors = new List<ValidationFailure>();
        var items = new List<TransactionCreateRequest?>(message.TransactionData.Count);
        for (var index = 0; index < message.TransactionData.Count; index++)
        {
            // A null row is reported by the service.
            if (message.TransactionData[index] is not { } row)
            {
                items.Add(null);
                continue;
            }

            // The first day of the calendar is what a sender without a date writes, and has no UTC form.
            var date = row.TransactionDate >= DateTime.MinValue + BusinessCalendar.Offset
                ? row.TransactionDate
                : null;
            if (date == null) Unreadable(nameof(TransactionCreateRequest.TransactionDate));
            if (row.RevenueAmount is null or 0 && row.SpentAmount is null or 0)
                Unreadable(nameof(TransactionCreateRequest.SpentAmount));

            items.Add(new TransactionCreateRequest
            {
                TransactionDate = date is { } value ? ToUtc(value) : default,
                Description = row.Description,
                TransactionCode = row.Reference,
                RevenueAmount = row.RevenueAmount ?? 0,
                SpentAmount = row.SpentAmount ?? 0,
                CategoryType = row.RevenueAmount > 0 ? CategoryType.Income : CategoryType.Expense,
                ImportFrom = ImportSource
            });

            void Unreadable(string property) => errors.Add(new ValidationFailure(
                $"{nameof(TransactionBulkCreateRequest.Items)}[{index}].{property}",
                CoreFinanceMessages.TransactionBulkRowInvalid));
        }

        return new TransactionBulkCreateRequest
        {
            AccountId = accountId,
            Items = items,
            ReadErrors = errors,
            IdempotencyKey = batchId.ToString(),
            Source = IdempotencySource.Message
        };
    }

    // Stored dates are UTC; a date without a zone is the clock time of the statement, UTC+7.
    private static DateTime ToUtc(DateTime date) => date.Kind switch
    {
        DateTimeKind.Utc => date,
        DateTimeKind.Local => date.ToUniversalTime(),
        _ => DateTime.SpecifyKind(date - BusinessCalendar.Offset, DateTimeKind.Utc)
    };

    private static ImportBatchException Classify(Exception exception) => exception switch
    {
        // Only the owned-account check names the account of the batch; a row reports "Items[i].AccountId".
        ValidationException validation when validation.Errors.Any(error =>
                error.PropertyName == nameof(TransactionBulkCreateRequest.AccountId)) =>
            Rejected(CoreFinanceErrorCodes.AccountNotFound),
        ValidationException validation => Rejected(CoreFinanceErrorCodes.InvalidRequest, RowIndexesOf(validation)),
        TransactionBeforeInitDateException early =>
            Rejected(CoreFinanceErrorCodes.TransactionBeforeInitDate, early.RowIndexes),
        IdempotencyKeyReusedException => Rejected(CoreFinanceErrorCodes.IdempotencyKeyReused),
        _ => Failed(exception)
    };

    private static ImportBatchException Failed(Exception exception)
    {
        // The provider and EF Core wrap these errors, so every level is looked at.
        for (var current = exception; current != null; current = current.InnerException)
        {
            // A refusal of the lock triggers holds the PostgreSQL error inside, so it is matched before that error.
            if (current is BalanceLockException locked)
                return Rejected(locked.Code, locked.RowIndexes);
            if (current is ResourceLockTimeoutException)
                return new ImportBatchException(CoreFinanceErrorCodes.AccountBusy, [], true);
            if (IsLostConnection(current))
                return new ImportBatchException(CoreFinanceErrorCodes.PersistenceError, [], true);
        }

        return Rejected(CoreFinanceErrorCodes.PersistenceError);
    }

    // A server error is about the connection only with these states; any other one fails again on a retry.
    private static bool IsLostConnection(Exception exception) => exception switch
    {
        PostgresException postgres => postgres.SqlState is PostgresErrorCodes.ConnectionException
            or PostgresErrorCodes.ConnectionDoesNotExist or PostgresErrorCodes.ConnectionFailure
            or PostgresErrorCodes.SqlClientUnableToEstablishSqlConnection
            or PostgresErrorCodes.SqlServerRejectedEstablishmentOfSqlConnection
            or PostgresErrorCodes.TransactionResolutionUnknown or PostgresErrorCodes.TooManyConnections
            or PostgresErrorCodes.AdminShutdown or PostgresErrorCodes.CrashShutdown
            or PostgresErrorCodes.CannotConnectNow,
        // Without a server answer: a socket, stream or timeout error.
        NpgsqlException npgsql => npgsql.IsTransient,
        _ => false
    };

    private static ImportBatchException Rejected(string code, IReadOnlyList<int>? rowIndexes = null) =>
        new(code, rowIndexes ?? [], false);

    private static List<int> RowIndexesOf(ValidationException exception) => exception.Errors
        .Select(error => RowPath().Match(error.PropertyName))
        .Where(match => match.Success)
        .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
        .Distinct()
        .Order()
        .ToList();

    [GeneratedRegex(@"^Items\[(\d+)\]")]
    private static partial Regex RowPath();
}
