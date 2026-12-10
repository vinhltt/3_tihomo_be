using PlanningInvestment.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Tests.Shared.Helpers;

namespace PlanningInvestment.Application.Tests.Integration;

/// <summary>
///     Every table, column and index of the PlanningInvestment EF model exists in the schema built from database/planninginvestment/V*.sql (EN)<br/>
///     Mọi bảng, cột và index của model EF PlanningInvestment đều có trong schema dựng từ database/planninginvestment/V*.sql (VI)
/// </summary>
/// <remarks>Requires TIHOMO_TEST_PG on a loopback PostgreSQL (run-backend-characterization.sh provides it).</remarks>
[Trait("Category", "Characterization")]
public class SchemaModelGuardTests
{
    [Fact]
    public async Task Model_Should_Exist_In_The_Schema_Built_From_The_Sql_Scripts()
    {
        await using var database = await ScriptedTestDatabase.CreateAsync("planninginvestment");
        // Same options as the runtime registration
        var options = new DbContextOptionsBuilder<PlanningInvestmentDbContext>()
            .UseNpgsql(database.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var context = new PlanningInvestmentDbContext(options, new ConfigurationBuilder().Build());

        await ModelSchemaGuard.AssertModelMatchesAsync(context, database.ConnectionString);
    }
}
