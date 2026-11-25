using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;

#pragma warning disable CS8618, CS9264

namespace PlanningInvestment.Infrastructure;

/// <summary>
///     Database context for the Planning Investment application (EN)<br />
///     Ngữ cảnh cơ sở dữ liệu cho ứng dụng Lập kế hoạch Đầu tư (VI)
/// </summary>
public class PlanningInvestmentDbContext : DbContext
{
    /// <summary>
    ///     The default connection string name for the database (EN)<br />
    ///     Tên chuỗi kết nối mặc định cho cơ sở dữ liệu (VI)
    /// </summary>
    // ReSharper disable once InconsistentNaming
    public const string DEFAULT_CONNECTION_STRING = "PlanningInvestmentDb";

    // ReSharper disable once NotAccessedField.Local
    private readonly IConfiguration _configuration;

    private readonly ICurrentUserContext? _currentUserContext;

    /// <summary>
    ///     Initializes a new instance of the PlanningInvestmentDbContext class (EN)<br />
    ///     Khởi tạo một phiên bản mới của lớp PlanningInvestmentDbContext (VI)
    /// </summary>
    public PlanningInvestmentDbContext()
    {
    }

    /// <summary>
    ///     Initializes a new instance of the PlanningInvestmentDbContext class with specified options and configuration (EN)
    ///     <br />
    ///     Khởi tạo một phiên bản mới của lớp PlanningInvestmentDbContext với các tùy chọn và cấu hình được chỉ định (VI)
    /// </summary>
    /// <param name="options">The DbContext options (EN)<br />Các tùy chọn DbContext (VI)</param>
    /// <param name="configuration">The application configuration (EN)<br />Cấu hình ứng dụng (VI)</param>
    /// <param name="currentUserContext">
    ///     The owner of the rows this context reads; without it every read is empty (EN)<br />
    ///     Chủ sở hữu của các dòng context này đọc; không có thì mọi lần đọc đều rỗng (VI)
    /// </param>
    public PlanningInvestmentDbContext(DbContextOptions<PlanningInvestmentDbContext> options,
        IConfiguration configuration, ICurrentUserContext? currentUserContext = null) : base(options)
    {
        _configuration = configuration;
        _currentUserContext = currentUserContext;
    }

    /// <summary>
    ///     Gets or sets the DbSet for Debts (EN)<br />
    ///     Lấy hoặc thiết lập DbSet cho các Khoản nợ (VI)
    /// </summary>
    public DbSet<Debt> Debts { get; set; }

    /// <summary>
    ///     Gets or sets the DbSet for debt payments (EN)<br />
    ///     Lấy hoặc thiết lập DbSet cho các thanh toán của khoản nợ (VI)
    /// </summary>
    public DbSet<DebtPayment> DebtPayments { get; set; }

    // Read by the query filters, so EF evaluates it per context instance. Guid.Empty rather than null when there is no
    // owner: a null parameter would be translated to "user_id IS NULL" and expose rows that have no owner.
    private Guid OwnerId => _currentUserContext?.UserId ?? Guid.Empty;

    /// <summary>
    ///     Configures the database model for the Planning Investment context (EN)<br />
    ///     Cấu hình mô hình cơ sở dữ liệu cho ngữ cảnh Lập kế hoạch Đầu tư (VI)
    /// </summary>
    /// <param name="modelBuilder">The model builder instance (EN)<br />Phiên bản xây dựng mô hình (VI)</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // One filter per entity: a second unnamed filter would replace the first. xmin is a system column mapped as row
        // version, so no physical column exists.
        modelBuilder.Entity<Debt>(entity =>
        {
            entity.HasQueryFilter(debt => debt.IsDeleted == null && debt.UserId == OwnerId);
            entity.Property<uint>("xmin").IsRowVersion();
            entity.Property(debt => debt.LabelsSyncPending).HasDefaultValue(false);
        });

        modelBuilder.Entity<DebtPayment>(entity =>
        {
            entity.HasQueryFilter(payment => payment.IsDeleted == null && payment.UserId == OwnerId);
            entity.Property<uint>("xmin").IsRowVersion();
            entity.HasOne<Debt>().WithMany().HasForeignKey(payment => payment.DebtId).OnDelete(DeleteBehavior.Restrict);

            // The owner is part of every unique key, so nobody can reserve an id that belongs to someone else.
            entity.HasIndex(payment => new { payment.UserId, payment.ClientIdempotencyKey })
                .IsUnique()
                .HasDatabaseName("ux_debt_payments_user_client_key");
            var live = $"status <> {(int)DebtPaymentStatus.Cancelled}";
            entity.HasIndex(payment => new { payment.UserId, payment.TransactionId })
                .IsUnique()
                .HasFilter(live)
                .HasDatabaseName("ux_debt_payments_user_transaction");
            entity.HasIndex(payment => new { payment.UserId, payment.ExpectedTransactionId })
                .IsUnique()
                .HasFilter(live)
                .HasDatabaseName("ux_debt_payments_user_expected_transaction");
            entity.HasIndex(payment => new { payment.DebtId, payment.Status })
                .HasDatabaseName("ix_debt_payments_debt_status");
        });
    }

    /// <summary>
    ///     Configures the database connection if not already configured (EN)<br />
    ///     Cấu hình kết nối cơ sở dữ liệu nếu chưa được cấu hình (VI)
    /// </summary>
    /// <param name="optionsBuilder">The options builder (EN)<br />Trình xây dựng tùy chọn (VI)</param>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (optionsBuilder.IsConfigured)
            return;
        var connectionString = _configuration.GetConnectionString(DEFAULT_CONNECTION_STRING);
        optionsBuilder.UseNpgsql(connectionString);
    }
}
