using CoreFinance.Api.Middleware;
using CoreFinance.Application.Configuration;
using CoreFinance.Application.Interfaces;
using CoreFinance.Domain.BaseRepositories.Systems;
using CoreFinance.Domain.UnitOfWorks;
using CoreFinance.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoreFinance.Api.BackgroundServices;

/// <summary>
///     (EN) Recalculates the balances of marked accounts of every owner, asking for due marks every two seconds. Accounts
///     run one after another, each in its own owner scope and transaction, so one failure never blocks the rest.<br />
///     (VI) Tính lại số dư của các account được đánh dấu của mọi owner, hỏi dấu đến hạn mỗi hai giây. Các account chạy lần
///     lượt, mỗi account một scope có owner và transaction riêng, lỗi của một account không chặn phần còn lại.
/// </summary>
public class BalanceRecalculationWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IOptions<BalanceRecalculationSettings> settings,
    ILogger<BalanceRecalculationWorker> logger) : BackgroundService
{
    private const int BatchSize = 100;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Value.Enabled)
        {
            logger.LogInformation("Balance recalculation job is disabled");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // An unhandled exception would stop the whole host (BackgroundServiceExceptionBehavior.StopHost).
                logger.LogError("Balance recalculation pass failed - ErrorType: {ErrorType} - StackTrace: {StackTrace}",
                    ex.GetErrorType(), ex.StackTrace);
            }

            await Task.Delay(PollInterval, timeProvider, stoppingToken);
        }
    }

    /// <summary>
    ///     (EN) One pass over at most 100 due accounts, the earliest due first. A failed account is recorded on its mark
    ///     and an account whose lock is busy is left for a later pass; neither is thrown.<br />
    ///     (VI) Một lượt qua tối đa 100 account đến hạn, đến hạn sớm nhất trước. Account lỗi được ghi nhận vào dấu, account
    ///     đang bị khóa được để lại cho lượt sau; cả hai đều không ném lỗi ra ngoài.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        List<DueBalanceRecalculation> due;
        await using (var catalogueScope = scopeFactory.CreateAsyncScope())
        {
            due = await catalogueScope.ServiceProvider.GetRequiredService<IBalanceRecalculationSystemRepository>()
                .GetDueRecalculations(timeProvider.GetUtcNow().UtcDateTime)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
        }

        foreach (var mark in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RunAsOwnerAsync(mark.OwnerId,
                    service => service.RecalculateAsync(mark.AccountId, mark.DueAt, cancellationToken));
            }
            catch (ResourceLockTimeoutException)
            {
                // Not a failure: the mark keeps its due time, so a later pass runs it.
                logger.LogInformation("Balance recalculation skipped busy account {AccountId}", mark.AccountId);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(
                    "Balance recalculation failed for account {AccountId} - ErrorType: {ErrorType} - StackTrace: {StackTrace}",
                    mark.AccountId, ex.GetErrorType(), ex.StackTrace);
                await RecordFailureAsync(mark, cancellationToken);
            }
        }
    }

    // A new scope and transaction: the failed ones cannot be used any more.
    private async Task RecordFailureAsync(DueBalanceRecalculation mark, CancellationToken cancellationToken)
    {
        try
        {
            await RunAsOwnerAsync(mark.OwnerId,
                service => service.RecordFailureAsync(mark.AccountId, mark.DueAt, cancellationToken));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // The mark stays due, so the next pass runs the account again.
            logger.LogError(
                "Balance recalculation could not record the failure of account {AccountId} - ErrorType: {ErrorType} - StackTrace: {StackTrace}",
                mark.AccountId, ex.GetErrorType(), ex.StackTrace);
        }
    }

    private async Task RunAsOwnerAsync(Guid ownerId, Func<IBalanceRecalculationService, Task> run)
    {
        await using var ownerScope = scopeFactory.CreateAsyncScope();
        ownerScope.ServiceProvider.GetRequiredService<CurrentUserContext>().InitializeBackgroundOwner(ownerId);
        await run(ownerScope.ServiceProvider.GetRequiredService<IBalanceRecalculationService>());
    }
}
