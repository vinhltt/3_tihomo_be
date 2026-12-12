using MoneyManagement.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MoneyManagement.Migrations;

/// <summary>
///     (EN) Builds <see cref="MoneyManagementDbContext" /> for the EF tools (<c>dotnet ef</c>) and for tests, with the same
///     provider options as the API registers at run time, so the model the tools see matches the live one.
///     The connection string comes from <c>MONEYMANAGEMENT_DB_CONNECTION_STRING</c>; when it is unset a placeholder
///     without a password is used, which is enough for <c>migrations add/list --no-connect/script</c>.<br />
///     (VI) Dựng <see cref="MoneyManagementDbContext" /> cho công cụ EF (<c>dotnet ef</c>) và cho test, với đúng các tùy chọn
///     provider mà API đăng ký lúc chạy, để model công cụ thấy khớp với model thật. Chuỗi kết nối lấy từ
///     <c>MONEYMANAGEMENT_DB_CONNECTION_STRING</c>; khi chưa đặt thì dùng chuỗi giữ chỗ không có mật khẩu, đủ cho
///     <c>migrations add/list --no-connect/script</c>.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<MoneyManagementDbContext>
{
    /// <summary>
    ///     (EN) Name of the environment variable that holds the Npgsql connection string.<br />
    ///     (VI) Tên biến môi trường chứa chuỗi kết nối Npgsql.
    /// </summary>
    public const string ConnectionStringVariable = "MONEYMANAGEMENT_DB_CONNECTION_STRING";

    private const string PlaceholderConnectionString = "Host=localhost;Port=5432;Database=moneymanagement;Username=postgres";

    /// <inheritdoc />
    public MoneyManagementDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        if (string.IsNullOrWhiteSpace(connectionString)) connectionString = PlaceholderConnectionString;

        return new MoneyManagementDbContext(CreateOptions(connectionString), null!);
    }

    /// <summary>
    ///     (EN) Creates the DbContext options used by the EF tools, the migration bundle and tests.<br />
    ///     (VI) Tạo các tùy chọn DbContext dùng cho công cụ EF, bundle migration và test.
    /// </summary>
    /// <param name="connectionString">
    ///     The Npgsql connection string. (EN)<br />
    ///     Chuỗi kết nối Npgsql. (VI)
    /// </param>
    public static DbContextOptions<MoneyManagementDbContext> CreateOptions(string connectionString)
    {
        return new DbContextOptionsBuilder<MoneyManagementDbContext>()
            .UseNpgsql(
                connectionString,
                npgsqlOptions =>
                    npgsqlOptions.MigrationsAssembly(typeof(DesignTimeDbContextFactory).Assembly.GetName().Name))
            .UseSnakeCaseNamingConvention()
            .Options;
    }
}
