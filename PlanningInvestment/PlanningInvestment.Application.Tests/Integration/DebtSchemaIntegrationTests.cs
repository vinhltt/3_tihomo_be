using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;
using PlanningInvestment.Domain.UnitOfWorks;
using Tests.Shared.Helpers;

namespace PlanningInvestment.Application.Tests.Integration;

/// <summary>
///     Default-deny host, owner isolation, audit, locking and the debt schema on real PostgreSQL. (EN)<br />
///     Host mặc định từ chối, cách ly chủ sở hữu, audit, khóa và schema khoản nợ trên PostgreSQL thật. (VI)
/// </summary>
[Trait("Category", "Characterization")]
public class DebtSchemaIntegrationTests
{
    private const string PreviousMigration = "20250623004833_AddSnakeCaseNamingConvention";

    // ------------------------------------------------------------------ host

    [Theory]
    [InlineData("/probe/marked")]
    [InlineData("/probe/unmarked")]
    public async Task Request_Should_Return_401_When_There_Is_No_Token(string path)
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync();
        using var http = fixture.Client();

        (await http.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/probe/marked")]
    [InlineData("/probe/unmarked")]
    public async Task Request_Should_Return_403_When_The_Token_Subject_Is_Not_An_Owner(string path)
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync();
        using var owner = fixture.Client(fixture.Token(Guid.NewGuid().ToString()));
        (await owner.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.OK, "the control call has an owner");

        foreach (var subject in new[] { "not-a-guid", Guid.Empty.ToString() })
        {
            using var http = fixture.Client(fixture.Token(subject));
            (await http.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.Forbidden, subject);
        }
    }

    [Fact]
    public async Task Every_Endpoint_Should_Require_Authorization_Except_Health_And_Weather()
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync();
        await using var factory = fixture.CreateFactory(ExternalBackend.Require("TIHOMO_TEST_JWT_SECRET"), false);
        using var http = factory.CreateClient();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        endpoints.Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null)
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Should().BeEquivalentTo("/health", "/weatherforecast");
        endpoints.Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() == null
                                    && endpoint.Metadata.GetMetadata<IAuthorizeData>() == null)
            .Should().BeEmpty("every other endpoint carries an authorization mark");
        (await http.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0123456789012345678901234567890")]
    public async Task Host_Should_Not_Start_When_The_Signing_Key_Is_Missing_Or_Short(string? signingKey)
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync();
        var factory = fixture.CreateFactory(signingKey);

        var start = () => factory.CreateClient();

        start.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [InlineData("Host=192.0.2.1;Username=u;Password=secret-value")]
    [InlineData("Host=127.0.0.1,192.0.2.1;Username=u;Password=secret-value")]
    [InlineData("Username=u;Password=secret-value")]
    public void Fixture_Should_Refuse_A_Connection_That_Is_Not_Loopback(string connectionString)
    {
        var guard = () => PlanningInvestmentApiFixture.EnsureLoopbackHost(connectionString);

        guard.Should().Throw<InvalidOperationException>().Which.Message.Should().NotContain("secret-value");
    }

    // ------------------------------------------------------------------ owner isolation and audit

    [Fact]
    public async Task Unfiltered_Query_Should_Return_Only_Live_Rows_Of_The_Token_Owner_When_Owners_Alternate()
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync();
        Guid ownerA = Guid.NewGuid(), ownerB = Guid.NewGuid();
        await SeedDebtAsync(fixture, ownerA, "debt of A");
        await SeedDebtAsync(fixture, ownerA, "deleted debt of A", debt => debt.IsDeleted = "20261124000000");
        await SeedDebtAsync(fixture, ownerB, "debt of B");
        await fixture.ExecuteAsync("""
            INSERT INTO debts (id, name, debt_type, direction, original_amount, initial_balance, current_balance, start_date,
                               is_active, status, schedule_version, pending_operation)
            VALUES (gen_random_uuid(), 'debt without an owner', 0, 0, 1, 1, 1, '2026-01-01', true, 1, 0, 0)
            """);
        using var asA = fixture.Client(fixture.Token(ownerA.ToString()));
        using var asB = fixture.Client(fixture.Token(ownerB.ToString()));

        (await asB.GetFromJsonAsync<string[]>("/probe/debts")).Should().Equal("debt of B");
        (await asA.GetFromJsonAsync<string[]>("/probe/debts")).Should().Equal("debt of A");
        (await asB.GetFromJsonAsync<string[]>("/probe/debts")).Should().Equal("debt of B");

        await using var withoutOwner = fixture.NewDbContext(null);
        (await withoutOwner.Debts.CountAsync()).Should().Be(0, "a context without an owner must not see ownerless rows");
    }

    [Fact]
    public async Task Repository_Should_Write_Utc_Audit_With_The_Owner_And_Refuse_Rows_It_Did_Not_Load()
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync();
        Guid owner = Guid.NewGuid(), other = Guid.NewGuid();
        var before = DateTime.UtcNow.AddSeconds(-1);
        var id = await fixture.AsOwnerAsync(owner, async services =>
        {
            var debt = NewDebt("audited");
            await services.GetRequiredService<IDebtRepository>().CreateAsync(debt);
            return debt.Id;
        });
        await fixture.AsOwnerAsync(owner, async services =>
        {
            var repository = services.GetRequiredService<IDebtRepository>();
            var debt = await repository.GetByIdAsync(id);
            debt!.Notes = "changed";
            return await repository.UpdateAsync(debt);
        });

        await using var context = fixture.NewDbContext(owner);
        var stored = await context.Debts.AsNoTracking().SingleAsync(debt => debt.Id == id);
        stored.UserId.Should().Be(owner);
        stored.CreateBy.Should().Be(owner.ToString());
        stored.UpdateBy.Should().Be(owner.ToString());
        stored.CreatedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
        stored.CreatedAt.Should().BeAfter(before).And.BeBefore(DateTime.UtcNow.AddSeconds(1));
        stored.UpdatedAt.Should().BeOnOrAfter(stored.CreatedAt!.Value);

        // The detached copy names the row of the owner and claims to belong to the caller.
        var copy = NewDebt("stolen");
        copy.Id = id;
        copy.UserId = other;
        var steal = () => fixture.AsOwnerAsync(other, services =>
            services.GetRequiredService<IDebtRepository>().UpdateAsync(copy));
        await steal.Should().ThrowAsync<UnauthorizedAccessException>();
        (await fixture.AsOwnerAsync(other, services =>
            services.GetRequiredService<IDebtRepository>().DeleteHardAsync(id))).Should().Be(0);
        (await context.Debts.AsNoTracking().SingleAsync(debt => debt.Id == id)).Name.Should().Be("audited");
    }

    // ------------------------------------------------------------------ locking and the balance

    [Fact]
    public async Task GetForUpdate_Should_Lock_The_Row_Of_The_Owner_And_Read_Committed_Values()
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync();
        var owner = Guid.NewGuid();
        var id = await SeedDebtAsync(fixture, owner, "locked");
        var deleted = await SeedDebtAsync(fixture, owner, "deleted", debt => debt.IsDeleted = "20261124000000");

        await fixture.AsOwnerAsync(owner, async services =>
        {
            var repository = services.GetRequiredService<IDebtRepository>();
            var unlocked = () => repository.GetForUpdateAsync(id);
            await unlocked.Should().ThrowAsync<InvalidOperationException>("a lock needs a transaction");

            var stale = await repository.GetByIdAsync(id);
            await fixture.ExecuteAsync($"UPDATE debts SET current_balance = 400 WHERE id = '{id}'");
            await using var transaction = await services.GetRequiredService<IUnitOfWork>().BeginTransactionAsync();
            var locked = await repository.GetForUpdateAsync(id);

            stale!.CurrentBalance.Should().Be(1000m);
            locked!.CurrentBalance.Should().Be(400m, "the lock must not return the copy read before it");
            (await repository.GetForUpdateAsync(deleted)).Should().BeNull();
            var contend = () => fixture.ExecuteAsync($"SELECT 1 FROM debts WHERE id = '{id}' FOR UPDATE NOWAIT");
            (await contend.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("55P03");
            return true;
        });

        (await fixture.AsOwnerAsync(Guid.NewGuid(), async services =>
        {
            await using var transaction = await services.GetRequiredService<IUnitOfWork>().BeginTransactionAsync();
            return await services.GetRequiredService<IDebtRepository>().GetForUpdateAsync(id);
        })).Should().BeNull("another owner must not be able to lock the row");
    }

    [Fact]
    public async Task TryApplyPayment_Should_Reduce_The_Balance_Once_And_Never_Below_Zero()
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync();
        var owner = Guid.NewGuid();
        var debtId = await SeedDebtAsync(fixture, owner, "applied");
        var applied = await SeedPaymentAsync(fixture, owner, debtId, 600m);
        var counted = await SeedPaymentAsync(fixture, owner, debtId, 300m, payment => payment.CountedInInitialBalance = true);
        var tooLarge = await SeedPaymentAsync(fixture, owner, debtId, 500m);
        var day = new DateOnly(2026, 11, 24);
        Task<bool> Apply(Guid caller, Guid paymentId, DebtPaymentStatus target) => fixture.AsOwnerAsync(caller,
            async services =>
            {
                await using var transaction = await services.GetRequiredService<IUnitOfWork>().BeginTransactionAsync();
                var done = await services.GetRequiredService<IDebtRepository>()
                    .TryApplyPaymentAsync(debtId, paymentId, target, Guid.NewGuid(), day);
                if (done) await transaction.CommitAsync();
                return done;
            });

        (await fixture.AsOwnerAsync(owner, services => services.GetRequiredService<IDebtRepository>()
            .GetPendingPrincipalAsync(debtId))).Should().Be(1100m, "counted payments never reduce the balance");
        (await Apply(Guid.NewGuid(), applied, DebtPaymentStatus.Applied)).Should().BeFalse("the caller is not the owner");
        (await Apply(owner, applied, DebtPaymentStatus.Applied)).Should().BeTrue();
        (await Apply(owner, applied, DebtPaymentStatus.Applied)).Should().BeFalse("it is no longer pending");
        (await Apply(owner, counted, DebtPaymentStatus.CountedInInitialBalance)).Should().BeTrue();
        (await Apply(owner, tooLarge, DebtPaymentStatus.Applied)).Should().BeFalse("the balance is too small");

        await using var context = fixture.NewDbContext(owner);
        (await context.Debts.SingleAsync()).CurrentBalance.Should().Be(400m);
        var payments = await context.DebtPayments.ToDictionaryAsync(payment => payment.Id);
        payments[applied].Status.Should().Be(DebtPaymentStatus.Applied);
        payments[applied].PaymentDate.Should().Be(day);
        payments[counted].Status.Should().Be(DebtPaymentStatus.CountedInInitialBalance);
        payments[tooLarge].Status.Should().Be(DebtPaymentStatus.Pending);
        payments[tooLarge].TransactionId.Should().BeNull("the caller rolled back");
    }

    // ------------------------------------------------------------------ schema

    [Fact]
    public async Task Indexes_Should_Have_The_Declared_Columns_And_Conditions()
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync();
        var definitions = new Dictionary<string, string>();
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("""
            SELECT c.relname, pg_get_indexdef(i.indexrelid) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid
            WHERE i.indrelid = 'debt_payments'::regclass
            """, connection);
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) definitions[reader.GetString(0)] = reader.GetString(1);

        definitions["ix_debt_payments_debt_status"].Should().EndWith("USING btree (debt_id, status)");
        definitions["ux_debt_payments_user_client_key"].Should()
            .StartWith("CREATE UNIQUE INDEX").And.EndWith("USING btree (user_id, client_idempotency_key)");
        definitions["ux_debt_payments_user_transaction"].Should()
            .StartWith("CREATE UNIQUE INDEX").And.EndWith("USING btree (user_id, transaction_id) WHERE (status <> 3)");
        definitions["ux_debt_payments_user_expected_transaction"].Should().StartWith("CREATE UNIQUE INDEX")
            .And.EndWith("USING btree (user_id, expected_transaction_id) WHERE (status <> 3)");
    }

    [Fact]
    public async Task Transaction_Should_Be_Linked_Once_Per_Owner_And_Be_Free_Again_After_A_Cancellation()
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync();
        Guid ownerA = Guid.NewGuid(), ownerB = Guid.NewGuid(), transactionId = Guid.NewGuid();
        var debtA = await SeedDebtAsync(fixture, ownerA, "A");
        var debtB = await SeedDebtAsync(fixture, ownerB, "B");
        void Link(DebtPayment payment) => payment.TransactionId = transactionId;

        await SeedPaymentAsync(fixture, ownerB, debtB, 10m, Link);
        var first = await SeedPaymentAsync(fixture, ownerA, debtA, 10m, Link);
        var duplicate = () => SeedPaymentAsync(fixture, ownerA, debtA, 10m, Link);
        (await duplicate.Should().ThrowAsync<DbUpdateException>())
            .Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.ConstraintName.Should().Be("ux_debt_payments_user_transaction");

        await fixture.ExecuteAsync($"UPDATE debt_payments SET status = 3 WHERE id = '{first}'");
        await SeedPaymentAsync(fixture, ownerA, debtA, 10m, Link);
    }

    [Fact]
    public async Task Migration_Should_Backfill_Existing_Debts_And_Keep_The_Name_Of_The_Other_Party_Both_Ways()
    {
        await using var fixture = await PlanningInvestmentApiFixture.CreateAsync(PreviousMigration);
        var active = Guid.NewGuid();
        var closed = Guid.NewGuid();
        // 18:30 UTC is already the next calendar day in UTC+7.
        await fixture.ExecuteAsync($"""
            INSERT INTO debts (id, user_id, name, debt_type, original_amount, current_balance, creditor, is_active, created_at)
            VALUES ('{active}', gen_random_uuid(), 'active', 1, 1000, 750, 'Bank A', true, '2026-10-05 18:30:00+00'),
                   ('{closed}', NULL, 'closed', 1, 500, 0, NULL, false, NULL)
            """);

        await using (var context = fixture.NewDbContext(null)) await context.Database.MigrateAsync();

        string Row(Guid id) => $"""
            SELECT concat_ws('|', direction, initial_balance, start_date, status, schedule_version, pending_operation,
                             labels_sync_pending, coalesce(counterparty, '-'), coalesce(schedule_method::text, '-'))
            FROM debts WHERE id = '{id}'
            """;
        (await fixture.ScalarAsync<string>(Row(active))).Should().Be("0|750.00|2026-10-06|1|0|0|f|Bank A|-");
        var today = await fixture.ScalarAsync<string>("SELECT ((now() AT TIME ZONE INTERVAL '7 hours')::date)::text");
        (await fixture.ScalarAsync<string>(Row(closed))).Should().Be($"0|0.00|{today}|3|0|0|f|-|-");

        await using (var context = fixture.NewDbContext(null)) await context.Database.MigrateAsync(PreviousMigration);
        (await fixture.ScalarAsync<string>($"SELECT creditor FROM debts WHERE id = '{active}'")).Should().Be("Bank A");
        (await fixture.ScalarAsync<bool>("SELECT to_regclass('debt_payments') IS NULL")).Should().BeTrue();

        await using (var context = fixture.NewDbContext(null)) await context.Database.MigrateAsync();
        (await fixture.ScalarAsync<string>(Row(active))).Should().Be("0|750.00|2026-10-06|1|0|0|f|Bank A|-");
    }

    private static Debt NewDebt(string name) => new()
    {
        Id = Guid.CreateVersion7(), Name = name, DebtType = DebtType.PersonalLoan, OriginalAmount = 1000m,
        InitialBalance = 1000m, CurrentBalance = 1000m, StartDate = new DateOnly(2026, 11, 1)
    };

    private static async Task<Guid> SeedDebtAsync(PlanningInvestmentApiFixture fixture, Guid owner, string name,
        Action<Debt>? configure = null)
    {
        var debt = NewDebt(name);
        debt.UserId = owner;
        configure?.Invoke(debt);
        await using var context = fixture.NewDbContext(owner);
        context.Debts.Add(debt);
        await context.SaveChangesAsync();
        return debt.Id;
    }

    private static async Task<Guid> SeedPaymentAsync(PlanningInvestmentApiFixture fixture, Guid owner, Guid debtId,
        decimal principal, Action<DebtPayment>? configure = null)
    {
        var payment = new DebtPayment
        {
            Id = Guid.CreateVersion7(), UserId = owner, DebtId = debtId, Principal = principal,
            ClientIdempotencyKey = Guid.NewGuid()
        };
        configure?.Invoke(payment);
        await using var context = fixture.NewDbContext(owner);
        context.DebtPayments.Add(payment);
        await context.SaveChangesAsync();
        return payment.Id;
    }
}
