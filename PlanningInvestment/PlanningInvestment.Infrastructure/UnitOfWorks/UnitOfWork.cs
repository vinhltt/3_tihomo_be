using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Domain.UnitOfWorks;
using Shared.Contracts.Constants;
using Shared.Contracts.Utilities;
using Shared.EntityFramework.BaseEfModels;

namespace PlanningInvestment.Infrastructure.UnitOfWorks;

/// <inheritdoc cref="IUnitOfWork" />
public sealed class UnitOfWork(PlanningInvestmentDbContext context, IServiceProvider serviceProvider) : IUnitOfWork
{
    /// <inheritdoc />
    public Task<int> SaveChangesAsync() => context.SaveChangesAsync();

    /// <inheritdoc />
    public Task<string> GetTemplateQueryAsync([CallerMemberName] string methodName = "",
        [CallerFilePath] string path = "")
    {
        if (methodName.EndsWith(CommonConst.ASYNC)) methodName = methodName[..^CommonConst.ASYNC.Length];
        return File.ReadAllTextAsync(Path.Combine(FileHelper.GetApplicationFolder(),
            EnvironmentConst.RESOURCES_FOLDER, Path.GetFileNameWithoutExtension(path), $"{methodName}.sql"));
    }

    /// <inheritdoc />
    public IBaseRepository<TEntity, TKey> Repository<TEntity, TKey>() where TEntity : BaseEntity<TKey> =>
        serviceProvider.GetRequiredService<IBaseRepository<TEntity, TKey>>();

    /// <inheritdoc />
    public Task<IDbContextTransaction> BeginTransactionAsync() => context.Database.BeginTransactionAsync();

    /// <inheritdoc />
    public void Dispose() => context.Dispose();
}
