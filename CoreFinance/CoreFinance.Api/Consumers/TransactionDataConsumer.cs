using CoreFinance.Api.Configuration;
using CoreFinance.Api.Middleware;
using CoreFinance.Contracts.Messages;
using CoreFinance.Domain.Constants;
using MassTransit;
using Microsoft.Extensions.Options;
using SerilogContext = Serilog.Context;

namespace CoreFinance.Api.Consumers;

/// <summary>
///     Consumer for handling transaction data uploaded from Excel files
///     Consumer để xử lý dữ liệu transaction upload từ Excel files
/// </summary>
public class TransactionDataConsumer(
    ILogger<TransactionDataConsumer> logger,
    IOptions<ImportPersistenceSettings> importPersistence,
    ImportBatchProcessor importBatchProcessor)
    : IConsumer<UploadTransactionDataMessage>
{
    /// <summary>
    ///     Process uploaded transaction data from Excel file
    ///     Xử lý dữ liệu transaction upload từ Excel file
    /// </summary>
    public async Task Consume(ConsumeContext<UploadTransactionDataMessage> context)
    {
        var message = context.Message;
        var startTime = DateTime.UtcNow;

        // Add correlation context for all logs in this consumer
        using (SerilogContext.LogContext.PushProperty("CorrelationId", message.CorrelationId))
        using (SerilogContext.LogContext.PushProperty("MessageType", nameof(UploadTransactionDataMessage)))
        using (SerilogContext.LogContext.PushProperty("ConsumerType", nameof(TransactionDataConsumer)))
        {
            // A message with neither AccountId nor BatchId only extracts, with or without OwnerId.
            if (importPersistence.Value.Enabled && (message.AccountId != null || message.BatchId != null))
            {
                await PersistAsync(context);
                return;
            }

            logger.LogInformation(
                "Message received - CorrelationId: {CorrelationId}, TransactionCount: {Count}, ReceivedAt: {ReceivedAt}",
                message.CorrelationId, message.TransactionData.Count, startTime);

            try
            {
                // Process transactions with detailed metrics
                var result = await ProcessTransactionBatch(message, context);

                var duration = DateTime.UtcNow - startTime;
                logger.LogInformation(
                    "Message processing completed - CorrelationId: {CorrelationId}, ProcessedCount: {ProcessedCount}, FailedCount: {FailedCount}, Duration: {DurationMs}ms",
                    message.CorrelationId, result.ProcessedCount, result.FailedCount, duration.TotalMilliseconds);
                if (result.FailedCount > 0)
                    logger.LogWarning(
                        "Some transactions failed processing - CorrelationId: {CorrelationId}, FailedCount: {FailedCount}",
                        message.CorrelationId, result.FailedCount);
            }
            catch (Exception ex)
            {
                var duration = DateTime.UtcNow - startTime;
                logger.LogError(
                    "Critical error processing message - CorrelationId: {CorrelationId}, Duration: {DurationMs}ms, ErrorType: {ErrorType}, StackTrace: {StackTrace}",
                    message.CorrelationId, duration.TotalMilliseconds, ex.GetErrorType(), ex.StackTrace);
                throw;
            }
        }
    }

    /// <summary>
    ///     (EN) Writes the batch of the message and answers the sender once: with the number of rows, or with the code of
    ///     the refusal when it is final or the last retry failed.<br />
    ///     (VI) Ghi lô của message và trả lời bên gửi một lần: số dòng, hoặc mã lỗi khi bị từ chối hẳn hay lần thử cuối
    ///     cũng lỗi.
    /// </summary>
    private async Task PersistAsync(ConsumeContext<UploadTransactionDataMessage> context)
    {
        var message = context.Message;
        var result = new TransactionProcessedMessage
        {
            CorrelationId = message.CorrelationId,
            BatchId = message.BatchId,
            RunId = message.RunId
        };

        try
        {
            result.ProcessedCount = await importBatchProcessor.ProcessAsync(message, context.CancellationToken);
            result.Success = true;
        }
        catch (ImportBatchException refusal)
        {
            var isFinal = !refusal.IsTransient ||
                          context.GetRetryAttempt() >= TransactionDataConsumerDefinition.RetryLimit;
            logger.Log(isFinal ? LogLevel.Error : LogLevel.Warning,
                "Import batch not written - CorrelationId: {CorrelationId}, Code: {Code}, ErrorType: {ErrorType}, RowIndexes: {RowIndexes}",
                message.CorrelationId, refusal.Code, refusal.ErrorType, refusal.RowIndexes);
            if (isFinal)
            {
                result.FailedCount = message.TransactionData?.Count ?? 0;
                result.ErrorCode = refusal.Code;
                result.Errors = [refusal.Code];
                result.FailedRowIndexes = [.. refusal.RowIndexes];
                await PublishResultAsync(context, result,
                    new ImportBatchException(refusal.Code, refusal.RowIndexes, true));
            }

            throw;
        }

        // The batch is committed: a retry finds it under its BatchId and only publishes the result again.
        await PublishResultAsync(context, result,
            new ImportBatchException(CoreFinanceErrorCodes.PersistenceError, [], true));
        logger.LogInformation(
            "Import batch written - CorrelationId: {CorrelationId}, ProcessedCount: {ProcessedCount}",
            message.CorrelationId, result.ProcessedCount);
    }

    // A lost broker is transient: the message is tried again, and the error queue keeps a code and not the publish error.
    private async Task PublishResultAsync(ConsumeContext<UploadTransactionDataMessage> context,
        TransactionProcessedMessage result, ImportBatchException publishFailure)
    {
        result.ProcessedAt = DateTime.UtcNow;
        try
        {
            await context.Publish(result);
        }
        catch (Exception exception) when (!context.CancellationToken.IsCancellationRequested)
        {
            logger.LogError(
                "Import result not published - CorrelationId: {CorrelationId}, Code: {Code}, ErrorType: {ErrorType}",
                result.CorrelationId, publishFailure.Code, exception.GetErrorType());
            throw publishFailure;
        }
    }

    /// <summary>
    ///     Process batch of transactions with metrics tracking
    ///     Xử lý batch transactions với metrics tracking
    /// </summary>
    private async Task<ProcessingResult> ProcessTransactionBatch(UploadTransactionDataMessage message,
        ConsumeContext<UploadTransactionDataMessage> context)
    {
        var processedCount = 0;
        var failedCount = 0;
        var errors = new List<string>();
        logger.LogDebug("Starting batch processing - CorrelationId: {CorrelationId}, BatchSize: {BatchSize}",
            message.CorrelationId, message.TransactionData.Count);

        // Logs identify a row by its 1-based position, never by its content.
        var rowNumber = 0;
        foreach (var transactionRow in message.TransactionData)
        {
            rowNumber++;
            try
            {
                // Stub processing logic - validate and process transaction
                await ProcessTransactionRow(transactionRow, message.CorrelationId);
                processedCount++;

                logger.LogTrace(
                    "Transaction processed - RowNumber: {RowNumber}, CorrelationId: {CorrelationId}",
                    rowNumber, message.CorrelationId);
            }
            catch (Exception ex)
            {
                failedCount++;
                var error = $"Failed to process transaction {transactionRow.Description}: {ex.Message}";
                errors.Add(error);

                logger.LogError(
                    "Transaction processing failed - RowNumber: {RowNumber}, CorrelationId: {CorrelationId}, ErrorType: {ErrorType}, StackTrace: {StackTrace}",
                    rowNumber, message.CorrelationId, ex.GetErrorType(), ex.StackTrace);
            }
        }

        // Send response message
        var responseMessage = new TransactionProcessedMessage
        {
            CorrelationId = message.CorrelationId,
            Success = failedCount == 0,
            ProcessedCount = processedCount,
            FailedCount = failedCount,
            Errors = errors,
            ProcessedAt = DateTime.UtcNow
        };

        await context.Publish(responseMessage);

        return new ProcessingResult
        {
            ProcessedCount = processedCount,
            FailedCount = failedCount,
            Errors = errors
        };
    }

    /// <summary>
    ///     Process individual transaction row (stub implementation)
    ///     Xử lý từng row transaction (stub implementation)
    /// </summary>
    private async Task ProcessTransactionRow(TransactionDataRow row, Guid correlationId)
    {
        // Stub implementation - simulate validation and processing

        // Validate transaction data
        if (string.IsNullOrWhiteSpace(row.Description))
            throw new ArgumentException("Transaction description is required");

        if (row.Amount == 0) throw new ArgumentException("Transaction amount cannot be zero");

        if (!row.TransactionDate.HasValue) throw new ArgumentException("Transaction date is required");

        // Simulate database operation delay
        await Task.Delay(10);
        // 10ms simulated processing time
        // Log successful processing
        logger.LogDebug(
            "Successfully validated and processed transaction for correlation ID {CorrelationId}",
            correlationId); // In real implementation, this would:
        // 1. Save transaction to database
        // 2. Update account balances
        // 3. Apply business rules
        // 4. Trigger other domain events
    }
}

/// <summary>
///     Result of processing a batch of transactions
///     Kết quả xử lý batch transactions
/// </summary>
public class ProcessingResult
{
    public int ProcessedCount { get; set; }
    public int FailedCount { get; set; }
    public List<string> Errors { get; set; } = new();
}