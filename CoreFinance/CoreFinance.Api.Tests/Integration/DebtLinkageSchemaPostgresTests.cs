using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real PostgreSQL + HTTP proof of the debt linkage schema on transactions and expected transactions: unique
///     partial indexes, the lookup index, additive Up/Down, payloads that stay unchanged for ordinary rows, public input
///     that cannot set the linkage, and the fixture's loopback guard. Rows are seeded with raw SQL so the proof does not
///     depend on how the entities spell their members.<br />
///     (VI) Bằng chứng PostgreSQL + HTTP thật cho schema liên kết nợ trên giao dịch và giao dịch dự kiến: unique index
///     partial, index tra cứu, Up/Down cộng thêm, payload giữ nguyên với row thường, input công khai không đặt được liên
///     kết, và guard loopback của fixture. Row được seed bằng SQL thô nên bằng chứng không phụ thuộc cách entity đặt tên
///     thành viên.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class DebtLinkageSchemaPostgresTests
{
    private const string PreviousMigration = "20261007120000_EnforceExpectedTransactionIntegrity";
    private const string DebtLinkageMigration = "20261106090000_AddDebtLinkageToTransactionsAndExpectedTransactions";
    private const string SoftDeletedMarker = "20261123000000";
    private const string GuardTestPassword = "guard-test-secret-value";

    private static readonly DateTime SeededDate = new(2026, 1, 1);

    private static readonly string[] TransactionPayloadDebtFields =
        ["debtId", "debtLinkId", "debtLinkKind", "debtLinkPermanent", "debtCreationRef"];

    private static readonly string[] PeriodPayloadDebtFields =
    [
        "debtId", "debtScheduleVersion", "debtInstallmentNo", "principalAmount", "interestAmount",
        "originalPrincipalAmount", "originalInterestAmount", "cancelledBySettlement", "debtName", "debtCounterparty"
    ];

    private static readonly Dictionary<string, ColumnShape> TransactionDebtColumns = new()
    {
        ["debt_id"] = NullableColumn("uuid"),
        ["debt_link_id"] = NullableColumn("uuid"),
        ["debt_link_kind"] = NullableColumn("integer"),
        ["debt_creation_ref"] = NullableColumn("uuid"),
        ["debt_link_permanent"] = new("boolean", false, "false", null, null, null)
    };

    private static readonly Dictionary<string, ColumnShape> PeriodDebtColumns = new()
    {
        ["debt_id"] = NullableColumn("uuid"),
        ["debt_schedule_version"] = NullableColumn("integer"),
        ["debt_installment_no"] = NullableColumn("integer"),
        ["principal_amount"] = NullableColumn("numeric", precision: 18, scale: 2),
        ["interest_amount"] = NullableColumn("numeric", precision: 18, scale: 2),
        ["original_principal_amount"] = NullableColumn("numeric", precision: 18, scale: 2),
        ["original_interest_amount"] = NullableColumn("numeric", precision: 18, scale: 2),
        ["cancelled_by_settlement"] = new("boolean", false, "false", null, null, null),
        ["debt_name"] = NullableColumn("character varying", maxLength: 200),
        ["debt_counterparty"] = NullableColumn("character varying", maxLength: 200)
    };

    private static readonly Dictionary<string, IndexShape> DebtIndexes = new()
    {
        ["ux_transactions_user_debt_creation_ref"] =
            new("transactions", true, "user_id, debt_creation_ref", "debt_creation_ref IS NOT NULL"),
        ["ux_transactions_user_debt_link"] =
            new("transactions", true, "user_id, debt_link_id", "debt_link_id IS NOT NULL"),
        ["ix_transactions_user_debt"] =
            new("transactions", false, "user_id, debt_id", "debt_id IS NOT NULL"),
        ["ux_expected_user_debt_version_installment"] = new("expected_transactions", true,
            "user_id, debt_id, debt_schedule_version, debt_installment_no", "debt_id IS NOT NULL")
    };

    private static readonly Regex IndexDefinition = new(
        @"^CREATE (?<unique>UNIQUE )?INDEX (?<name>\S+) ON (?:\S+\.)?(?<table>\S+) USING btree " +
        @"\((?<columns>.+?)\)(?: WHERE (?<predicate>.+))?$", RegexOptions.Compiled);

    /// <summary>
    ///     (EN) The creation reference is unique per owner even when the first row is soft-deleted, while another owner
    ///     or another reference on the same owner is accepted.<br />
    ///     (VI) Ref tạo là duy nhất theo owner kể cả khi row đầu đã bị xóa mềm, còn owner khác hoặc ref khác của cùng owner
    ///     vẫn được chấp nhận.
    /// </summary>
    [Fact]
    public async Task Debt_Creation_Ref_Should_Be_Unique_Per_Owner_Even_When_The_First_Row_Is_Soft_Deleted()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();
        var creationRef = Guid.NewGuid();
        await InsertTransactionAsync(fixture, Guid.NewGuid(), owner,
            Uuid("debt_creation_ref", creationRef), Text("is_deleted", SoftDeletedMarker));

        // Act
        Func<Task> sameOwnerSameRef = () => InsertTransactionAsync(fixture, Guid.NewGuid(), owner,
            Uuid("debt_creation_ref", creationRef));
        Func<Task> otherOwnerSameRef = () => InsertTransactionAsync(fixture, Guid.NewGuid(), otherOwner,
            Uuid("debt_creation_ref", creationRef));
        Func<Task> sameOwnerOtherRef = () => InsertTransactionAsync(fixture, Guid.NewGuid(), owner,
            Uuid("debt_creation_ref", Guid.NewGuid()));

        // Assert
        await AssertUniqueViolationAsync(sameOwnerSameRef, "ux_transactions_user_debt_creation_ref");
        await otherOwnerSameRef.Should().NotThrowAsync();
        await sameOwnerOtherRef.Should().NotThrowAsync();
        (await ScalarAsync<long>(fixture,
            "SELECT count(*) FROM transactions WHERE user_id = @owner AND debt_creation_ref = @ref",
            Param("owner", NpgsqlDbType.Uuid, owner), Param("ref", NpgsqlDbType.Uuid, creationRef)))
            .Should().Be(1, "the soft-deleted first row keeps the reference and the rejected duplicate is not stored");
        (await ScalarAsync<long>(fixture,
            "SELECT count(*) FROM transactions WHERE user_id = @owner AND debt_creation_ref = @ref",
            Param("owner", NpgsqlDbType.Uuid, otherOwner), Param("ref", NpgsqlDbType.Uuid, creationRef)))
            .Should().Be(1);
    }

    /// <summary>
    ///     (EN) One owner cannot hold the same link id on two transactions, another owner can, and any number of rows
    ///     without a link are accepted.<br />
    ///     (VI) Một owner không thể giữ cùng link id trên hai giao dịch, owner khác thì được, và số row không có liên kết
    ///     không bị giới hạn.
    /// </summary>
    [Fact]
    public async Task Debt_Link_Id_Should_Be_Unique_Per_Owner_And_Allow_Many_Rows_Without_A_Link()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();
        var debtId = Guid.NewGuid();
        var linkId = Guid.NewGuid();
        await InsertTransactionAsync(fixture, Guid.NewGuid(), owner,
            Uuid("debt_id", debtId), Uuid("debt_link_id", linkId), Int("debt_link_kind", (int)DebtLinkKind.Payment));

        // Act
        Func<Task> sameOwnerSameLink = () => InsertTransactionAsync(fixture, Guid.NewGuid(), owner,
            Uuid("debt_id", Guid.NewGuid()), Uuid("debt_link_id", linkId), Int("debt_link_kind", (int)DebtLinkKind.Payment));
        Func<Task> otherOwnerSameLink = () => InsertTransactionAsync(fixture, Guid.NewGuid(), otherOwner,
            Uuid("debt_id", debtId), Uuid("debt_link_id", linkId), Int("debt_link_kind", (int)DebtLinkKind.Payment));

        // Assert
        await AssertUniqueViolationAsync(sameOwnerSameLink, "ux_transactions_user_debt_link");
        await otherOwnerSameLink.Should().NotThrowAsync();
        for (var index = 0; index < 3; index++)
            await InsertTransactionAsync(fixture, Guid.NewGuid(), owner, Uuid("debt_id", debtId), Uuid("debt_link_id", null));
        (await ScalarAsync<long>(fixture,
            "SELECT count(*) FROM transactions WHERE user_id = @owner AND debt_link_id = @link",
            Param("owner", NpgsqlDbType.Uuid, owner), Param("link", NpgsqlDbType.Uuid, linkId)))
            .Should().Be(1, "the rejected duplicate is not stored");
        (await ScalarAsync<long>(fixture,
            "SELECT count(*) FROM transactions WHERE user_id = @owner AND debt_id = @debt AND debt_link_id IS NULL",
            Param("owner", NpgsqlDbType.Uuid, owner), Param("debt", NpgsqlDbType.Uuid, debtId)))
            .Should().Be(3, "released rows without a link are never constrained");
    }

    /// <summary>
    ///     (EN) Expected periods that belong to no debt are not constrained by the debt version index, even when they
    ///     repeat the same version and installment number.<br />
    ///     (VI) Kỳ dự kiến không thuộc khoản nợ nào không bị index version nợ ràng buộc, kể cả khi lặp cùng version và số
    ///     kỳ.
    /// </summary>
    [Fact]
    public async Task Expected_Periods_Without_A_Debt_Should_Not_Be_Constrained_By_The_Debt_Version_Index()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var owner = Guid.NewGuid();

        // Act
        Func<Task> insertTwoPeriodsWithoutDebt = async () =>
        {
            await InsertPendingPeriodAsync(fixture, Guid.NewGuid(), owner, ScheduleSlot(null, 1, 1));
            await InsertPendingPeriodAsync(fixture, Guid.NewGuid(), owner, ScheduleSlot(null, 1, 1));
        };

        // Assert
        await insertTwoPeriodsWithoutDebt.Should().NotThrowAsync();
        (await ScalarAsync<long>(fixture,
            "SELECT count(*) FROM expected_transactions WHERE user_id = @owner AND debt_id IS NULL " +
            "AND debt_schedule_version = 1 AND debt_installment_no = 1",
            Param("owner", NpgsqlDbType.Uuid, owner))).Should().Be(2);
    }

    /// <summary>
    ///     (EN) Two owners may use the same debt id, version and installment number; the same owner may not, while a
    ///     different version or installment number is accepted.<br />
    ///     (VI) Hai owner có thể dùng cùng debt id, version và số kỳ; cùng owner thì không, còn version hoặc số kỳ khác
    ///     vẫn được chấp nhận.
    /// </summary>
    [Fact]
    public async Task Expected_Debt_Version_And_Installment_Should_Be_Unique_Per_Owner_And_Debt()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();
        var debtId = Guid.NewGuid();
        await InsertPendingPeriodAsync(fixture, Guid.NewGuid(), owner, ScheduleSlot(debtId, 1, 1));

        // Act
        Func<Task> sameOwnerSameSlot = () => InsertPendingPeriodAsync(fixture, Guid.NewGuid(), owner, ScheduleSlot(debtId, 1, 1));
        Func<Task> otherOwnerSameSlot = () => InsertPendingPeriodAsync(fixture, Guid.NewGuid(), otherOwner, ScheduleSlot(debtId, 1, 1));
        Func<Task> sameOwnerNextInstallment = () => InsertPendingPeriodAsync(fixture, Guid.NewGuid(), owner, ScheduleSlot(debtId, 1, 2));
        Func<Task> sameOwnerNextVersion = () => InsertPendingPeriodAsync(fixture, Guid.NewGuid(), owner, ScheduleSlot(debtId, 2, 1));

        // Assert
        await AssertUniqueViolationAsync(sameOwnerSameSlot, "ux_expected_user_debt_version_installment");
        await otherOwnerSameSlot.Should().NotThrowAsync();
        await sameOwnerNextInstallment.Should().NotThrowAsync();
        await sameOwnerNextVersion.Should().NotThrowAsync();
        (await ScalarAsync<long>(fixture,
            "SELECT count(*) FROM expected_transactions WHERE user_id = @owner AND debt_id = @debt",
            Param("owner", NpgsqlDbType.Uuid, owner), Param("debt", NpgsqlDbType.Uuid, debtId)))
            .Should().Be(3, "the rejected duplicate is not stored");
    }

    /// <summary>
    ///     (EN) pg_indexes holds exactly the four debt indexes with the documented table, column order, uniqueness and
    ///     partial predicate, and no other index mentions a debt column.<br />
    ///     (VI) pg_indexes có đúng bốn index nợ với bảng, thứ tự cột, tính duy nhất và predicate partial như đã nêu, và không
    ///     có index nào khác nhắc tới cột nợ.
    /// </summary>
    [Fact]
    public async Task Debt_Linkage_Indexes_Should_Exist_With_The_Documented_Table_Columns_Uniqueness_And_Predicate()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();

        // Act
        var indexes = await ReadIndexesAsync(fixture, DebtIndexes.Keys);
        var indexesMentioningDebt = await ReadIndexNamesMentioningDebtAsync(fixture);

        // Assert
        indexes.Should().BeEquivalentTo(DebtIndexes);
        indexesMentioningDebt.Should().BeEquivalentTo(DebtIndexes.Keys,
            "the unique index already serves the owner and debt lookups, so no separate debt_id index exists");
    }

    /// <summary>
    ///     (EN) Every new column is nullable or has a default, with the documented types, and the two flags default to
    ///     false.<br />
    ///     (VI) Mọi cột mới đều nullable hoặc có default, đúng kiểu đã nêu, và hai cờ mặc định false.
    /// </summary>
    [Fact]
    public async Task Debt_Linkage_Columns_Should_Be_Nullable_Or_Defaulted_With_The_Documented_Types()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();

        // Act
        var transactionColumns = await ReadColumnsAsync(fixture, "transactions", TransactionDebtColumns.Keys);
        var periodColumns = await ReadColumnsAsync(fixture, "expected_transactions", PeriodDebtColumns.Keys);

        // Assert
        transactionColumns.Should().BeEquivalentTo(TransactionDebtColumns);
        periodColumns.Should().BeEquivalentTo(PeriodDebtColumns);
    }

    /// <summary>
    ///     (EN) An ordinary transaction payload (create response, read by id, paged list) contains none of the debt fields.
    ///     JSON drops only null, so a non-nullable flag leaking as false is caught here.<br />
    ///     (VI) Payload giao dịch thường (phản hồi tạo, đọc theo id, danh sách phân trang) không chứa field nợ nào. JSON chỉ
    ///     bỏ null nên cờ không nullable lộ ra thành false sẽ bị bắt ở đây.
    /// </summary>
    [Fact]
    public async Task Ordinary_Transaction_Payload_Should_Omit_Every_Debt_Field()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("debt-linkage-ordinary-transaction");
        var accountId = await api.CreateAccountAsync("Ordinary payload account");
        using var created = await api.PostFormAsync("/api/Transaction", TransactionForm(accountId, fixture.Today));
        var createdContent = await created.Content.ReadAsStringAsync();
        created.StatusCode.Should().Be(HttpStatusCode.OK, createdContent);
        var id = await BackendFinanceClient.IdOf(created);

        // Act
        using var createDocument = JsonDocument.Parse(createdContent);
        var createResponse = createDocument.RootElement;
        var byId = await ReadJsonAsync(api.GetAsync($"/api/Transaction/{id}"));
        var page = await ReadJsonAsync(api.PostJsonAsync("/api/Transaction/filter", PageRequest()));

        // Assert
        AssertOmitsEveryField(createResponse, TransactionPayloadDebtFields, "create response");
        AssertOmitsEveryField(byId, TransactionPayloadDebtFields, "read by id");
        AssertOmitsEveryField(RowOf(page, id), TransactionPayloadDebtFields, "paged list");
    }

    /// <summary>
    ///     (EN) A debt-related transaction returns its linkage in the read-by-id and paged payloads: the debt, the link id,
    ///     the link kind as its name for both kinds, and the permanent flag as false by default or true once closed.<br />
    ///     (VI) Giao dịch liên quan nợ trả liên kết trong payload đọc theo id và phân trang: khoản nợ, link id, loại liên
    ///     kết dạng tên cho cả hai loại, và cờ vĩnh viễn là false mặc định hoặc true khi đã đóng.
    /// </summary>
    [Fact]
    public async Task Debt_Transaction_Payload_Should_Carry_The_Linkage_Values()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("debt-linkage-debt-transaction");
        var accountId = await api.CreateAccountAsync("Debt payload account");
        var debtId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var lockedId = Guid.NewGuid();
        var closedId = Guid.NewGuid();
        // The locked row omits the permanent flag so the database default is what the payload reports.
        await InsertTransactionAsync(fixture, lockedId, api.UserId, Uuid("account_id", accountId),
            Uuid("debt_id", debtId), Uuid("debt_link_id", paymentId), Int("debt_link_kind", (int)DebtLinkKind.Payment));
        await InsertTransactionAsync(fixture, closedId, api.UserId, Uuid("account_id", accountId),
            Uuid("debt_id", debtId), Uuid("debt_link_id", debtId), Int("debt_link_kind", (int)DebtLinkKind.Disbursement),
            Flag("debt_link_permanent", true));

        // Act
        var lockedById = await ReadJsonAsync(api.GetAsync($"/api/Transaction/{lockedId}"));
        var closedById = await ReadJsonAsync(api.GetAsync($"/api/Transaction/{closedId}"));
        var page = await ReadJsonAsync(api.PostJsonAsync("/api/Transaction/filter", PageRequest()));

        // Assert
        foreach (var (source, row) in new[] { ("read by id", lockedById), ("paged list", RowOf(page, lockedId)) })
            AssertDebtTransaction(row, source, debtId, paymentId, DebtLinkKind.Payment, JsonValueKind.False);
        foreach (var (source, row) in new[] { ("read by id", closedById), ("paged list", RowOf(page, closedId)) })
            AssertDebtTransaction(row, source, debtId, debtId, DebtLinkKind.Disbursement, JsonValueKind.True);
    }

    /// <summary>
    ///     (EN) An ordinary expected-transaction payload (read by id, paged list, reminders) contains none of the debt
    ///     fields, including the settlement flag that is false in the database.<br />
    ///     (VI) Payload giao dịch dự kiến thường (đọc theo id, danh sách phân trang, nhắc hạn) không chứa field nợ nào, kể cả
    ///     cờ tất toán đang là false trong database.
    /// </summary>
    [Fact]
    public async Task Ordinary_Expected_Transaction_Payload_Should_Omit_Every_Debt_Field()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("debt-linkage-ordinary-period");
        var id = await api.CreateExpectedAsync(fixture.Today, 100m, description: "Ordinary period");

        // Act
        var byId = await ReadJsonAsync(api.GetAsync($"/api/ExpectedTransaction/{id}"));
        var page = await ReadJsonAsync(api.PostJsonAsync("/api/ExpectedTransaction/filter", PageRequest()));
        var reminders = await ReadJsonAsync(api.GetAsync("/api/ExpectedTransaction/reminders"));

        // Assert
        AssertOmitsEveryField(byId, PeriodPayloadDebtFields, "read by id");
        AssertOmitsEveryField(RowOf(page, id), PeriodPayloadDebtFields, "paged list");
        AssertOmitsEveryField(RowOf(reminders, id), PeriodPayloadDebtFields, "reminders");
    }

    /// <summary>
    ///     (EN) A debt installment returns its schedule values in the read-by-id, paged and reminder payloads: version,
    ///     installment number, current and original principal and interest, labels, and the settlement flag as false by
    ///     default or true when set.<br />
    ///     (VI) Kỳ nợ trả giá trị lịch trong payload đọc theo id, phân trang và nhắc hạn: version, số kỳ, gốc và lãi hiện tại
    ///     và ban đầu, nhãn, và cờ tất toán là false mặc định hoặc true khi được đặt.
    /// </summary>
    [Fact]
    public async Task Debt_Expected_Transaction_Payload_Should_Carry_The_Schedule_Values()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("debt-linkage-debt-period");
        var debtId = Guid.NewGuid();
        var pendingId = Guid.NewGuid();
        var cancelledId = Guid.NewGuid();
        // The pending row omits the settlement flag so the database default is what the payload reports.
        await InsertPeriodAsync(fixture, pendingId, api.UserId, fixture.Today, ExpectedTransactionStatus.Pending, 850m,
        [
            .. ScheduleSlot(debtId, 2, 3),
            Money("principal_amount", 800m), Money("interest_amount", 50m),
            Money("original_principal_amount", 1000m), Money("original_interest_amount", 60m),
            Text("debt_name", "Car loan"), Text("debt_counterparty", "Bank A")
        ]);
        await InsertPeriodAsync(fixture, cancelledId, api.UserId, fixture.Today.AddDays(30), ExpectedTransactionStatus.Cancelled, 450m,
        [
            .. ScheduleSlot(debtId, 2, 4),
            Money("principal_amount", 400m), Money("interest_amount", 50m),
            Money("original_principal_amount", 400m), Money("original_interest_amount", 50m),
            Text("debt_name", "Car loan"), Text("debt_counterparty", "Bank A"),
            Flag("cancelled_by_settlement", true)
        ]);

        // Act
        var pendingById = await ReadJsonAsync(api.GetAsync($"/api/ExpectedTransaction/{pendingId}"));
        var cancelledById = await ReadJsonAsync(api.GetAsync($"/api/ExpectedTransaction/{cancelledId}"));
        var page = await ReadJsonAsync(api.PostJsonAsync("/api/ExpectedTransaction/filter", PageRequest()));
        var reminders = await ReadJsonAsync(api.GetAsync("/api/ExpectedTransaction/reminders"));

        // Assert
        foreach (var (source, row) in new[]
                 {
                     ("read by id", pendingById), ("paged list", RowOf(page, pendingId)), ("reminders", RowOf(reminders, pendingId))
                 })
            AssertDebtPeriod(row, source, debtId, 2, 3, 800m, 50m, 1000m, 60m, JsonValueKind.False);
        foreach (var (source, row) in new[] { ("read by id", cancelledById), ("paged list", RowOf(page, cancelledId)) })
            AssertDebtPeriod(row, source, debtId, 2, 4, 400m, 50m, 400m, 50m, JsonValueKind.True);
    }

    /// <summary>
    ///     (EN) The public transaction create and update forms ignore debt linkage fields: the legitimate edit lands and
    ///     every stored linkage column stays null (the flag stays false).<br />
    ///     (VI) Form tạo và cập nhật giao dịch công khai bỏ qua field liên kết nợ: phần sửa hợp lệ được lưu và mọi cột liên
    ///     kết đã lưu vẫn null (cờ vẫn false).
    /// </summary>
    [Fact]
    public async Task Transaction_Create_And_Update_Should_Ignore_Debt_Linkage_Form_Fields()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("debt-linkage-transaction-form");
        var accountId = await api.CreateAccountAsync("Form account");
        var linkageFields = new Dictionary<string, string>
        {
            ["DebtId"] = Guid.NewGuid().ToString(), ["DebtLinkId"] = Guid.NewGuid().ToString(),
            ["DebtLinkKind"] = nameof(DebtLinkKind.Disbursement), ["DebtCreationRef"] = Guid.NewGuid().ToString(),
            ["DebtLinkPermanent"] = "true"
        };
        var createForm = TransactionForm(accountId, fixture.Today);
        foreach (var field in linkageFields) createForm[field.Key] = field.Value;

        // Act
        using var created = await api.PostFormAsync("/api/Transaction", createForm);
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var id = await BackendFinanceClient.IdOf(created);
        var afterCreate = await ReadRowAsync(fixture, TransactionLinkageSql, Param("id", NpgsqlDbType.Uuid, id));
        var updateForm = TransactionForm(accountId, fixture.Today);
        updateForm["Id"] = id.ToString();
        // The baseline PUT copies the request owner onto the row, so keep the real owner in the form.
        updateForm["UserId"] = api.UserId.ToString();
        updateForm["Description"] = "Edited description";
        foreach (var field in linkageFields) updateForm[field.Key] = field.Value;
        using var updated = await api.PutFormAsync($"/api/Transaction/{id}", updateForm);
        updated.StatusCode.Should().Be(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        var afterUpdate = await ReadRowAsync(fixture, TransactionLinkageSql, Param("id", NpgsqlDbType.Uuid, id));

        // Assert
        afterCreate["description"].Should().Be("Valid transaction");
        AssertNoTransactionLinkage(afterCreate, "create");
        afterUpdate["description"].Should().Be("Edited description", "the legitimate edit of the same request landed");
        AssertNoTransactionLinkage(afterUpdate, "update");
    }

    /// <summary>
    ///     (EN) The public expected-transaction create and update forms ignore debt schedule fields: the legitimate edit
    ///     lands, the amount stays as posted, and every stored debt column stays null (the flag stays false).<br />
    ///     (VI) Form tạo và cập nhật giao dịch dự kiến công khai bỏ qua field lịch nợ: phần sửa hợp lệ được lưu, số tiền giữ
    ///     như đã gửi, và mọi cột nợ đã lưu vẫn null (cờ vẫn false).
    /// </summary>
    [Fact]
    public async Task Expected_Transaction_Create_And_Update_Should_Ignore_Debt_Schedule_Form_Fields()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        using var api = await fixture.LoginAsync("debt-linkage-period-form");
        var scheduleFields = new Dictionary<string, string>
        {
            ["DebtId"] = Guid.NewGuid().ToString(), ["DebtScheduleVersion"] = "3", ["DebtInstallmentNo"] = "4",
            ["PrincipalAmount"] = "700", ["InterestAmount"] = "30", ["OriginalPrincipalAmount"] = "710",
            ["OriginalInterestAmount"] = "35", ["CancelledBySettlement"] = "true", ["DebtName"] = "Injected loan",
            ["DebtCounterparty"] = "Injected bank"
        };
        var createForm = new Dictionary<string, string>
        {
            ["ExpectedDate"] = fixture.Today.ToString("O", CultureInfo.InvariantCulture), ["ExpectedAmount"] = "100",
            ["TransactionType"] = nameof(RecurringTransactionType.Expense), ["Status"] = nameof(ExpectedTransactionStatus.Pending),
            ["Description"] = "Posted period"
        };
        foreach (var field in scheduleFields) createForm[field.Key] = field.Value;

        // Act
        using var created = await api.PostFormAsync("/api/ExpectedTransaction", createForm);
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var id = await BackendFinanceClient.IdOf(created);
        var afterCreate = await ReadRowAsync(fixture, PeriodScheduleSql, Param("id", NpgsqlDbType.Uuid, id));
        var updateForm = new Dictionary<string, string>(scheduleFields) { ["Description"] = "Edited period" };
        using var updated = await api.PutExpectedAsync(id, updateForm);
        updated.StatusCode.Should().Be(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        var afterUpdate = await ReadRowAsync(fixture, PeriodScheduleSql, Param("id", NpgsqlDbType.Uuid, id));

        // Assert
        afterCreate["description"].Should().Be("Posted period");
        afterCreate["expected_amount"].Should().Be(100m, "the amount is the posted one, not the sum of an injected split");
        AssertNoPeriodSchedule(afterCreate, "create");
        afterUpdate["description"].Should().Be("Edited period", "the legitimate edit of the same request landed");
        afterUpdate["expected_amount"].Should().Be(100m);
        AssertNoPeriodSchedule(afterUpdate, "update");
    }

    /// <summary>
    ///     (EN) Migrating down to the previous migration removes the debt columns and indexes without touching the older
    ///     indexes or existing rows, and migrating up again restores them on a populated database.<br />
    ///     (VI) Migrate xuống migration trước xóa các cột và index nợ mà không đụng index cũ hay row hiện có, và migrate lên
    ///     lại khôi phục chúng trên database đã có dữ liệu.
    /// </summary>
    [Fact]
    public async Task Down_To_The_Previous_Migration_Should_Remove_The_Debt_Schema_And_Up_Should_Restore_It()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        // Migrating up again runs the later ownership check, so the seeded rows need an account of the same owner.
        using var api = await fixture.LoginAsync("debt-linkage-migration-roundtrip");
        var owner = api.UserId;
        var accountId = await api.CreateAccountAsync("Round-trip account");
        var transactionId = Guid.NewGuid();
        var linkedTransactionId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        await InsertTransactionAsync(fixture, transactionId, owner, Uuid("account_id", accountId));
        await InsertTransactionAsync(fixture, linkedTransactionId, owner, Uuid("account_id", accountId),
            Uuid("debt_id", Guid.NewGuid()), Uuid("debt_link_id", Guid.NewGuid()), Int("debt_link_kind", (int)DebtLinkKind.Payment));
        await InsertPendingPeriodAsync(fixture, periodId, owner);
        var appliedBefore = (await fixture.ReadAsync(db => db.Database.GetAppliedMigrationsAsync())).ToList();

        // Act
        await MigrateToAsync(fixture, PreviousMigration);
        var appliedAfterDown = (await fixture.ReadAsync(db => db.Database.GetAppliedMigrationsAsync())).ToList();
        var transactionColumnsAfterDown = await ReadColumnsAsync(fixture, "transactions", TransactionDebtColumns.Keys);
        var periodColumnsAfterDown = await ReadColumnsAsync(fixture, "expected_transactions", PeriodDebtColumns.Keys);
        var debtIndexesAfterDown = await ReadIndexesAsync(fixture, DebtIndexes.Keys);
        var olderIndexesAfterDown = await ReadIndexesAsync(fixture, ["ux_expected_template_day", "ux_expected_actual_transaction"]);
        var rowsAfterDown = await ScalarAsync<long>(fixture,
            "SELECT (SELECT count(*) FROM transactions WHERE user_id = @owner) + " +
            "(SELECT count(*) FROM expected_transactions WHERE user_id = @owner)",
            Param("owner", NpgsqlDbType.Uuid, owner));
        await MigrateToAsync(fixture, null);
        var appliedAfterUp = (await fixture.ReadAsync(db => db.Database.GetAppliedMigrationsAsync())).ToList();
        var transactionColumnsAfterUp = await ReadColumnsAsync(fixture, "transactions", TransactionDebtColumns.Keys);
        var periodColumnsAfterUp = await ReadColumnsAsync(fixture, "expected_transactions", PeriodDebtColumns.Keys);
        var debtIndexesAfterUp = await ReadIndexesAsync(fixture, DebtIndexes.Keys);
        var transactionAfterUp = await ReadRowAsync(fixture, TransactionLinkageSql, Param("id", NpgsqlDbType.Uuid, transactionId));
        var periodAfterUp = await ReadRowAsync(fixture, PeriodScheduleSql, Param("id", NpgsqlDbType.Uuid, periodId));

        // Assert
        appliedBefore.Should().ContainInOrder(PreviousMigration, DebtLinkageMigration);
        appliedAfterDown.Should().NotContain(DebtLinkageMigration).And.EndWith(PreviousMigration);
        transactionColumnsAfterDown.Should().BeEmpty("Down drops every new transaction column");
        periodColumnsAfterDown.Should().BeEmpty("Down drops every new expected-transaction column");
        debtIndexesAfterDown.Should().BeEmpty("Down drops every new index");
        olderIndexesAfterDown.Keys.Should().BeEquivalentTo(
            new[] { "ux_expected_template_day", "ux_expected_actual_transaction" });
        rowsAfterDown.Should().Be(3, "Down removes columns only, never rows");
        appliedAfterUp.Should().Contain(DebtLinkageMigration);
        transactionColumnsAfterUp.Should().BeEquivalentTo(TransactionDebtColumns);
        periodColumnsAfterUp.Should().BeEquivalentTo(PeriodDebtColumns);
        debtIndexesAfterUp.Should().BeEquivalentTo(DebtIndexes);
        AssertNoTransactionLinkage(transactionAfterUp, "a row that existed before Up");
        AssertNoPeriodSchedule(periodAfterUp, "a row that existed before Up");
    }

    /// <summary>
    ///     (EN) The loopback guard rejects a remote, private or multi-host PostgreSQL host before anything runs, and its
    ///     message never echoes the connection string, its host or its password.<br />
    ///     (VI) Guard loopback từ chối host PostgreSQL từ xa, riêng tư hoặc nhiều host trước khi có gì chạy, và thông báo không
    ///     bao giờ lặp lại chuỗi kết nối, host hay mật khẩu của nó.
    /// </summary>
    [Theory]
    [InlineData("db.example.com")]
    [InlineData("10.20.30.40")]
    [InlineData("127.0.0.2")]
    [InlineData("127.0.0.1,db.example.com")]
    [InlineData("db.example.com,127.0.0.1")]
    [InlineData("localhost,db.example.com")]
    public void Loopback_Guard_Should_Reject_A_Host_That_Is_Not_Exactly_Loopback_Without_Echoing_The_Connection_String(string host)
    {
        // Arrange
        var connectionString = PostgresConnectionString($"Host={host}");

        // Act
        Action guard = () => Thm3PostgresFixture.EnsureLoopbackHost(connectionString);

        // Assert
        guard.Should().Throw<InvalidOperationException>().Which.Message.Should()
            .NotBeNullOrWhiteSpace()
            .And.NotContain(GuardTestPassword)
            .And.NotContain(connectionString)
            .And.NotContain(host);
    }

    /// <summary>
    ///     (EN) The loopback guard rejects a connection string without a host.<br />
    ///     (VI) Guard loopback từ chối chuỗi kết nối không có host.
    /// </summary>
    [Fact]
    public void Loopback_Guard_Should_Reject_A_Connection_String_Without_A_Host()
    {
        // Arrange
        var connectionString = PostgresConnectionString("Application Name=guard-test");

        // Act
        Action guard = () => Thm3PostgresFixture.EnsureLoopbackHost(connectionString);

        // Assert
        guard.Should().Throw<InvalidOperationException>().Which.Message.Should().NotContain(GuardTestPassword);
    }

    /// <summary>
    ///     (EN) The loopback guard accepts exactly 127.0.0.1 and localhost.<br />
    ///     (VI) Guard loopback chấp nhận đúng 127.0.0.1 và localhost.
    /// </summary>
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public void Loopback_Guard_Should_Accept_127_0_0_1_And_Localhost(string host)
    {
        // Arrange
        var connectionString = PostgresConnectionString($"Host={host}");

        // Act
        Action guard = () => Thm3PostgresFixture.EnsureLoopbackHost(connectionString);

        // Assert
        guard.Should().NotThrow();
    }

    /// <summary>
    ///     (EN) The new transaction concurrency token is the PostgreSQL row version: a write from a stale read fails and
    ///     the first write stays.<br />
    ///     (VI) Token đồng thời mới của giao dịch là row version PostgreSQL: ghi từ lần đọc cũ thất bại và lần ghi trước được
    ///     giữ.
    /// </summary>
    [Fact]
    public async Task Transaction_Should_Reject_A_Write_From_A_Stale_Read_With_A_Concurrency_Exception()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var id = Guid.NewGuid();
        await InsertTransactionAsync(fixture, id, Guid.NewGuid());

        // Act
        await fixture.ReadAsync(async staleContext =>
        {
            var stale = await staleContext.Transactions.SingleAsync(row => row.Id == id);
            await fixture.ReadAsync(async currentContext =>
            {
                var current = await currentContext.Transactions.SingleAsync(row => row.Id == id);
                current.Description = "Written first";
                await currentContext.SaveChangesAsync();
                return 0;
            });
            stale.Description = "Written second from a stale read";
            Func<Task> staleWrite = () => staleContext.SaveChangesAsync();

            // Assert
            await staleWrite.Should().ThrowAsync<DbUpdateConcurrencyException>();
            return 0;
        });
        (await ScalarAsync<string>(fixture, "SELECT description FROM transactions WHERE id = @id",
            Param("id", NpgsqlDbType.Uuid, id))).Should().Be("Written first");
    }

    private const string TransactionLinkageSql =
        "SELECT description, debt_id, debt_link_id, debt_link_kind, debt_creation_ref, debt_link_permanent " +
        "FROM transactions WHERE id = @id";

    private const string PeriodScheduleSql =
        "SELECT description, expected_amount, debt_id, debt_schedule_version, debt_installment_no, principal_amount, " +
        "interest_amount, original_principal_amount, original_interest_amount, cancelled_by_settlement, debt_name, " +
        "debt_counterparty FROM expected_transactions WHERE id = @id";

    private static string PostgresConnectionString(string hostPart) =>
        $"{hostPart};Port=5432;Database=postgres;Username=guard_tester;Password={GuardTestPassword}";

    private static Dictionary<string, string> TransactionForm(Guid accountId, DateTime date) => new()
    {
        ["AccountId"] = accountId.ToString(),
        ["TransactionDate"] = date.ToString("O", CultureInfo.InvariantCulture),
        ["RevenueAmount"] = "0", ["SpentAmount"] = "10", ["Balance"] = "0",
        ["CategoryType"] = "Expense", ["Description"] = "Valid transaction"
    };

    private static object PageRequest() => new { pagination = new { pageIndex = 1, pageSize = 50 } };

    private static async Task<JsonElement> ReadJsonAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, content);
        using var document = JsonDocument.Parse(content);
        return document.RootElement.Clone();
    }

    private static JsonElement RowOf(JsonElement list, Guid id) =>
        list.GetProperty("data").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == id);

    private static JsonElement Field(JsonElement row, string name, string source)
    {
        row.TryGetProperty(name, out var value).Should().BeTrue($"the {source} payload of a debt row must carry {name}");
        return value;
    }

    private static void AssertOmitsEveryField(JsonElement row, IEnumerable<string> fields, string source)
    {
        row.TryGetProperty("id", out _).Should().BeTrue($"the {source} payload is an actual row, not an empty object");
        fields.Where(name => row.TryGetProperty(name, out _)).Should().BeEmpty(
            "an ordinary row must not carry debt fields in its {0} payload", source);
    }

    private static void AssertDebtTransaction(JsonElement row, string source, Guid debtId, Guid linkId, DebtLinkKind kind,
        JsonValueKind permanent)
    {
        Field(row, "debtId", source).GetGuid().Should().Be(debtId, source);
        Field(row, "debtLinkId", source).GetGuid().Should().Be(linkId, source);
        Field(row, "debtLinkKind", source).GetString().Should().Be(kind.ToString(), source);
        Field(row, "debtLinkPermanent", source).ValueKind.Should().Be(permanent, source);
    }

    private static void AssertDebtPeriod(JsonElement row, string source, Guid debtId, int version, int installmentNo,
        decimal principal, decimal interest, decimal originalPrincipal, decimal originalInterest,
        JsonValueKind cancelledBySettlement)
    {
        Field(row, "debtId", source).GetGuid().Should().Be(debtId, source);
        Field(row, "debtScheduleVersion", source).GetInt32().Should().Be(version, source);
        Field(row, "debtInstallmentNo", source).GetInt32().Should().Be(installmentNo, source);
        Field(row, "principalAmount", source).GetDecimal().Should().Be(principal, source);
        Field(row, "interestAmount", source).GetDecimal().Should().Be(interest, source);
        Field(row, "originalPrincipalAmount", source).GetDecimal().Should().Be(originalPrincipal, source);
        Field(row, "originalInterestAmount", source).GetDecimal().Should().Be(originalInterest, source);
        Field(row, "cancelledBySettlement", source).ValueKind.Should().Be(cancelledBySettlement, source);
        Field(row, "debtName", source).GetString().Should().Be("Car loan", source);
        Field(row, "debtCounterparty", source).GetString().Should().Be("Bank A", source);
    }

    private static void AssertNoTransactionLinkage(Dictionary<string, object?> row, string stage)
    {
        row["debt_id"].Should().BeNull($"debt_id after {stage}");
        row["debt_link_id"].Should().BeNull($"debt_link_id after {stage}");
        row["debt_link_kind"].Should().BeNull($"debt_link_kind after {stage}");
        row["debt_creation_ref"].Should().BeNull($"debt_creation_ref after {stage}");
        row["debt_link_permanent"].Should().Be(false, $"debt_link_permanent after {stage}");
    }

    private static void AssertNoPeriodSchedule(Dictionary<string, object?> row, string stage)
    {
        foreach (var column in new[]
                 {
                     "debt_id", "debt_schedule_version", "debt_installment_no", "principal_amount", "interest_amount",
                     "original_principal_amount", "original_interest_amount", "debt_name", "debt_counterparty"
                 })
            row[column].Should().BeNull($"{column} after {stage}");
        row["cancelled_by_settlement"].Should().Be(false, $"cancelled_by_settlement after {stage}");
    }

    private static async Task AssertUniqueViolationAsync(Func<Task> insert, string constraintName)
    {
        var failure = await insert.Should().ThrowAsync<PostgresException>();
        failure.Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        failure.Which.ConstraintName.Should().Be(constraintName);
    }

    private static Task MigrateToAsync(Thm3PostgresFixture fixture, string? targetMigration) =>
        fixture.MigrateAsync(targetMigration);

    private readonly record struct Column(string Name, NpgsqlDbType Type, object? Value);

    private sealed record ColumnShape(string DataType, bool IsNullable, string? Default, int? MaxLength, int? Precision, int? Scale);

    private sealed record IndexShape(string Table, bool Unique, string Columns, string? Predicate);

    private static ColumnShape NullableColumn(string dataType, int? maxLength = null, int? precision = null, int? scale = null) =>
        new(dataType, true, null, maxLength, precision, scale);

    private static Column Uuid(string name, Guid? value) => new(name, NpgsqlDbType.Uuid, value);
    private static Column Int(string name, int? value) => new(name, NpgsqlDbType.Integer, value);
    private static Column Money(string name, decimal? value) => new(name, NpgsqlDbType.Numeric, value);
    private static Column Flag(string name, bool value) => new(name, NpgsqlDbType.Boolean, value);
    private static Column Text(string name, string? value) => new(name, NpgsqlDbType.Text, value);
    private static Column Stamp(string name, DateTime value) => new(name, NpgsqlDbType.Timestamp, value);

    private static Column[] ScheduleSlot(Guid? debtId, int version, int installmentNo) =>
        [Uuid("debt_id", debtId), Int("debt_schedule_version", version), Int("debt_installment_no", installmentNo)];

    private static NpgsqlParameter Param(string name, NpgsqlDbType type, object? value) =>
        new(name, type) { Value = value ?? DBNull.Value };

    private static Task<int> InsertAsync(Thm3PostgresFixture fixture, string table, IEnumerable<Column> columns)
    {
        var inserted = columns.ToList();
        var sql = $"INSERT INTO {table} ({string.Join(", ", inserted.Select(column => column.Name))}) " +
                  $"VALUES ({string.Join(", ", inserted.Select(column => "@" + column.Name))})";
        return fixture.ExecuteSqlAsync(sql, inserted.Select(column => Param(column.Name, column.Type, column.Value)).ToArray());
    }

    // Seeds a row that satisfies the pre-existing NOT NULL columns; the caller adds only the debt columns it needs, so
    // omitted flag columns exercise the database default.
    private static Task<int> InsertTransactionAsync(Thm3PostgresFixture fixture, Guid id, Guid owner, params Column[] extra) =>
        InsertAsync(fixture, "transactions",
        [
            Uuid("id", id), Uuid("user_id", owner), Stamp("transaction_date", SeededDate),
            Money("revenue_amount", 0m), Money("spent_amount", 10m), Money("balance", 0m),
            Int("category_type", (int)CategoryType.Expense), Flag("sync_misa", false), Flag("sync_sms", false),
            Flag("vn", false), Text("description", "Seeded linkage row"), Stamp("created_at", SeededDate),
            Stamp("updated_at", SeededDate), ..extra
        ]);

    private static Task<int> InsertPeriodAsync(Thm3PostgresFixture fixture, Guid id, Guid owner, DateTime expectedDate,
        ExpectedTransactionStatus status, decimal amount, params Column[] extra) =>
        InsertAsync(fixture, "expected_transactions",
        [
            Uuid("id", id), Uuid("user_id", owner), Stamp("expected_date", expectedDate), Money("expected_amount", amount),
            Int("transaction_type", (int)RecurringTransactionType.Expense), Int("status", (int)status),
            Flag("is_adjusted", false), Stamp("generated_at", SeededDate), Stamp("created_at", SeededDate),
            Stamp("updated_at", SeededDate), Text("description", "Seeded schedule row"), ..extra
        ]);

    private static Task<int> InsertPendingPeriodAsync(Thm3PostgresFixture fixture, Guid id, Guid owner, params Column[] extra) =>
        InsertPeriodAsync(fixture, id, owner, SeededDate, ExpectedTransactionStatus.Pending, 100m, extra);

    private static async Task<T> ScalarAsync<T>(Thm3PostgresFixture fixture, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<Dictionary<string, object?>> ReadRowAsync(Thm3PostgresFixture fixture, string sql,
        params NpgsqlParameter[] parameters)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the row was just written");
        return Enumerable.Range(0, reader.FieldCount)
            .ToDictionary(reader.GetName, index => reader.IsDBNull(index) ? null : reader.GetValue(index));
    }

    private static async Task<Dictionary<string, ColumnShape>> ReadColumnsAsync(Thm3PostgresFixture fixture, string table,
        IEnumerable<string> names)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT column_name, data_type, is_nullable, column_default, character_maximum_length, numeric_precision, " +
            "numeric_scale FROM information_schema.columns WHERE table_schema = current_schema() " +
            "AND table_name = @table AND column_name = ANY(@names)", connection);
        command.Parameters.Add(Param("table", NpgsqlDbType.Text, table));
        command.Parameters.Add(Param("names", NpgsqlDbType.Array | NpgsqlDbType.Text, names.ToArray()));
        await using var reader = await command.ExecuteReaderAsync();
        var shapes = new Dictionary<string, ColumnShape>();
        while (await reader.ReadAsync())
        {
            var dataType = reader.GetString(1);
            var isNumeric = dataType == "numeric";
            shapes[reader.GetString(0)] = new ColumnShape(dataType, reader.GetString(2) == "YES",
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                isNumeric ? reader.GetInt32(5) : null,
                isNumeric ? reader.GetInt32(6) : null);
        }

        return shapes;
    }

    private static async Task<Dictionary<string, IndexShape>> ReadIndexesAsync(Thm3PostgresFixture fixture,
        IEnumerable<string> names)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT indexname, indexdef FROM pg_indexes WHERE schemaname = current_schema() AND indexname = ANY(@names)",
            connection);
        command.Parameters.Add(Param("names", NpgsqlDbType.Array | NpgsqlDbType.Text, names.ToArray()));
        await using var reader = await command.ExecuteReaderAsync();
        var shapes = new Dictionary<string, IndexShape>();
        while (await reader.ReadAsync())
        {
            var definition = reader.GetString(1);
            var match = IndexDefinition.Match(definition);
            match.Success.Should().BeTrue($"pg_indexes returned an unrecognised definition: {definition}");
            var columns = string.Join(", ", match.Groups["columns"].Value.Split(',').Select(column => column.Trim()));
            var predicate = match.Groups["predicate"].Success
                ? match.Groups["predicate"].Value.Trim().TrimStart('(').TrimEnd(')').Trim()
                : null;
            shapes[reader.GetString(0)] = new IndexShape(match.Groups["table"].Value, match.Groups["unique"].Success,
                columns, predicate);
        }

        return shapes;
    }

    private static async Task<List<string>> ReadIndexNamesMentioningDebtAsync(Thm3PostgresFixture fixture)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT indexname FROM pg_indexes WHERE schemaname = current_schema() AND indexdef ~ 'debt_' ORDER BY indexname",
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }
}
