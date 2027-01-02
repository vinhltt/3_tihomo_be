using CoreFinance.Api.Configuration;
using CoreFinance.Api.Consumers;

namespace CoreFinance.Api.Infrastructures.ServicesExtensions;

/// <summary>
///     (EN) Registers the import persistence feature: settings read at startup and the batch processor.<br />
///     (VI) Đăng ký tính năng ghi import: cấu hình đọc khi khởi động và bộ xử lý lô.
/// </summary>
public static class ImportPersistenceExtensions
{
    /// <summary>
    ///     (EN) Binds <see cref="ImportPersistenceSettings" /> at startup, so a value of Enabled that is not a boolean stops
    ///     the host, and adds <see cref="ImportBatchProcessor" />.<br />
    ///     (VI) Liên kết <see cref="ImportPersistenceSettings" /> khi khởi động, nên giá trị Enabled không phải boolean làm
    ///     host dừng, và thêm <see cref="ImportBatchProcessor" />.
    /// </summary>
    /// <param name="services">(EN) The service collection.<br />(VI) Tập dịch vụ.</param>
    /// <param name="configuration">(EN) The host configuration holding the section.<br />(VI) Cấu hình host chứa section.</param>
    /// <returns>(EN) The same service collection.<br />(VI) Chính tập dịch vụ đó.</returns>
    public static IServiceCollection AddImportPersistence(this IServiceCollection services,
        IConfiguration configuration)
    {
        // Binding at startup rejects a value that is not a boolean, before the bus takes any message.
        services.AddOptions<ImportPersistenceSettings>()
            .Bind(configuration.GetSection(ImportPersistenceSettings.SectionName))
            .ValidateOnStart();
        services.AddSingleton<ImportBatchProcessor>();
        return services;
    }
}
