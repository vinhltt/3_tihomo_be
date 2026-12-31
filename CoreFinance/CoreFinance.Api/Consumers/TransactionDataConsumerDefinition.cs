using CoreFinance.Contracts.Messages;
using MassTransit;
using MassTransit.Middleware;

namespace CoreFinance.Api.Consumers;

/// <summary>
///     (EN) How upload messages are consumed: the messages of one account one at a time, and every error tried again
///     except a batch that is refused for good.<br />
///     (VI) Cách đọc message upload: message của cùng account từng cái một, và lỗi nào cũng được thử lại trừ lô bị từ
///     chối hẳn.
/// </summary>
public class TransactionDataConsumerDefinition : ConsumerDefinition<TransactionDataConsumer>
{
    /// <summary>
    ///     (EN) How many times a message is tried again after its first attempt.<br />
    ///     (VI) Số lần thử lại một message sau lần đầu.
    /// </summary>
    public const int RetryLimit = 5;

    private const int PartitionCount = 256;

    // Unacknowledged messages of the queue, the ones waiting for their account included. A file is split into messages
    // of up to 500 rows, so 64 is more than one file sends (32,000 rows): the backlog of one account still leaves room
    // for the messages of other accounts, and no more than 64 writes run at once.
    private const int PrefetchCount = 64;

    /// <summary>
    ///     (EN) How fast the delay between retries grows. Only tests set it, to keep them short.<br />
    ///     (VI) Độ tăng của khoảng chờ giữa các lần thử lại. Chỉ test đặt giá trị này, để chạy nhanh.
    /// </summary>
    public TimeSpan RetryDelta { get; init; } = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    protected override void ConfigureConsumer(IReceiveEndpointConfigurator endpointConfigurator,
        IConsumerConfigurator<TransactionDataConsumer> consumerConfigurator, IRegistrationContext context)
    {
        endpointConfigurator.PrefetchCount = PrefetchCount;
        var partitioner = new Partitioner(PartitionCount, new Murmur3UnsafeHashGenerator());
        consumerConfigurator.Message<UploadTransactionDataMessage>(message =>
        {
            // The partitioner comes first, so a message keeps its turn while it is retried.
            message.UsePartitioner(partitioner,
                consumeContext => consumeContext.Message.AccountId ?? consumeContext.Message.CorrelationId);
            message.UseMessageRetry(retry =>
            {
                retry.Exponential(RetryLimit, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60), RetryDelta);
                retry.Ignore<ImportBatchException>(exception => !exception.IsTransient);
            });
        });
    }
}
