using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PlanningInvestment.Domain.BaseRepositories;
using Shared.EntityFramework.BaseEfModels;

namespace PlanningInvestment.Infrastructure.Repositories;

/// <summary>
///     Owner-scoped repository. Reads rely on the context filter, writes refuse rows of another owner, and audit values
///     are UTC because the columns are timestamptz. (EN)<br />
///     Repository theo chủ sở hữu. Đọc dựa vào filter của context, ghi từ chối dòng của chủ khác, và giá trị audit là UTC
///     vì cột kiểu timestamptz. (VI)
/// </summary>
public class BaseRepository<TEntity, TKey>(PlanningInvestmentDbContext context, ICurrentUserContext currentUser)
    : IBaseRepository<TEntity, TKey>
    where TEntity : UserOwnedEntity<TKey>
{
    /// <summary>
    ///     Gets the context shared by the request. (EN)<br />
    ///     Lấy context dùng chung của request. (VI)
    /// </summary>
    protected PlanningInvestmentDbContext Context => context;

    /// <summary>
    ///     Gets the owner of the request. (EN)<br />
    ///     Lấy chủ sở hữu của request. (VI)
    /// </summary>
    protected Guid OwnerId => currentUser.UserId;

    private DbSet<TEntity> Entities => context.Set<TEntity>();

    /// <inheritdoc />
    public Task<int> CreateAsync(List<TEntity> entities)
    {
        var ownerId = OwnerId;
        var now = DateTime.UtcNow;
        foreach (var entity in entities)
        {
            entity.UserId = ownerId;
            entity.CreatedAt = now;
            entity.UpdatedAt = now;
            entity.CreateBy = ownerId.ToString();
        }

        Entities.AddRange(entities);
        return context.SaveChangesAsync();
    }

    /// <inheritdoc />
    public Task<int> CreateAsync(TEntity entity) => CreateAsync([entity]);

    /// <inheritdoc />
    public Task<int> UpdateAsync(TEntity entity) => UpdateAsync([entity]);

    /// <inheritdoc />
    public Task<int> UpdateAsync(IEnumerable<TEntity> entities)
    {
        var now = DateTime.UtcNow;
        foreach (var entity in entities)
        {
            EnsureOwned(entity);
            entity.UpdatedAt = now;
            entity.UpdateBy = OwnerId.ToString();
        }

        return context.SaveChangesAsync();
    }

    /// <inheritdoc />
    public async Task<int> DeleteHardAsync(params object[] keyValues)
    {
        var entity = await FindOwnedAsync(keyValues);
        if (entity == null) return 0;
        Entities.Remove(entity);
        return await context.SaveChangesAsync();
    }

    /// <inheritdoc />
    public void DeleteHard(TEntity entity)
    {
        EnsureOwned(entity);
        Entities.Remove(entity);
    }

    /// <inheritdoc />
    public async Task<int> DeleteSoftAsync(params object[] keyValues)
    {
        var entity = await FindOwnedAsync(keyValues);
        return entity == null ? 0 : await DeleteSoftAsync(entity);
    }

    /// <inheritdoc />
    public Task<int> DeleteSoftAsync(TEntity entity)
    {
        EnsureOwned(entity);
        entity.IsDeleted = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        return UpdateAsync(entity);
    }

    /// <inheritdoc />
    public Task<List<TEntity>> GetAllAsync(params Expression<Func<TEntity, object>>[] includes) =>
        GetNoTrackingEntities(includes).ToListAsync();

    /// <inheritdoc />
    public Task<TEntity?> GetByIdAsync(TKey id, params Expression<Func<TEntity, object>>[] includes) =>
        GetQueryableTable(includes).FirstOrDefaultAsync(entity => entity.Id!.Equals(id));

    /// <inheritdoc />
    public Task<TEntity?> GetByIdNoTrackingAsync(TKey id, params Expression<Func<TEntity, object>>[] includes) =>
        GetNoTrackingEntities(includes).FirstOrDefaultAsync(entity => entity.Id!.Equals(id));

    /// <inheritdoc />
    public IQueryable<TEntity> GetQueryableTable(params Expression<Func<TEntity, object>>[] includes) =>
        includes.Aggregate<Expression<Func<TEntity, object>>, IQueryable<TEntity>>(Entities,
            (query, include) => query.Include(include));

    /// <inheritdoc />
    public IQueryable<TEntity> GetNoTrackingEntities(params Expression<Func<TEntity, object>>[] includes) =>
        GetQueryableTable(includes).AsNoTracking();

    /// <inheritdoc />
    public IQueryable<TEntity> GetNoTrackingEntitiesIdentityResolution(
        params Expression<Func<TEntity, object>>[] includes) =>
        GetQueryableTable(includes).AsNoTrackingWithIdentityResolution();

    // FindAsync returns an already tracked entity without applying the context filter.
    private async Task<TEntity?> FindOwnedAsync(object[] keyValues)
    {
        var entity = await Entities.FindAsync(keyValues);
        return entity?.UserId == OwnerId && entity.IsDeleted == null ? entity : null;
    }

    // Only a row loaded for the owner can be written: a detached copy could carry any id together with any owner.
    private void EnsureOwned(TEntity entity)
    {
        var entry = context.Entry(entity);
        if (entry.State == EntityState.Detached || entity.UserId != OwnerId
                                                || entry.Property(row => row.UserId).OriginalValue != OwnerId)
            throw new UnauthorizedAccessException("The entity was not loaded for the current owner.");
    }
}
