using Identity.Domain.Entities;
using Identity.Domain.Enums;
using Identity.Domain.Repositories;
using Identity.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Identity.Infrastructure.Repositories;

public class ApiKeyRepository(IdentityDbContext context) : BaseRepository<ApiKey, Guid>(context), IApiKeyRepository
{
    public async Task<ApiKey?> GetByKeyHashAsync(string keyHash, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(ak => ak.User)
            .FirstOrDefaultAsync(ak => ak.KeyHash == keyHash, cancellationToken);
    }

    public async Task<IEnumerable<ApiKey>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Where(ak => ak.UserId == userId && ak.Status == ApiKeyStatus.Active)
            .OrderByDescending(ak => ak.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<ApiKey?> GetActiveKeyByHashAsync(string keyHash, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(ak => ak.User)
            .FirstOrDefaultAsync(ak => ak.KeyHash == keyHash &&
                                       ak.Status == ApiKeyStatus.Active,
                cancellationToken);
    }

    /// <inheritdoc />
    public override async Task<ApiKey> UpdateAsync(ApiKey entity, CancellationToken cancellationToken = default)
    {
        // A tracked key saves only its changed columns. DbSet.Update would mark every column as modified, and a key use
        // that read the row before a revoke, rotation or delete would write the old values back.
        // The JSON columns (Scopes, IpWhitelist, SecuritySettings) count as changed only when a new object is assigned.
        if (Context.Entry(entity).State == EntityState.Detached)
            DbSet.Update(entity);

        await Context.SaveChangesAsync(cancellationToken);
        return entity;
    }

    public async Task UpdateLastUsedAsync(Guid apiKeyId, DateTime lastUsedAt,
        CancellationToken cancellationToken = default)
    {
        var apiKey = await DbSet.FindAsync([apiKeyId], cancellationToken);
        if (apiKey != null)
        {
            apiKey.LastUsedAt = lastUsedAt;
            await Context.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task IncrementUsageCountAsync(Guid apiKeyId, CancellationToken cancellationToken = default)
    {
        var apiKey = await DbSet.FindAsync([apiKeyId], cancellationToken);
        if (apiKey != null)
        {
            apiKey.UsageCount++;
            await Context.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<IEnumerable<ApiKeyUsageLog>> GetUsageLogsAsync(Guid apiKeyId, DateTime startDate, DateTime endDate, CancellationToken cancellationToken = default)
    {
        return await Context.Set<ApiKeyUsageLog>()
            .Where(log => log.ApiKeyId == apiKeyId && 
                         log.Timestamp >= startDate && 
                         log.Timestamp <= endDate)
            .OrderByDescending(log => log.Timestamp)
            .ToListAsync(cancellationToken);
    }
}