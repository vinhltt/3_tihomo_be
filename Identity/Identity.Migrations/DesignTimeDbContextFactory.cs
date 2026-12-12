using Identity.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Identity.Migrations;

/// <summary>
///     (EN) Builds <see cref="IdentityDbContext" /> for the EF tools (<c>dotnet ef</c>) and for tests, with the same
///     provider options as the API registers at run time, so the model the tools see matches the live one.
///     The connection string comes from <c>IDENTITY_DB_CONNECTION_STRING</c>; when it is unset a placeholder
///     without a password is used, which is enough for <c>migrations add/list --no-connect/script</c>.<br />
///     (VI) Dựng <see cref="IdentityDbContext" /> cho công cụ EF (<c>dotnet ef</c>) và cho test, với đúng các tùy chọn
///     provider mà API đăng ký lúc chạy, để model công cụ thấy khớp với model thật. Chuỗi kết nối lấy từ
///     <c>IDENTITY_DB_CONNECTION_STRING</c>; khi chưa đặt thì dùng chuỗi giữ chỗ không có mật khẩu, đủ cho
///     <c>migrations add/list --no-connect/script</c>.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<IdentityDbContext>
{
    /// <summary>
    ///     (EN) Name of the environment variable that holds the Npgsql connection string.<br />
    ///     (VI) Tên biến môi trường chứa chuỗi kết nối Npgsql.
    /// </summary>
    public const string ConnectionStringVariable = "IDENTITY_DB_CONNECTION_STRING";

    private const string PlaceholderConnectionString = "Host=localhost;Port=5432;Database=identity;Username=postgres";

    /// <inheritdoc />
    public IdentityDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        if (string.IsNullOrWhiteSpace(connectionString)) connectionString = PlaceholderConnectionString;

        return new IdentityDbContext(CreateOptions(connectionString), null!);
    }

    /// <summary>
    ///     (EN) Creates the DbContext options used by the EF tools, the migration bundle and tests.<br />
    ///     (VI) Tạo các tùy chọn DbContext dùng cho công cụ EF, bundle migration và test.
    /// </summary>
    /// <param name="connectionString">
    ///     The Npgsql connection string. (EN)<br />
    ///     Chuỗi kết nối Npgsql. (VI)
    /// </param>
    public static DbContextOptions<IdentityDbContext> CreateOptions(string connectionString)
    {
        return new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql(
                connectionString,
                npgsqlOptions =>
                    npgsqlOptions.MigrationsAssembly(typeof(DesignTimeDbContextFactory).Assembly.GetName().Name))
            .UseSnakeCaseNamingConvention()
            .Options;
    }
}
