using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.UnitOfWorks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Shared.EntityFramework.Extensions;

#pragma warning disable CS8618, CS9264

namespace CoreFinance.Infrastructure;

/// <summary>
///     (EN) Represents the database context for the Core Finance application.<br />
///     (VI) Biểu thị ngữ cảnh cơ sở dữ liệu cho ứng dụng Core Finance.
/// </summary>
public class CoreFinanceDbContext : DbContext
{
    /// <summary>
    ///     (EN) The default connection string name for the database.<br />
    ///     (VI) Tên chuỗi kết nối mặc định cho cơ sở dữ liệu.
    /// </summary>
    public const string DEFAULT_CONNECTION_STRING = "CoreFinanceDb";

    // ReSharper disable once NotAccessedField.Local
    private readonly IConfiguration _configuration;

    /// <summary>
    ///     (EN) Initializes a new instance of the <see cref="CoreFinanceDbContext" /> class.<br />
    ///     (VI) Khởi tạo một phiên bản mới của lớp <see cref="CoreFinanceDbContext" />.
    /// </summary>
    public CoreFinanceDbContext()
    {
    }
    public CoreFinanceDbContext(DbContextOptions<CoreFinanceDbContext> options)
    {
    }

    /// <summary>
    ///     (EN) Initializes a new instance of the <see cref="CoreFinanceDbContext" /> class with specified options and
    ///     configuration.<br />
    ///     (VI) Khởi tạo một phiên bản mới của lớp <see cref="CoreFinanceDbContext" /> với các tùy chọn và cấu hình được chỉ
    ///     định.
    /// </summary>
    /// <param name="options">
    ///     The DbContext options. (EN)<br />
    ///     Các tùy chọn DbContext. (VI)
    /// </param>
    /// <param name="configuration">
    ///     The application configuration. (EN)<br />
    ///     Cấu hình ứng dụng. (VI)
    /// </param>
    public CoreFinanceDbContext(DbContextOptions<CoreFinanceDbContext> options,
        IConfiguration configuration) : base(options)
    {
        _configuration = configuration;
    }

    /// <summary>
    ///     (EN) Gets or sets the DbSet for Accounts.<br />
    ///     (VI) Lấy hoặc thiết lập DbSet cho các Tài khoản.
    /// </summary>
    public DbSet<Account> Accounts { get; set; }

    /// <summary>
    ///     (EN) Gets or sets the DbSet for Transactions.<br />
    ///     (VI) Lấy hoặc thiết lập DbSet cho các Giao dịch.
    /// </summary>
    public DbSet<Transaction> Transactions { get; set; }

    /// <summary>
    ///     (EN) Gets or sets the DbSet for ExpectedTransactions.<br />
    ///     (VI) Lấy hoặc thiết lập DbSet cho các Giao dịch Dự kiến.
    /// </summary>
    public DbSet<ExpectedTransaction> ExpectedTransactions { get; set; }

    /// <summary>
    ///     (EN) Gets or sets the DbSet for RecurringTransactionTemplates.<br />
    ///     (VI) Lấy hoặc thiết lập DbSet cho các Mẫu Giao dịch Định kỳ.
    /// </summary>
    public DbSet<RecurringTransactionTemplate> RecurringTransactionTemplates { get; set; }

    /// <summary>
    ///     (EN) Gets or sets the DbSet for AccountBalanceStates.<br />
    ///     (VI) Lấy hoặc thiết lập DbSet cho các dấu tính lại số dư.
    /// </summary>
    public DbSet<AccountBalanceState> AccountBalanceStates { get; set; }

    /// <summary>
    ///     (EN) Gets or sets the DbSet for IdempotencyRecords.<br />
    ///     (VI) Lấy hoặc thiết lập DbSet cho các bản ghi chống gửi trùng.
    /// </summary>
    public DbSet<IdempotencyRecord> IdempotencyRecords { get; set; }

    /// <summary>
    ///     (EN) Saves the changes; a write refused by the balance lock triggers throws <see cref="BalanceLockException" />.
    ///     <br />
    ///     (VI) Lưu thay đổi; thao tác ghi bị trigger khóa số dư từ chối sẽ ném <see cref="BalanceLockException" />.
    /// </summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        catch (Exception exception) when (TranslateBalanceLock(exception) is { } refusal)
        {
            throw refusal;
        }
    }

    /// <summary>
    ///     (EN) The refusal of a balance lock trigger (BL001 or BL002) behind an exception, or null. The database message is
    ///     only the date locked through.<br />
    ///     (VI) Lỗi từ chối của trigger khóa số dư (BL001 hoặc BL002) nằm sau exception, hoặc null. Thông báo từ cơ sở dữ
    ///     liệu chỉ là ngày đã khóa tới.
    /// </summary>
    internal static BalanceLockException? TranslateBalanceLock(Exception exception)
    {
        if (exception.GetBaseException() is not PostgresException error)
            return null;

        return error.SqlState switch
        {
            "BL001" => new BalanceLockException(CoreFinanceErrorCodes.TransactionBalanceLocked,
                string.Format(CoreFinanceMessages.TransactionBalanceLockedFormat, error.MessageText), exception),
            "BL002" => new BalanceLockException(CoreFinanceErrorCodes.AccountHasLockedTransactions,
                string.Format(CoreFinanceMessages.AccountHasLockedTransactionsFormat, error.MessageText), exception),
            _ => null
        };
    }

    /// <summary>
    ///     (EN) Configures the database context.<br />
    ///     (VI) Cấu hình ngữ cảnh cơ sở dữ liệu.
    /// </summary>
    /// <param name="optionsBuilder">
    ///     The options builder. (EN)<br />
    ///     Bộ xây dựng tùy chọn. (VI)
    /// </param>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (optionsBuilder.IsConfigured)
            return;
        var connectionString = _configuration.GetConnectionString(DEFAULT_CONNECTION_STRING);
        optionsBuilder.UseNpgsql(connectionString);
    }

    protected override void OnModelCreating(
        ModelBuilder modelBuilder
    )
    {
        modelBuilder.UseQueryFilter();

        // Configure Account entity
        modelBuilder.Entity<Account>(entity =>
        {
            // Add unique index on Code (partial index for nullable column)
            // (EN) Unique index ensures no duplicate codes across accounts
            // (VI) Index duy nhất đảm bảo không có mã trùng lặp giữa các tài khoản
            entity.HasIndex(a => a.Code)
                  .IsUnique()
                  .HasFilter("code IS NOT NULL")  // PostgreSQL syntax, snake_case naming
                  .HasDatabaseName("ix_accounts_code");
        });

        modelBuilder.Entity<Transaction>(entity =>
        {
            // (EN) PostgreSQL xmin system column as row version, no physical column (see ExpectedTransaction below).
            // (VI) Cột hệ thống xmin của PostgreSQL làm row version, không có cột vật lý (xem ExpectedTransaction bên dưới).
            entity.Property(t => t.Version).IsRowVersion();

            entity.Property(t => t.IsBalanceLocked).HasDefaultValue(false);

            entity.Property(t => t.DebtLinkPermanent).HasDefaultValue(false);

            // (EN) One transaction per creation reference and per debt link of an owner, tombstones included.
            // (VI) Mỗi ref tạo và mỗi liên kết nợ của một owner chỉ có một giao dịch, kể cả bản đã xóa mềm.
            entity.HasIndex(t => new { t.UserId, t.DebtCreationRef })
                  .IsUnique()
                  .HasFilter("debt_creation_ref IS NOT NULL")
                  .HasDatabaseName("ux_transactions_user_debt_creation_ref");
            entity.HasIndex(t => new { t.UserId, t.DebtLinkId })
                  .IsUnique()
                  .HasFilter("debt_link_id IS NOT NULL")
                  .HasDatabaseName("ux_transactions_user_debt_link");

            // (EN) Lookup of every transaction of a debt.
            // (VI) Tra cứu mọi giao dịch của một khoản nợ.
            entity.HasIndex(t => new { t.UserId, t.DebtId })
                  .HasFilter("debt_id IS NOT NULL")
                  .HasDatabaseName("ix_transactions_user_debt");
        });

        modelBuilder.Entity<ExpectedTransaction>(entity =>
        {
            // (EN) PostgreSQL xmin system column as row version: changes on every UPDATE, including soft delete.
            //      Npgsql maps a uint row version to xmin, so no physical column is created.
            // (VI) Cột hệ thống xmin của PostgreSQL làm row version: đổi ở mọi UPDATE, kể cả xóa mềm.
            //      Npgsql ánh xạ row version kiểu uint sang xmin, không tạo cột vật lý.
            entity.Property<uint>("xmin").IsRowVersion();

            // (EN) One expected transaction per actual transaction, tombstones included.
            //      ux_expected_template_day (template + calendar day) is an expression index created by migration SQL.
            // (VI) Mỗi giao dịch thực chỉ gắn một giao dịch dự kiến, kể cả bản đã xóa mềm.
            //      ux_expected_template_day (mẫu + ngày lịch) là expression index tạo bằng SQL trong migration.
            entity.HasIndex(e => e.ActualTransactionId)
                  .IsUnique()
                  .HasFilter("actual_transaction_id IS NOT NULL")
                  .HasDatabaseName("ux_expected_actual_transaction");

            entity.Property(e => e.CancelledBySettlement).HasDefaultValue(false);

            // (EN) One installment per owner, debt, schedule version and number, tombstones included; also serves lookups
            //      by owner and debt.
            // (VI) Mỗi kỳ duy nhất theo owner, khoản nợ, version lịch và số kỳ, kể cả bản đã xóa mềm; cũng phục vụ tra cứu
            //      theo owner và khoản nợ.
            entity.HasIndex(e => new { e.UserId, e.DebtId, e.DebtScheduleVersion, e.DebtInstallmentNo })
                  .IsUnique()
                  .HasFilter("debt_id IS NOT NULL")
                  .HasDatabaseName("ux_expected_user_debt_version_installment");
        });

        // (EN) At most one recalculation mark per account; it is removed with the account.
        // (VI) Mỗi account tối đa một dấu tính lại; dấu bị xóa theo account.
        modelBuilder.Entity<AccountBalanceState>()
            .HasOne<Account>()
            .WithOne()
            .HasForeignKey<AccountBalanceState>(s => s.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        // (EN) One record per owner, source and key, tombstones included.
        // (VI) Mỗi owner, nguồn và key chỉ có một bản ghi, kể cả bản đã xóa mềm.
        modelBuilder.Entity<IdempotencyRecord>()
            .HasIndex(r => new { r.UserId, r.Source, r.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("ux_idempotency_records_user_source_key");
    }
}