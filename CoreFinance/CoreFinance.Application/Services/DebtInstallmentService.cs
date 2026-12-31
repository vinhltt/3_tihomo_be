using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Application.Exceptions;
using CoreFinance.Application.Interfaces;
using CoreFinance.Application.Utilities;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.Enums;
using CoreFinance.Domain.UnitOfWorks;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shared.EntityFramework.BaseEfModels;
using InstallmentResult = CoreFinance.Application.DTOs.DebtIntegration.DebtIntegrationResult<CoreFinance.Application.DTOs.DebtIntegration.DebtInstallmentResponse>;
using Outcome = CoreFinance.Application.Enums.ExpectedTransactionActionOutcome;
using ScheduleResult = CoreFinance.Application.DTOs.DebtIntegration.DebtIntegrationResult<CoreFinance.Application.DTOs.DebtIntegration.DebtScheduleResponse>;

namespace CoreFinance.Application.Services;

/// <inheritdoc />
public class DebtInstallmentService(
    IUnitOfWork unitOfWork,
    IValidator<DebtScheduleRequest> scheduleValidator,
    IValidator<DebtInstallmentAdjustRequest> adjustValidator,
    IValidator<DebtLabelsRequest> labelsValidator,
    ILogger<DebtInstallmentService> logger) : IDebtInstallmentService
{
    private IBaseRepository<ExpectedTransaction, Guid> Installments => unitOfWork.Repository<ExpectedTransaction, Guid>();

    /// <inheritdoc />
    public Task<DebtIntegrationResult<bool>> SettleAsync(Guid debtId, CancellationToken cancellationToken = default)
    {
        return unitOfWork.ExecuteDebtWriteAsync(logger, debtId, async () =>
        {
            await unitOfWork.CancelPendingInstallmentsAsync(debtId, bySettlement: true, cancellationToken);
            return DebtIntegrationResult<bool>.Success(true);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<DebtIntegrationResult<bool>> RestoreAsync(Guid debtId, CancellationToken cancellationToken = default)
    {
        return unitOfWork.ExecuteDebtWriteAsync(logger, debtId, async () =>
        {
            var marked = await Installments.GetQueryableTable()
                .Where(i => i.DebtId == debtId && i.CancelledBySettlement).ToListAsync(cancellationToken);
            foreach (var installment in marked)
            {
                installment.Status = ExpectedTransactionStatus.Pending;
                installment.CancelledBySettlement = false;
                installment.ProcessedAt = null;
                installment.Stamp();
            }

            return DebtIntegrationResult<bool>.Success(true);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DebtIntegrationResult<bool>> UpdateLabelsAsync(Guid debtId, DebtLabelsRequest request,
        CancellationToken cancellationToken = default)
    {
        labelsValidator.ValidateAndThrow(request);
        return await unitOfWork.ExecuteDebtWriteAsync(logger, debtId, async () =>
        {
            var outdated = await Installments.GetQueryableTable()
                .Where(i => i.DebtId == debtId
                            && (i.Status == ExpectedTransactionStatus.Pending || i.CancelledBySettlement)
                            && (i.DebtName != request.DebtName || i.DebtCounterparty != request.DebtCounterparty))
                .ToListAsync(cancellationToken);
            foreach (var installment in outdated)
            {
                installment.DebtName = request.DebtName;
                installment.DebtCounterparty = request.DebtCounterparty;
                installment.Stamp();
            }

            return DebtIntegrationResult<bool>.Success(true);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ScheduleResult> ReplaceScheduleAsync(Guid debtId, int version, DebtScheduleRequest request,
        CancellationToken cancellationToken = default)
    {
        return unitOfWork.ExecuteDebtWriteAsync(logger, debtId, async () =>
        {
            // Ignore only the soft-delete filter: a replaced version stays reserved; the repository's owner predicate remains.
            var everyVersion = Installments.GetNoTrackingEntities().IgnoreQueryFilters().Where(i => i.DebtId == debtId);
            var stored = await everyVersion.Where(i => i.DebtScheduleVersion == version)
                .OrderBy(i => i.DebtInstallmentNo).ToListAsync(cancellationToken);
            if (stored.Count > 0)
                return IsSameSchedule(stored, request) ? Schedule(version, stored) : VersionConflict();

            scheduleValidator.ValidateAndThrow(request);
            if (version <= (await everyVersion.MaxAsync(i => i.DebtScheduleVersion, cancellationToken) ?? 0))
                return VersionConflict();

            var replaced = await Installments.GetQueryableTable()
                .Where(i => i.DebtId == debtId && i.Status == ExpectedTransactionStatus.Pending)
                .ToListAsync(cancellationToken);
            foreach (var installment in replaced) installment.SoftDelete();

            var lastProcessed = await Installments.GetNoTrackingEntities()
                .Where(i => i.DebtId == debtId && (i.Status == ExpectedTransactionStatus.Confirmed ||
                                                   i.Status == ExpectedTransactionStatus.Completed))
                .MaxAsync(i => i.DebtInstallmentNo, cancellationToken) ?? 0;
            var created = Build(debtId, version, lastProcessed + 1, request);
            if (created.Count > 0) await Installments.CreateAsync(created);
            return Schedule(version, created);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<InstallmentResult> AdjustAsync(Guid debtId, Guid installmentId, DebtInstallmentAdjustRequest request,
        CancellationToken cancellationToken = default)
    {
        return unitOfWork.ExecuteDebtWriteAsync(logger, debtId, async () =>
        {
            var installment = await Installments.GetByIdAsync(installmentId, cancellationToken);
            if (installment?.DebtId != debtId)
                return InstallmentResult.Failure(Outcome.NotFound, CoreFinanceErrorCodes.DebtInstallmentNotFound, CoreFinanceMessages.DebtInstallmentNotFound);
            adjustValidator.ValidateAndThrow(request);
            if (installment.Status != ExpectedTransactionStatus.Pending)
                return InstallmentResult.Failure(Outcome.Conflict, CoreFinanceErrorCodes.DebtInstallmentNotPending, CoreFinanceMessages.DebtInstallmentNotPending);

            if (!installment.IsAdjusted)
            {
                installment.OriginalAmount = installment.ExpectedAmount;
                installment.OriginalPrincipalAmount = installment.PrincipalAmount;
                installment.OriginalInterestAmount = installment.InterestAmount;
            }

            installment.PrincipalAmount = request.Principal;
            installment.InterestAmount = request.Interest;
            installment.ExpectedAmount = request.Principal + request.Interest;
            installment.IsAdjusted = true;
            installment.AdjustmentReason = request.Reason;
            installment.Stamp();
            return InstallmentResult.Success(ToResponse(installment));
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DebtIntegrationResult<IReadOnlyList<DebtInstallmentResponse>>> GetInstallmentsAsync(Guid debtId,
        CancellationToken cancellationToken = default)
    {
        var rows = await Installments.GetNoTrackingEntities().Where(i => i.DebtId == debtId)
            .OrderBy(i => i.DebtScheduleVersion).ThenBy(i => i.DebtInstallmentNo).ToListAsync(cancellationToken);
        return DebtIntegrationResult<IReadOnlyList<DebtInstallmentResponse>>.Success(rows.ConvertAll(ToResponse));
    }

    // Labels can change and the transaction type follows the debt, so neither is part of the comparison.
    private static bool IsSameSchedule(List<ExpectedTransaction> stored, DebtScheduleRequest request) =>
        request.Installments?.Count == stored.Count
        && request.FirstDueDate == DebtIntegrationValues.FormatDate(stored[0].ExpectedDate)
        && stored.Zip(request.Installments).All(pair =>
            pair.Second?.Principal == (pair.First.OriginalPrincipalAmount ?? pair.First.PrincipalAmount)
            && pair.Second?.Interest == (pair.First.OriginalInterestAmount ?? pair.First.InterestAmount));

    private static List<ExpectedTransaction> Build(Guid debtId, int version, int firstNumber, DebtScheduleRequest request)
    {
        DebtIntegrationValues.TryParseDate(request.FirstDueDate, out var firstDueDate);
        var dueDate = firstDueDate;
        var rows = new List<ExpectedTransaction>();
        foreach (var installment in request.Installments!)
        {
            rows.Add(new ExpectedTransaction
            {
                DebtId = debtId,
                DebtScheduleVersion = version,
                DebtInstallmentNo = firstNumber + rows.Count,
                ExpectedDate = dueDate,
                ExpectedAmount = installment.Principal + installment.Interest,
                PrincipalAmount = installment.Principal,
                InterestAmount = installment.Interest,
                TransactionType = request.Direction == DebtIntegrationValues.DirectionBorrow
                    ? RecurringTransactionType.Expense
                    : RecurringTransactionType.Income,
                Category = DebtIntegrationValues.Category,
                Status = ExpectedTransactionStatus.Pending,
                DebtName = request.DebtName,
                DebtCounterparty = request.DebtCounterparty,
                GeneratedAt = DateTime.UtcNow
            });
            dueDate = BusinessCalendar.NextSlot(firstDueDate, RecurrenceFrequency.Monthly, null, dueDate);
        }

        return rows;
    }

    private static ScheduleResult Schedule(int version, List<ExpectedTransaction> rows) => ScheduleResult.Success(
        new DebtScheduleResponse { Version = version, Installments = rows.ConvertAll(ToResponse) });

    private static ScheduleResult VersionConflict() => ScheduleResult.Failure(Outcome.Conflict,
        CoreFinanceErrorCodes.DebtScheduleVersionConflict, CoreFinanceMessages.DebtScheduleVersionConflict);

    private static DebtInstallmentResponse ToResponse(ExpectedTransaction row) => new()
    {
        Id = row.Id,
        ScheduleVersion = row.DebtScheduleVersion ?? 0,
        InstallmentNo = row.DebtInstallmentNo ?? 0,
        DueDate = DebtIntegrationValues.FormatDate(row.ExpectedDate),
        Principal = row.PrincipalAmount ?? 0,
        Interest = row.InterestAmount ?? 0,
        Amount = row.ExpectedAmount,
        OriginalPrincipal = row.OriginalPrincipalAmount,
        OriginalInterest = row.OriginalInterestAmount,
        IsAdjusted = row.IsAdjusted,
        AdjustmentReason = row.AdjustmentReason,
        Status = row.Status,
        CancelledBySettlement = row.CancelledBySettlement,
        ActualTransactionId = row.ActualTransactionId
    };
}

/// <summary>
///     (EN) Write path shared by the two debt services: one locked database transaction per call and changes made on
///     tracked rows, so one save carries every original xmin.<br />
///     (VI) Đường ghi dùng chung của hai service nợ: mỗi lời gọi một transaction cơ sở dữ liệu có khóa và thay đổi trên row
///     được theo dõi, nên một lần lưu mang theo mọi xmin gốc.
/// </summary>
internal static class DebtWriteExtensions
{
    // Lock namespace of every debt writer; the resulting key must stay debt:{owner}:{debt}.
    private const string DebtLockResource = "debt";

    /// <summary>
    ///     (EN) Runs a debt write and maps its failures; a write must not change a row before all of its checks passed.
    ///     <paramref name="findRecorded" /> re-reads the row that won a concurrent unique violation.<br />
    ///     (VI) Chạy một thao tác ghi nợ và ánh xạ lỗi; thao tác không được đổi row nào trước khi qua hết kiểm tra.
    ///     <paramref name="findRecorded" /> đọc lại row đã thắng khi vi phạm unique do đồng thời.
    /// </summary>
    internal static async Task<DebtIntegrationResult<T>> ExecuteDebtWriteAsync<T>(this IUnitOfWork unitOfWork,
        ILogger logger, Guid debtId, Func<Task<DebtIntegrationResult<T>>> write, CancellationToken cancellationToken,
        Func<Task<DebtIntegrationResult<T>?>>? findRecorded = null)
    {
        DebtIntegrationResult<T>? committed = null;
        try
        {
            await using var trans = await unitOfWork.BeginTransactionAsync(cancellationToken);
            try
            {
                await unitOfWork.AcquireOwnerResourceLockAsync(DebtLockResource, debtId, cancellationToken);
                var result = await write();
                if (result.Outcome != Outcome.Success) return result;
                await unitOfWork.SaveChangesAsync(cancellationToken);
                await trans.CommitAsync(cancellationToken);
                committed = result;
                return result;
            }
            catch
            {
                // Rollback must still run if the HTTP request has already been cancelled.
                await trans.RollbackAsync(CancellationToken.None);
                throw;
            }
        }
        catch (Exception ex) when (committed != null)
        {
            // A disposal failure after a successful commit must not report that the write was rolled back.
            logger.LogError(ex, "Error disposing committed debt write {DebtId}", debtId);
            return committed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ValidationException or UnauthorizedAccessException)
        {
            throw;
        }
        catch (TransactionBeforeInitDateException ex)
        {
            return DebtIntegrationResult<T>.Failure(Outcome.Conflict, CoreFinanceErrorCodes.TransactionBeforeInitDate, ex.Message);
        }
        catch (BalanceLockException ex)
        {
            return DebtIntegrationResult<T>.Failure(Outcome.Conflict, ex.Code, ex.Message);
        }
        catch (ResourceLockTimeoutException)
        {
            // The caller treats a concurrency conflict as temporary, which a busy account is.
            logger.LogWarning("Account busy during debt write {DebtId}", debtId);
            return DebtIntegrationResult<T>.Failure(Outcome.Conflict, CoreFinanceErrorCodes.ConcurrencyConflict, CoreFinanceMessages.AccountBusy);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            logger.LogWarning(ex, "Concurrent debt write {DebtId}", debtId);
            return DebtIntegrationResult<T>.Failure(Outcome.Conflict, CoreFinanceErrorCodes.ConcurrencyConflict, CoreFinanceMessages.DebtDataChanged);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
               {
                   SqlState: PostgresErrorCodes.UniqueViolation,
                   ConstraintName: "ux_transactions_user_debt_creation_ref" or "ux_transactions_user_debt_link"
                   or "ux_expected_actual_transaction"
               })
        {
            logger.LogWarning(ex, "Debt transaction link conflict {DebtId}", debtId);
            if (findRecorded != null && await findRecorded() is { } recorded) return recorded;
            return DebtIntegrationResult<T>.Failure(Outcome.Conflict, CoreFinanceErrorCodes.AlreadyLinked, CoreFinanceMessages.DebtTransactionAlreadyLinked);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed debt write {DebtId}", debtId);
            return DebtIntegrationResult<T>.Failure(Outcome.PersistenceError, CoreFinanceErrorCodes.PersistenceError, CoreFinanceMessages.OperationCouldNotBeSaved);
        }
    }

    /// <summary>
    ///     (EN) Cancels the pending installments of a debt and keeps their adjustment reasons; only the settlement mark lets a
    ///     restore reopen them.<br />
    ///     (VI) Hủy các kỳ chờ của khoản nợ và giữ lý do chỉnh; chỉ dấu tất toán cho phép khôi phục mở lại.
    /// </summary>
    internal static async Task CancelPendingInstallmentsAsync(this IUnitOfWork unitOfWork, Guid debtId, bool bySettlement,
        CancellationToken cancellationToken)
    {
        var pending = await unitOfWork.Repository<ExpectedTransaction, Guid>().GetQueryableTable()
            .Where(i => i.DebtId == debtId && i.Status == ExpectedTransactionStatus.Pending).ToListAsync(cancellationToken);
        foreach (var installment in pending)
        {
            installment.Status = ExpectedTransactionStatus.Cancelled;
            installment.CancelledBySettlement = bySettlement;
            installment.ProcessedAt = DateTime.UtcNow;
            installment.Stamp();
        }
    }

    /// <summary>
    ///     (EN) The audit stamp of BaseRepository.UpdateAsync without its save per row; only the owner writes these rows.<br />
    ///     (VI) Dấu audit của BaseRepository.UpdateAsync mà không lưu theo từng row; chỉ owner ghi các row này.
    /// </summary>
    internal static void Stamp(this UserOwnedEntity<Guid> row) => row.SetValueUpdate($"{row.UserId}");

    /// <summary>
    ///     (EN) Marks a tracked row as deleted, so the next save checks its original xmin.<br />
    ///     (VI) Đánh dấu xóa một row được theo dõi để lần lưu kế tiếp kiểm tra xmin gốc.
    /// </summary>
    internal static void SoftDelete(this UserOwnedEntity<Guid> row)
    {
        row.IsDeleted = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        row.Stamp();
    }
}
