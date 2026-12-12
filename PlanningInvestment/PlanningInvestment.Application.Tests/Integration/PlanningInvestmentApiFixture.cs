using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Infrastructure;
using PlanningInvestment.Migrations;
using Tests.Shared.Helpers;

namespace PlanningInvestment.Application.Tests.Integration;

/// <summary>
///     The real PlanningInvestment host with its own migrated PostgreSQL database on loopback. (EN)<br />
///     Host PlanningInvestment thật với database PostgreSQL riêng, đã migrate, trên loopback. (VI)
/// </summary>
internal sealed class PlanningInvestmentApiFixture : IAsyncDisposable
{
    private readonly string _databaseName = $"thm6_{Guid.NewGuid():N}";
    private readonly string _administrationConnectionString;
    private readonly string _jwtSecret = ExternalBackend.Require("TIHOMO_TEST_JWT_SECRET");
    private readonly string _jwtIssuer = ExternalBackend.Require("TIHOMO_TEST_JWT_ISSUER");
    private readonly string _jwtAudience = ExternalBackend.Require("TIHOMO_TEST_JWT_AUDIENCE");
    private readonly List<WebApplicationFactory<Program>> _factories = [];
    private bool _databaseCreated;

    private PlanningInvestmentApiFixture()
    {
        var postgres = ExternalBackend.Require("TIHOMO_TEST_PG");
        // The guard runs before any connection is opened or any database is created or migrated.
        EnsureLoopbackHost(postgres);
        _administrationConnectionString = new NpgsqlConnectionStringBuilder(postgres)
        {
            Database = "postgres", Pooling = false
        }.ConnectionString;
        ConnectionString = new NpgsqlConnectionStringBuilder(postgres) { Database = _databaseName }.ConnectionString;
        Factory = CreateFactory(_jwtSecret);
    }

    public string ConnectionString { get; }

    /// <summary>The host of most tests; it also serves the probe controller of this assembly.</summary>
    public WebApplicationFactory<Program> Factory { get; }

    /// <summary>Creates the database, migrated to the latest migration unless an older one is named.</summary>
    public static async Task<PlanningInvestmentApiFixture> CreateAsync(string? targetMigration = null)
    {
        var fixture = new PlanningInvestmentApiFixture();
        try
        {
            await using (var administration = new NpgsqlConnection(fixture._administrationConnectionString))
            {
                await administration.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{fixture._databaseName}\"", administration);
                await create.ExecuteNonQueryAsync();
                fixture._databaseCreated = true;
            }

            await fixture.MigrateAsync(targetMigration);
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    ///     Refuses every host but loopback, without echoing the connection string. (EN)<br />
    ///     Từ chối mọi host khác loopback, không lặp lại chuỗi kết nối. (VI)
    /// </summary>
    internal static void EnsureLoopbackHost(string connectionString)
    {
        if (new NpgsqlConnectionStringBuilder(connectionString).Host is not ("127.0.0.1" or "localhost"))
            throw new InvalidOperationException(
                "TIHOMO_TEST_PG must use Host=127.0.0.1 or Host=localhost: the fixture creates, migrates and drops a " +
                "database, so it never targets a shared or remote server.");
    }

    /// <summary>A bearer token signed like the gateway's; the subject is not required to be a GUID.</summary>
    public string Token(string subject) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = _jwtIssuer,
        Audience = _jwtAudience,
        Expires = DateTime.UtcNow.AddMinutes(10),
        Subject = new ClaimsIdentity([new Claim("sub", subject)]),
        SigningCredentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtSecret)), SecurityAlgorithms.HmacSha256)
    });

    public HttpClient Client(string? token = null)
    {
        var http = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        if (token != null) http.DefaultRequestHeaders.Authorization = ExternalBackend.Bearer(token);
        return http;
    }

    /// <summary>
    ///     (EN) Applies the PlanningInvestment.Migrations set to this fixture's database up to
    ///     <paramref name="targetMigration" /> (all pending migrations when it is null; a lower target runs the Down of every
    ///     later migration). It uses a dedicated context built by <see cref="DesignTimeDbContextFactory.CreateOptions" />,
    ///     because the host's and <see cref="NewDbContext" />'s options carry no migrations assembly.<br />
    ///     (VI) Áp dụng bộ migration PlanningInvestment.Migrations lên database của fixture này tới
    ///     <paramref name="targetMigration" /> (mọi migration còn chờ khi null; đích thấp hơn sẽ chạy Down của mọi migration
    ///     sau nó). Dùng context riêng dựng bởi <see cref="DesignTimeDbContextFactory.CreateOptions" />, vì options của host
    ///     và của <see cref="NewDbContext" /> không có migrations assembly.
    /// </summary>
    /// <param name="targetMigration">
    ///     (EN) Target migration id, or null for the latest.<br />
    ///     (VI) Id migration đích, hoặc null để lấy bản mới nhất.
    /// </param>
    public async Task MigrateAsync(string? targetMigration = null)
    {
        await using var migrationContext = new PlanningInvestmentDbContext(
            DesignTimeDbContextFactory.CreateOptions(ConnectionString), new ConfigurationBuilder().Build());
        await migrationContext.GetService<IMigrator>().MigrateAsync(targetMigration);
    }

    public PlanningInvestmentDbContext NewDbContext(Guid? owner) => new(
        new DbContextOptionsBuilder<PlanningInvestmentDbContext>()
            .UseNpgsql(ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options,
        new ConfigurationBuilder().Build(),
        owner is { } id ? new FixedOwner(id) : null);

    /// <summary>Runs the operation in a host scope whose request user is the owner.</summary>
    public async Task<T> AsOwnerAsync<T>(Guid owner, Func<IServiceProvider, Task<T>> operation)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, owner.ToString())], "test"))
        };
        return await operation(scope.ServiceProvider);
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Configures a host without starting it; a null key leaves the signing key out.</summary>
    public WebApplicationFactory<Program> CreateFactory(string? signingKey, bool withProbes = true)
    {
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [$"ConnectionStrings:{PlanningInvestmentDbContext.DEFAULT_CONNECTION_STRING}"] = ConnectionString,
                    ["JwtSettings:SecretKey"] = signingKey,
                    ["JwtSettings:Issuer"] = _jwtIssuer,
                    ["JwtSettings:Audience"] = _jwtAudience
                }));
            if (withProbes)
                builder.ConfigureServices(services =>
                    services.AddControllers().AddApplicationPart(typeof(OwnerProbeController).Assembly));
        });
        _factories.Add(factory);
        return factory;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var factory in _factories) await factory.DisposeAsync();
        if (!_databaseCreated) return;

        await using (var ownPool = new NpgsqlConnection(ConnectionString)) NpgsqlConnection.ClearPool(ownPool);
        await using var administration = new NpgsqlConnection(_administrationConnectionString);
        await administration.OpenAsync();
        // The name is generated privately by this fixture; it never targets a runner or default database.
        await using var drop = new NpgsqlCommand(
            $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", administration);
        await drop.ExecuteNonQueryAsync();
    }

    private sealed class FixedOwner(Guid userId) : ICurrentUserContext
    {
        public Guid UserId => userId;
    }
}

/// <summary>
///     Routes that exist only in the test host: one with a plain authorize mark, one without any mark, and one that reads
///     debts without filtering by hand. (EN)<br />
///     Các route chỉ có trong host test: một route đánh dấu authorize trơn, một route không đánh dấu, và một route đọc khoản
///     nợ không lọc tay. (VI)
/// </summary>
[ApiController]
[Route("probe")]
public sealed class OwnerProbeController(PlanningInvestmentDbContext context) : ControllerBase
{
    [Authorize]
    [HttpGet("marked")]
    public IActionResult Marked() => Ok();

    [HttpGet("unmarked")]
    public IActionResult Unmarked() => Ok();

    [Authorize]
    [HttpGet("debts")]
    public async Task<IActionResult> Debts() =>
        Ok(await context.Debts.Select(debt => debt.Name).OrderBy(name => name).ToListAsync());
}
