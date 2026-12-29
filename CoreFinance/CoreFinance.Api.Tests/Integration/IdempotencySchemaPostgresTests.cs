using CoreFinance.Domain.UnitOfWorks;
using Npgsql;
using NpgsqlTypes;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Real PostgreSQL proof of the duplicate-submission record: the unique key per owner and source (tombstones
///     included), the documented columns, the 200-character key limit and the order of the stored transaction ids. Rows
///     go through the registered repository, so the owner is the one the host assigns.<br />
///     (VI) Bằng chứng PostgreSQL thật cho bản ghi chống gửi trùng: key duy nhất theo owner và nguồn (kể cả bản đã xóa
///     mềm), các cột đã nêu, giới hạn 200 ký tự của key và thứ tự id giao dịch đã lưu. Row đi qua repository đã đăng ký
///     nên owner là owner do host gán.
/// </summary>
[Trait("Category", "Characterization")]
public sealed class IdempotencySchemaPostgresTests
{
    private const string UniqueIndex = "ux_idempotency_records_user_source_key";

    private static readonly Dictionary<string, ColumnShape> DocumentedColumns = new()
    {
        ["source"] = new("int4", false, null),
        ["idempotency_key"] = new("varchar", false, 200),
        ["account_id"] = new("uuid", false, null),
        ["request_hash"] = new("varchar", false, 64),
        ["transaction_ids"] = new("_uuid", false, null)
    };

    /// <summary>
    ///     (EN) A second record with the same owner, source and key is rejected by the unique index, although its account
    ///     and hash differ, both when the first record is live and when it is soft-deleted.<br />
    ///     (VI) Bản ghi thứ hai cùng owner, nguồn và key bị unique index từ chối, dù khác account và hash, cả khi bản đầu
    ///     còn sống lẫn khi đã xóa mềm.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("20261229000000")]
    public async Task Same_Owner_Source_And_Key_Should_Be_Rejected_By_The_Unique_Index(string? firstRowIsDeleted)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var owner = Guid.NewGuid();
        const string key = "statement-2026-12";
        var first = NewRecord(key);
        first.IsDeleted = firstRowIsDeleted;
        await CreateAsync(fixture, owner, first);

        // Act
        Func<Task> duplicate = () => CreateAsync(fixture, owner, NewRecord(key));

        // Assert
        var failure = await duplicate.Should().ThrowAsync<DbUpdateException>();
        var violation = failure.Which.GetBaseException().Should().BeOfType<PostgresException>().Subject;
        violation.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        violation.ConstraintName.Should().Be(UniqueIndex);
        var stored = await ReadAllAsync(fixture);
        stored.Should().ContainSingle().Which.Id.Should().Be(first.Id);
    }

    /// <summary>
    ///     (EN) The same key is accepted for another owner and for the other source of the same owner, and another key is
    ///     accepted for the same owner and source.<br />
    ///     (VI) Cùng key được chấp nhận cho owner khác và cho nguồn còn lại của cùng owner, và key khác được chấp nhận cho
    ///     cùng owner và nguồn.
    /// </summary>
    [Fact]
    public async Task Another_Owner_Source_Or_Key_Should_Be_Accepted()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();
        const string key = "statement-2026-12";
        await CreateAsync(fixture, owner, NewRecord(key));

        // Act
        await CreateAsync(fixture, otherOwner, NewRecord(key));
        await CreateAsync(fixture, owner, NewRecord(key, IdempotencySource.Message));
        await CreateAsync(fixture, owner, NewRecord("statement-2027-01"));

        // Assert
        var stored = await ReadAllAsync(fixture);
        stored.Select(record => (record.UserId, record.Source, record.IdempotencyKey)).Should().BeEquivalentTo(
            new (Guid?, IdempotencySource, string)[]
            {
                (owner, IdempotencySource.Api, key),
                (otherOwner, IdempotencySource.Api, key),
                (owner, IdempotencySource.Message, key),
                (owner, IdempotencySource.Api, "statement-2027-01")
            });
    }

    /// <summary>
    ///     (EN) A record reads back with its transaction ids in the order they were written, its account, hash, source and
    ///     creation time, and the owner of the scope instead of the one set by the caller. The account does not exist, so
    ///     the table has no foreign key to accounts.<br />
    ///     (VI) Bản ghi đọc lại giữ đúng thứ tự id giao dịch đã ghi, cùng account, hash, nguồn, thời điểm tạo, và owner
    ///     của scope thay vì owner do bên gọi đặt. Account không tồn tại, nên bảng không có khóa ngoại tới accounts.
    /// </summary>
    [Fact]
    public async Task Record_Should_Read_Back_With_The_Transaction_Ids_In_Order_And_The_Scope_Owner()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        var owner = Guid.NewGuid();
        Guid[] transactionIds =
        [
            new("cccccccc-0000-0000-0000-000000000000"),
            new("aaaaaaaa-0000-0000-0000-000000000000"),
            new("bbbbbbbb-0000-0000-0000-000000000000")
        ];
        var record = NewRecord("statement-2026-12", IdempotencySource.Message);
        record.UserId = Guid.NewGuid();
        record.TransactionIds = [..transactionIds];

        // Act
        await CreateAsync(fixture, owner, record);
        var stored = (await ReadAllAsync(fixture)).Should().ContainSingle().Subject;

        // Assert
        stored.TransactionIds.Should().Equal(transactionIds);
        stored.UserId.Should().Be(owner);
        stored.Source.Should().Be(IdempotencySource.Message);
        stored.AccountId.Should().Be(record.AccountId);
        stored.RequestHash.Should().Be(record.RequestHash);
        stored.CreatedAt.Should().NotBeNull();
    }

    /// <summary>
    ///     (EN) The source values are stored as 0 for Api and 1 for Message.<br />
    ///     (VI) Giá trị nguồn được lưu là 0 cho Api và 1 cho Message.
    /// </summary>
    [Theory]
    [InlineData(IdempotencySource.Api, 0)]
    [InlineData(IdempotencySource.Message, 1)]
    public async Task Source_Should_Be_Stored_As_Its_Documented_Number(IdempotencySource source, int expected)
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();

        // Act
        await CreateAsync(fixture, Guid.NewGuid(), NewRecord("statement-2026-12", source));

        // Assert
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT source FROM idempotency_records", connection);
        (await command.ExecuteScalarAsync()).Should().Be(expected);
    }

    /// <summary>
    ///     (EN) The source, key, account, hash and transaction id columns are NOT NULL with the documented types and
    ///     lengths.<br />
    ///     (VI) Các cột nguồn, key, account, hash và id giao dịch đều NOT NULL, đúng kiểu và độ dài đã nêu.
    /// </summary>
    [Fact]
    public async Task Columns_Should_Be_Required_With_The_Documented_Types_And_Lengths()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT column_name, udt_name, is_nullable, character_maximum_length FROM information_schema.columns " +
            "WHERE table_schema = current_schema() AND table_name = 'idempotency_records' AND column_name = ANY(@names)",
            connection);
        command.Parameters.AddWithValue("names", DocumentedColumns.Keys.ToArray());

        // Act
        var columns = new Dictionary<string, ColumnShape>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            columns[reader.GetString(0)] = new ColumnShape(reader.GetString(1), reader.GetString(2) == "YES",
                reader.IsDBNull(3) ? null : reader.GetInt32(3));

        // Assert
        columns.Should().BeEquivalentTo(DocumentedColumns);
    }

    /// <summary>
    ///     (EN) The database stores a key of 200 characters and rejects one of 201 characters.<br />
    ///     (VI) Database lưu được key 200 ký tự và từ chối key 201 ký tự.
    /// </summary>
    [Fact]
    public async Task Key_Should_Be_Limited_To_200_Characters_By_The_Database()
    {
        // Arrange
        await using var fixture = await Thm3PostgresFixture.CreateAsync();

        // Act
        Func<Task> longestKey = () => InsertKeyAsync(fixture, new string('a', 200));
        Func<Task> tooLongKey = () => InsertKeyAsync(fixture, new string('b', 201));

        // Assert
        await longestKey.Should().NotThrowAsync();
        var failure = await tooLongKey.Should().ThrowAsync<PostgresException>();
        failure.Which.SqlState.Should().Be(PostgresErrorCodes.StringDataRightTruncation);
        (await ReadAllAsync(fixture)).Should().ContainSingle()
            .Which.IdempotencyKey.Should().Be(new string('a', 200));
    }

    private static IdempotencyRecord NewRecord(string key, IdempotencySource source = IdempotencySource.Api) => new()
    {
        Id = Guid.NewGuid(),
        Source = source,
        IdempotencyKey = key,
        AccountId = Guid.NewGuid(),
        RequestHash = $"{Guid.NewGuid():N}{Guid.NewGuid():N}",
        TransactionIds = [Guid.NewGuid()]
    };

    private static Task CreateAsync(Thm3PostgresFixture fixture, Guid owner, IdempotencyRecord record) =>
        fixture.WithOwnerAsync(owner, services => services.GetRequiredService<IUnitOfWork>()
            .Repository<IdempotencyRecord, Guid>().CreateAsync(record));

    private static Task<List<IdempotencyRecord>> ReadAllAsync(Thm3PostgresFixture fixture) =>
        fixture.ReadAsync(database => database.Set<IdempotencyRecord>().IgnoreQueryFilters().AsNoTracking()
            .ToListAsync());

    // Raw SQL, so the limit is the column's own and no client-side parameter size can shorten the value.
    private static Task<int> InsertKeyAsync(Thm3PostgresFixture fixture, string key) =>
        fixture.ExecuteSqlAsync(
            "INSERT INTO idempotency_records (id, user_id, source, idempotency_key, account_id, request_hash, " +
            "transaction_ids) VALUES (@id, @owner, 0, @key, @account, @hash, @transactions)",
            new NpgsqlParameter("id", Guid.NewGuid()),
            new NpgsqlParameter("owner", Guid.NewGuid()),
            new NpgsqlParameter("key", NpgsqlDbType.Text) { Value = key },
            new NpgsqlParameter("account", Guid.NewGuid()),
            new NpgsqlParameter("hash", "hash"),
            new NpgsqlParameter("transactions", new[] { Guid.NewGuid() }));

    private sealed record ColumnShape(string Type, bool IsNullable, int? MaxLength);
}
