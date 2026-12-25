using FluentAssertions;
using Identity.Domain.Entities;
using Identity.Domain.Enums;
using Identity.Infrastructure.Data;
using Identity.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Identity.Application.Tests.Integration;

/// <summary>
///     Saving an API key writes only the changed columns, so a key use never undoes a revoke, rotation or delete (EN)<br/>
///     Lưu API key chỉ ghi các cột đã đổi, nên một lượt dùng key không bao giờ đảo ngược việc thu hồi, xoay hay xóa (VI)
/// </summary>
/// <remarks>
///     Requires TIHOMO_TEST_IDENTITY_DB (Identity schema built by dotnet ef database update of Identity.Migrations). Every
///     case interleaves two repositories on two contexts and reads the result through a third one. Hashes are fake.
/// </remarks>
[Trait("Category", "Characterization")]
public class ApiKeyConcurrentUpdateTests
{
    private static IdentityDbContext NewContext()
    {
        var cs = Environment.GetEnvironmentVariable("TIHOMO_TEST_IDENTITY_DB") is { Length: > 0 } v
            ? v
            : throw new InvalidOperationException("TIHOMO_TEST_IDENTITY_DB is not set; this characterization must not be skipped.");
        return new IdentityDbContext(
            new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(cs).UseSnakeCaseNamingConvention().Options,
            new ConfigurationBuilder().Build());
    }

    [Fact]
    public async Task Key_Use_Should_Not_Undo_A_Concurrent_Revoke()
    {
        var seeded = await SeedKeyAsync();
        await using var useContext = NewContext();
        var useRepository = new ApiKeyRepository(useContext);
        var inUse = await useRepository.GetActiveKeyByHashAsync(seeded.KeyHash);

        await ChangeInAnotherContextAsync(seeded.Id, Revoke);
        RecordUse(inUse!);
        await useRepository.UpdateAsync(inUse!);

        var stored = await ReadStoredAsync(seeded.Id);
        stored.Status.Should().Be(ApiKeyStatus.Revoked);
        stored.RevokedAt.Should().NotBeNull();
        stored.UsageCount.Should().Be(seeded.UsageCount + 1);
        stored.LastUsedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Key_Use_Should_Not_Undo_A_Concurrent_Rotation()
    {
        var seeded = await SeedKeyAsync();
        await using var useContext = NewContext();
        var useRepository = new ApiKeyRepository(useContext);
        var inUse = await useRepository.GetActiveKeyByHashAsync(seeded.KeyHash);
        var newHash = $"fake-hash-{Guid.CreateVersion7():N}";

        await ChangeInAnotherContextAsync(seeded.Id, key =>
        {
            key.KeyHash = newHash;
            key.KeyPrefix = "rotated";
        });
        RecordUse(inUse!);
        await useRepository.UpdateAsync(inUse!);

        var stored = await ReadStoredAsync(seeded.Id);
        stored.KeyHash.Should().Be(newHash);
        stored.KeyPrefix.Should().Be("rotated");
        stored.UsageCount.Should().Be(seeded.UsageCount + 1);
    }

    [Fact]
    public async Task Key_Use_Should_Not_Undo_A_Concurrent_Delete()
    {
        var seeded = await SeedKeyAsync();
        await using var useContext = NewContext();
        var useRepository = new ApiKeyRepository(useContext);
        var inUse = await useRepository.GetActiveKeyByHashAsync(seeded.KeyHash);

        await using (var deleteContext = NewContext())
            await new ApiKeyRepository(deleteContext).DeleteAsync(seeded.Id);
        RecordUse(inUse!);
        await useRepository.UpdateAsync(inUse!);

        (await ReadStoredAsync(seeded.Id)).IsDeleted.Should().NotBeNull();
        await using var readContext = NewContext();
        (await new ApiKeyRepository(readContext).GetActiveKeyByHashAsync(seeded.KeyHash)).Should().BeNull();
    }

    [Fact]
    public async Task Key_Edit_Should_Not_Undo_A_Concurrent_Revoke()
    {
        var seeded = await SeedKeyAsync();
        await using var editContext = NewContext();
        var editRepository = new ApiKeyRepository(editContext);
        var edited = await editRepository.GetByIdAsync(seeded.Id);

        await ChangeInAnotherContextAsync(seeded.Id, Revoke);
        edited!.Name = "renamed";
        await editRepository.UpdateAsync(edited);

        var stored = await ReadStoredAsync(seeded.Id);
        stored.Status.Should().Be(ApiKeyStatus.Revoked);
        stored.RevokedAt.Should().NotBeNull();
        stored.Name.Should().Be("renamed");
    }

    [Fact]
    public async Task Key_Edit_Should_Save_Replaced_Json_Columns()
    {
        var seeded = await SeedKeyAsync();

        await ChangeInAnotherContextAsync(seeded.Id, key =>
        {
            key.Scopes = ["accounts:read"];
            key.IpWhitelist = ["10.0.0.1"];
            key.SecuritySettings = new ApiKeySecuritySettings { EnableIpValidation = true, MaxRequestsPerSecond = 3 };
        });

        var stored = await ReadStoredAsync(seeded.Id);
        stored.Scopes.Should().Equal("accounts:read");
        stored.IpWhitelist.Should().Equal("10.0.0.1");
        stored.SecuritySettings.EnableIpValidation.Should().BeTrue();
        stored.SecuritySettings.MaxRequestsPerSecond.Should().Be(3);
    }

    [Fact]
    public async Task Detached_Key_Should_Still_Be_Saved()
    {
        var detached = await SeedKeyAsync();
        detached.Name = "renamed while detached";

        await using (var context = NewContext())
            await new ApiKeyRepository(context).UpdateAsync(detached);

        (await ReadStoredAsync(detached.Id)).Name.Should().Be("renamed while detached");
    }

    private static async Task<ApiKey> SeedKeyAsync()
    {
        var suffix = Guid.CreateVersion7().ToString("N");
        var user = new User
        {
            Id = Guid.CreateVersion7(), Email = $"{suffix}@characterization.test", Username = suffix, Name = "Key owner"
        };
        var key = new ApiKey
        {
            Id = Guid.CreateVersion7(), UserId = user.Id, Name = "seeded", KeyHash = $"fake-hash-{suffix}", KeyPrefix = "seeded",
            Scopes = ["read", "write"], UsageCount = 5
        };
        await using var context = NewContext();
        context.Users.Add(user);
        await context.SaveChangesAsync();
        await new ApiKeyRepository(context).AddAsync(key);
        // Read again so the returned key is detached and has no navigation loaded.
        await using var readContext = NewContext();
        return await readContext.ApiKeys.AsNoTracking().SingleAsync(k => k.Id == key.Id);
    }

    private static async Task ChangeInAnotherContextAsync(Guid keyId, Action<ApiKey> change)
    {
        await using var context = NewContext();
        var repository = new ApiKeyRepository(context);
        var key = await repository.GetByIdAsync(keyId);
        change(key!);
        await repository.UpdateAsync(key!);
    }

    private static void Revoke(ApiKey key)
    {
        key.Status = ApiKeyStatus.Revoked;
        key.RevokedAt = DateTime.UtcNow;
    }

    private static void RecordUse(ApiKey key)
    {
        key.LastUsedAt = DateTime.UtcNow;
        key.UsageCount++;
        key.TodayUsageCount++;
    }

    private static async Task<ApiKey> ReadStoredAsync(Guid keyId)
    {
        await using var context = NewContext();
        return await context.ApiKeys.IgnoreQueryFilters().AsNoTracking().SingleAsync(k => k.Id == keyId);
    }
}
