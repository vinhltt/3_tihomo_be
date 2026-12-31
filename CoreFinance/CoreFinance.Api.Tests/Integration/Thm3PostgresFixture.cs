using System.Text;
using CoreFinance.Api.Configuration;
using CoreFinance.Application.Configuration;
using CoreFinance.Application.Utilities;
using CoreFinance.Migrations;
using MassTransit;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenTelemetry.Trace;
using Tests.Shared.Helpers;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
/// An actual application host with its own migrated PostgreSQL database and gateway-issued bearer tokens.
/// Only the API business calendar is fixed; authentication, hosted timers and worker calendars use the system clock,
/// unless a test passes its own TimeProvider. Balance recalculation is off unless a test starts its worker.
/// </summary>
internal sealed class Thm3PostgresFixture : IAsyncDisposable
{
    // Each test owns its database, but two genuine gateway actors can be reused across the test process.
    // Per-case logins otherwise exceed the unchanged Local Identity route's 50 requests/minute limit.
    private static readonly object GatewayActorLock = new();
    private static readonly Task<string>?[] GatewayActors = new Task<string>?[2];
    private readonly string _databaseName = $"thm3_{Guid.NewGuid():N}";
    private readonly string _administrationConnectionString;
    private readonly string _rabbitHost;
    private readonly string _rabbitUsername;
    private readonly string _rabbitPassword;
    private readonly string _jwtSecret;
    private readonly string _jwtIssuer;
    private readonly string _jwtAudience;
    private readonly IConfiguration _configuration;
    private readonly DbContextOptions<CoreFinanceDbContext> _databaseOptions;
    private readonly TimeProvider? _timeProvider;
    private readonly ILoggerProvider? _logs;
    private readonly List<WebApplicationFactory<Program>> _factories = [];
    private bool _databaseCreated;
    private bool _disposed;
    private int _gatewayActorIndex;

    private Thm3PostgresFixture(DateTimeOffset? businessNow, TimeProvider? timeProvider, ILoggerProvider? logs)
    {
        _timeProvider = timeProvider;
        _logs = logs;
        var postgresConnectionString = ExternalBackend.Require("TIHOMO_TEST_PG");
        // The guard runs before any connection is opened or any database is created or migrated.
        EnsureLoopbackHost(postgresConnectionString);
        var postgres = new NpgsqlConnectionStringBuilder(postgresConnectionString);
        _administrationConnectionString = new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
        {
            Database = "postgres",
            Pooling = false
        }.ConnectionString;
        postgres.Database = _databaseName;
        postgres.CommandTimeout = 90;
        ConnectionString = postgres.ConnectionString;

        var rabbit = new Uri(ExternalBackend.Require("TIHOMO_TEST_RABBITMQ"), UriKind.Absolute);
        if (rabbit.Scheme != "amqp" || rabbit.Port is not (-1 or 5672) || rabbit.AbsolutePath != "/")
            throw new InvalidOperationException(
                "TIHOMO_TEST_RABBITMQ must identify the actual application's AMQP port 5672 and root virtual host.");
        var credentials = rabbit.UserInfo.Split(':', 2);
        if (credentials.Length != 2)
            throw new InvalidOperationException("TIHOMO_TEST_RABBITMQ must contain the runner's RabbitMQ credentials.");
        _rabbitHost = rabbit.Host;
        _rabbitUsername = Uri.UnescapeDataString(credentials[0]);
        _rabbitPassword = Uri.UnescapeDataString(credentials[1]);
        _jwtSecret = ExternalBackend.Require("TIHOMO_TEST_JWT_SECRET");
        _jwtIssuer = ExternalBackend.Require("TIHOMO_TEST_JWT_ISSUER");
        _jwtAudience = ExternalBackend.Require("TIHOMO_TEST_JWT_AUDIENCE");
        ExternalBackend.Require("TIHOMO_BACKEND_URLS");

        _configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{CoreFinanceDbContext.DEFAULT_CONNECTION_STRING}"] = ConnectionString
        }).Build();
        _databaseOptions = new DbContextOptionsBuilder<CoreFinanceDbContext>()
            .UseNpgsql(ConnectionString)
            .UseSnakeCaseNamingConvention()
            .EnableSensitiveDataLogging(false)
            .Options;
        Today = new BusinessCalendar(businessNow is { } now ? new FixedBusinessClock(now) : TimeProvider.System).Today;
        Factory = CreateFactory(false, false, businessNow);
    }

    /// <summary>
    ///     (EN) Rejects a PostgreSQL connection string whose host is not exactly <c>127.0.0.1</c> or <c>localhost</c>, so the
    ///     fixture never creates, migrates or drops a database on a shared or remote server. A multi-host list is rejected
    ///     as a whole. The message never echoes the connection string or any part of it.<br />
    ///     (VI) Từ chối chuỗi kết nối PostgreSQL có host không đúng là <c>127.0.0.1</c> hoặc <c>localhost</c>, để fixture không
    ///     bao giờ tạo, migrate hay xóa database trên server dùng chung hoặc từ xa. Danh sách nhiều host bị từ chối toàn bộ.
    ///     Thông báo không bao giờ lặp lại chuỗi kết nối hay bất kỳ phần nào của nó.
    /// </summary>
    /// <param name="connectionString">
    ///     (EN) The value of <c>TIHOMO_TEST_PG</c>.<br />
    ///     (VI) Giá trị của <c>TIHOMO_TEST_PG</c>.
    /// </param>
    /// <exception cref="InvalidOperationException">
    ///     (EN) The host is missing or is not exactly a loopback name.<br />
    ///     (VI) Host bị thiếu hoặc không đúng là tên loopback.
    /// </exception>
    internal static void EnsureLoopbackHost(string connectionString)
    {
        var host = new NpgsqlConnectionStringBuilder(connectionString).Host;
        if (host is not ("127.0.0.1" or "localhost"))
            throw new InvalidOperationException(
                "TIHOMO_TEST_PG must use Host=127.0.0.1 or Host=localhost: the fixture creates, migrates and drops a " +
                "database, so it never targets a shared or remote server.");
    }

    public string ConnectionString { get; }
    public DateTime Today { get; }
    public WebApplicationFactory<Program> Factory { get; }

    // A migration test names its starting schema here: a later migration may refuse its Down, so it cannot go back.
    public static async Task<Thm3PostgresFixture> CreateAsync(DateTimeOffset? businessNow = null,
        TimeProvider? timeProvider = null, ILoggerProvider? logs = null, string? targetMigration = null)
    {
        // Match the actual application's timestamp-without-time-zone compatibility setting.
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
        var fixture = new Thm3PostgresFixture(businessNow, timeProvider, logs);
        try
        {
            await using (var administration = new NpgsqlConnection(fixture._administrationConnectionString))
            {
                await administration.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{fixture._databaseName}\"", administration);
                await create.ExecuteNonQueryAsync();
                fixture._databaseCreated = true;
            }

            // The schema comes from the CoreFinance.Migrations set, the same migrations the deploy bundle applies.
            await fixture.MigrateAsync(targetMigration is null ? null : fixture.MigrationId(targetMigration));

            // Starting the real host also requires the runner's actual RabbitMQ, without sending any HTTP request.
            _ = fixture.Factory.Services;
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }

    public Task<string> LoginTokenAsync(string prefix)
    {
        lock (GatewayActorLock)
        {
            var actorIndex = _gatewayActorIndex++;
            return GatewayActors[actorIndex] ??=
                ExternalBackend.LoginThroughGatewayAsync(ExternalBackend.NewUser(prefix));
        }
    }

    public async Task<BackendFinanceClient> LoginAsync(string prefix)
    {
        var token = await LoginTokenAsync(prefix);
        var http = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        http.Timeout = TimeSpan.FromSeconds(90);
        try
        {
            return BackendFinanceClient.Authenticate(http, token);
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    public async Task<T> ReadAsync<T>(Func<CoreFinanceDbContext, Task<T>> read)
    {
        await using var database = NewDbContext();
        return await read(database);
    }

    public async Task<int> ExecuteSqlAsync(string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        return await command.ExecuteNonQueryAsync();
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        try
        {
            await connection.OpenAsync();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async Task<T> WithOwnerAsync<T>(Guid owner, Func<IServiceProvider, Task<T>> operation)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentUserContext>().InitializeBackgroundOwner(owner);
        return await operation(scope.ServiceProvider);
    }

    public async Task WithOwnerAsync(Guid owner, Func<IServiceProvider, Task> operation)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentUserContext>().InitializeBackgroundOwner(owner);
        await operation(scope.ServiceProvider);
    }

    public Task<WebApplicationFactory<Program>> StartWorkerAsync()
    {
        var worker = CreateFactory(true, false, null);
        _ = worker.Services;
        return Task.FromResult(worker);
    }

    // A second host on the same database whose balance recalculation worker is switched on.
    public Task<WebApplicationFactory<Program>> StartBalanceWorkerAsync()
    {
        var worker = CreateFactory(false, true, null);
        _ = worker.Services;
        return Task.FromResult(worker);
    }

    /// <summary>
    ///     (EN) The id of the one migration that ends with <paramref name="nameSuffix" />. The timestamp of an id is set
    ///     when the migration is generated, so a test names a migration by the rest.<br />
    ///     (VI) Id của migration duy nhất kết thúc bằng <paramref name="nameSuffix" />. Timestamp trong id được đặt lúc sinh
    ///     migration, nên test gọi migration bằng phần còn lại.
    /// </summary>
    /// <param name="nameSuffix">
    ///     (EN) The end of the migration id, for example <c>_AddAccountInitDate</c>.<br />
    ///     (VI) Phần cuối của id migration, ví dụ <c>_AddAccountInitDate</c>.
    /// </param>
    public string MigrationId(string nameSuffix)
    {
        using var context = new CoreFinanceDbContext(
            DesignTimeDbContextFactory.CreateOptions(ConnectionString), _configuration);
        return context.Database.GetMigrations().Single(id => id.EndsWith(nameSuffix, StringComparison.Ordinal));
    }

    /// <summary>
    ///     (EN) Applies the CoreFinance.Migrations set to this fixture's database up to <paramref name="targetMigration" />
    ///     (all pending migrations when it is null; a lower target runs the Down of every later migration). It uses a
    ///     dedicated context built by <see cref="DesignTimeDbContextFactory.CreateOptions" />, because the host's
    ///     DbContext registration carries no migrations assembly.<br />
    ///     (VI) Áp dụng bộ migration CoreFinance.Migrations lên database của fixture này tới <paramref name="targetMigration" />
    ///     (mọi migration còn chờ khi null; đích thấp hơn sẽ chạy Down của mọi migration sau nó). Dùng context riêng dựng bởi
    ///     <see cref="DesignTimeDbContextFactory.CreateOptions" />, vì cấu hình DbContext của host không có migrations assembly.
    /// </summary>
    /// <param name="targetMigration">
    ///     (EN) Target migration id, or null for the latest.<br />
    ///     (VI) Id migration đích, hoặc null để lấy bản mới nhất.
    /// </param>
    public async Task MigrateAsync(string? targetMigration = null)
    {
        await using var migrationContext = new CoreFinanceDbContext(
            DesignTimeDbContextFactory.CreateOptions(ConnectionString), _configuration);
        await migrationContext.GetService<IMigrator>().MigrateAsync(targetMigration);
    }

    private CoreFinanceDbContext NewDbContext() => new(_databaseOptions, _configuration);

    private WebApplicationFactory<Program> CreateFactory(bool enableWorker, bool enableBalanceRecalculation,
        DateTimeOffset? businessNow)
    {
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [$"ConnectionStrings:{CoreFinanceDbContext.DEFAULT_CONNECTION_STRING}"] = ConnectionString,
                    ["RabbitMQ:Host"] = _rabbitHost,
                    ["RabbitMQ:Username"] = _rabbitUsername,
                    ["RabbitMQ:Password"] = _rabbitPassword,
                    ["JwtSettings:SecretKey"] = _jwtSecret,
                    ["JwtSettings:Issuer"] = _jwtIssuer,
                    ["JwtSettings:Audience"] = _jwtAudience,
                    ["DbSettingOptions:EnableSensitiveDataLogging"] = "false",
                    ["RecurringGeneration:Enabled"] = enableWorker.ToString(),
                    ["BalanceRecalculation:Enabled"] = enableBalanceRecalculation.ToString(),
                    // The production bearer event logs headers at Information. Never emit bearer tokens in fixtures.
                    ["Serilog:MinimumLevel:Default"] = "Warning",
                    ["Serilog:MinimumLevel:Override:Microsoft"] = "Warning",
                    ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore.Authentication.JwtBearer"] = "Warning"
                }));
            builder.ConfigureServices(services =>
            {
                // Every live host prints every span of the process to the console, and the runner keeps that output in memory
                // until the TRX logger fails. A sampler does not stop it: a span that one host records is printed by all.
                services.RemoveAll<TracerProvider>();
                // Testing skips the production DbContext registration, not its repositories, UOW or services.
                services.AddDbContext<CoreFinanceDbContext>(options => options
                    .UseNpgsql(ConnectionString)
                    .UseSnakeCaseNamingConvention()
                    .EnableSensitiveDataLogging(false));
                services.PostConfigure<RecurringGenerationSettings>(settings => settings.Enabled = enableWorker);
                services.PostConfigure<BalanceRecalculationSettings>(settings =>
                    settings.Enabled = enableBalanceRecalculation);
                if (_timeProvider is { } clock) services.Replace(ServiceDescriptor.Singleton(clock));
                // Serilog ignores extra providers, so a capturing test replaces the whole logger factory.
                if (_logs is { } logs)
                    services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(_ => new LoggerFactory([logs])));
                services.PostConfigure<MassTransitHostOptions>(options =>
                {
                    options.WaitUntilStarted = true;
                    options.StartTimeout = TimeSpan.FromSeconds(30);
                    options.StopTimeout = TimeSpan.FromSeconds(30);
                });
                if (businessNow is { } now)
                {
                    services.RemoveAll<BusinessCalendar>();
                    services.AddScoped(_ => new BusinessCalendar(new FixedBusinessClock(now)));
                }

                // Existing unit fixtures mutate JwtSettings process variables before Program reads configuration.
                // Override only the actual Bearer scheme's validation options, after every production registration.
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidateAudience = true,
                        ValidateIssuerSigningKey = true,
                        ValidateLifetime = true,
                        RequireExpirationTime = true,
                        RequireSignedTokens = true,
                        ValidIssuer = _jwtIssuer,
                        ValidAudience = _jwtAudience,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtSecret)),
                        ClockSkew = TimeSpan.FromMinutes(5)
                    };
                });
            });
        });
        _factories.Add(factory);
        return factory;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        List<Exception> failures = [];
        for (var index = _factories.Count - 1; index >= 0; index--)
        {
            try
            {
                await _factories[index].DisposeAsync();
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }

        if (_databaseCreated)
        {
            try
            {
                using var ownPool = new NpgsqlConnection(ConnectionString);
                NpgsqlConnection.ClearPool(ownPool);
                await using var administration = new NpgsqlConnection(_administrationConnectionString);
                await administration.OpenAsync();
                // The name is generated privately by this fixture; never target a runner or default database.
                await using var drop = new NpgsqlCommand(
                    $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", administration);
                await drop.ExecuteNonQueryAsync();
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }

        if (failures.Count > 0)
            throw new AggregateException("Could not dispose this fixture's application/database resources.", failures);
    }

    private sealed class FixedBusinessClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
