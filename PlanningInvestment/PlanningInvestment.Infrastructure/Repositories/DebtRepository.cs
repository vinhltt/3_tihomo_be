using Microsoft.EntityFrameworkCore;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Infrastructure.Repositories;

/// <inheritdoc cref="IDebtRepository" />
public sealed class DebtRepository(PlanningInvestmentDbContext context, ICurrentUserContext currentUser)
    : BaseRepository<Debt, Guid>(context, currentUser), IDebtRepository
{
    /// <inheritdoc />
    public Task<Debt?> GetForUpdateAsync(Guid debtId, CancellationToken cancellationToken = default)
    {
        if (Context.Database.CurrentTransaction == null)
            throw new InvalidOperationException("A debt row lock requires an open transaction.");

        // A tracked copy would hide the values another transaction committed while this one waited for the lock.
        var tracked = Context.Debts.Local.FirstOrDefault(debt => debt.Id == debtId);
        if (tracked != null) Context.Entry(tracked).State = EntityState.Detached;

        var ownerId = OwnerId;
        return Context.Debts
            .FromSql($"""
                      SELECT *, xmin FROM debts
                      WHERE id = {debtId} AND user_id = {ownerId} AND is_deleted IS NULL
                      FOR UPDATE
                      """)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<TResult> ExecuteLockedAsync<TResult>(Guid debtId, Func<Debt?, Task<TResult>> action)
    {
        // Every step starts from the database, not from what an earlier or a failed step left tracked.
        Context.ChangeTracker.Clear();
        await using var transaction = await Context.Database.BeginTransactionAsync();
        var debt = await GetForUpdateAsync(debtId);
        var result = await action(debt);
        if (debt != null && Context.Entry(debt).State == EntityState.Modified) await UpdateAsync(debt);
        await Context.SaveChangesAsync();
        await transaction.CommitAsync();
        return result;
    }

    /// <inheritdoc />
    public Task ExecuteLockedAsync(Guid debtId, Func<Debt?, Task> action) =>
        ExecuteLockedAsync(debtId, async debt =>
        {
            await action(debt);
            return true;
        });

    /// <inheritdoc />
    public async Task<bool> TryApplyPaymentAsync(Guid debtId, Guid paymentId, DebtPaymentStatus target,
        Guid transactionId, DateOnly paymentDate, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var updatedBy = OwnerId.ToString();

        // ExecuteUpdate keeps the owner and soft delete filter of the context.
        var moved = await Context.DebtPayments
            .Where(payment => payment.Id == paymentId && payment.DebtId == debtId
                                                      && payment.Status == DebtPaymentStatus.Pending)
            .ExecuteUpdateAsync(set => set
                .SetProperty(payment => payment.Status, target)
                .SetProperty(payment => payment.TransactionId, transactionId)
                .SetProperty(payment => payment.PaymentDate, paymentDate)
                .SetProperty(payment => payment.UpdatedAt, now)
                .SetProperty(payment => payment.UpdateBy, updatedBy), cancellationToken);
        if (moved == 0) return false;
        if (target != DebtPaymentStatus.Applied) return true;

        var principal = await Context.DebtPayments
            .Where(payment => payment.Id == paymentId && payment.DebtId == debtId)
            .Select(payment => payment.Principal)
            .SingleAsync(cancellationToken);

        // The balance check and the subtraction are one statement, so a balance can never go below zero.
        var reduced = await Context.Debts
            .Where(debt => debt.Id == debtId && debt.CurrentBalance >= principal)
            .ExecuteUpdateAsync(set => set
                .SetProperty(debt => debt.CurrentBalance, debt => debt.CurrentBalance - principal)
                .SetProperty(debt => debt.UpdatedAt, now)
                .SetProperty(debt => debt.UpdateBy, updatedBy), cancellationToken);
        return reduced == 1;
    }

    /// <inheritdoc />
    public Task<decimal> GetPendingPrincipalAsync(Guid debtId, CancellationToken cancellationToken = default) =>
        Context.DebtPayments
            .Where(payment => payment.DebtId == debtId && payment.Status == DebtPaymentStatus.Pending
                                                       && !payment.CountedInInitialBalance)
            .SumAsync(payment => payment.Principal, cancellationToken);

    /// <inheritdoc />
    public Task<decimal> GetCountedPrincipalAsync(Guid debtId) =>
        Context.DebtPayments
            .Where(payment => payment.DebtId == debtId && payment.Status != DebtPaymentStatus.Cancelled
                                                       && payment.CountedInInitialBalance)
            .SumAsync(payment => payment.Principal);

    /// <inheritdoc />
    public Task<DebtPayment?> GetPaymentForUpdateAsync(Guid debtId, Guid paymentId)
    {
        var ownerId = OwnerId;
        return Context.DebtPayments
            .FromSql($"""
                      SELECT *, xmin FROM debt_payments
                      WHERE id = {paymentId} AND debt_id = {debtId} AND user_id = {ownerId} AND is_deleted IS NULL
                      FOR UPDATE
                      """)
            .SingleOrDefaultAsync();
    }
}
