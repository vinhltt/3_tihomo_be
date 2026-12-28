using CoreFinance.Api.BackgroundServices;
using CoreFinance.Application.Configuration;

namespace CoreFinance.Api.Infrastructures.ServicesExtensions;

/// <summary>
///     (EN) Registers the balance recalculation feature: its settings and the background worker.<br />
///     (VI) Đăng ký tính năng tính lại số dư: cấu hình và worker nền.
/// </summary>
public static class BalanceRecalculationExtensions
{
    /// <summary>
    ///     (EN) Binds <see cref="BalanceRecalculationSettings" /> and adds <see cref="BalanceRecalculationWorker" />.<br />
    ///     (VI) Liên kết <see cref="BalanceRecalculationSettings" /> và thêm <see cref="BalanceRecalculationWorker" />.
    /// </summary>
    /// <param name="services">(EN) The service collection.<br />(VI) Tập dịch vụ.</param>
    /// <param name="configuration">(EN) The host configuration holding the section.<br />(VI) Cấu hình host chứa section.</param>
    /// <returns>(EN) The same service collection.<br />(VI) Chính tập dịch vụ đó.</returns>
    public static IServiceCollection AddBalanceRecalculation(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<BalanceRecalculationSettings>()
            .Bind(configuration.GetSection(BalanceRecalculationSettings.SectionName));
        services.AddHostedService<BalanceRecalculationWorker>();
        return services;
    }
}
