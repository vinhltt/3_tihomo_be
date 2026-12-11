using CoreFinance.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Tests.Shared.Helpers;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     Every table, column and index of the CoreFinance EF model exists in the schema built from database/corefinance/V*.sql,
///     and the two raw-SQL expected-transaction uniqueness indexes keep their expression and predicate (EN)<br />
///     Mọi bảng, cột và index của model EF CoreFinance đều có trong schema dựng từ database/corefinance/V*.sql, và hai
///     unique index viết bằng SQL của expected transaction giữ nguyên biểu thức và predicate (VI)
/// </summary>
/// <remarks>Requires TIHOMO_TEST_PG on a loopback PostgreSQL (run-backend-characterization.sh provides it).</remarks>
[Trait("Category", "Characterization")]
public class SchemaModelGuardTests
{
    private const string IndexSql = """
        SELECT x.indisunique, pg_get_indexdef(x.indexrelid)
        FROM pg_index x
        JOIN pg_class i ON i.oid = x.indexrelid
        JOIN pg_class t ON t.oid = x.indrelid
        JOIN pg_namespace n ON n.oid = t.relnamespace
        WHERE n.nspname = 'public' AND t.relname = 'expected_transactions' AND i.relname = @name
        """;

    /// <summary>
    ///     Model_Should_ExistInSchema_WhenBuiltFromSqlScripts: the model, built with the runtime options, has no table,
    ///     column or index missing from the scripted schema (EN)<br />
    ///     Model dựng với option của runtime không thiếu bảng, cột hay index nào so với schema dựng từ script (VI)
    /// </summary>
    [Fact]
    public async Task Model_Should_ExistInSchema_WhenBuiltFromSqlScripts()
    {
        // Arrange
        await using var database = await ScriptedTestDatabase.CreateAsync("corefinance");
        // Same options as GeneralServiceExtension; the 1-arg constructor ignores options, so use the DI one
        var options = new DbContextOptionsBuilder<CoreFinanceDbContext>()
            .UseNpgsql(database.ConnectionString, _ => AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true))
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var context = new CoreFinanceDbContext(options, new ConfigurationBuilder().Build());

        // Act
        var act = () => ModelSchemaGuard.AssertModelMatchesAsync(context, database.ConnectionString);

        // Assert
        await act.Should().NotThrowAsync();
    }

    /// <summary>
    ///     ExpectedTemplateDayIndex_Should_BeUniqueOnDayExpressionWithTemplatePredicate_WhenSchemaIsScripted: the index is
    ///     unique, keys on ((expected_date)::date) and is limited to rows with a recurring template (EN)<br />
    ///     Index là unique, khóa theo ((expected_date)::date) và chỉ áp cho dòng có recurring template (VI)
    /// </summary>
    [Fact]
    public async Task ExpectedTemplateDayIndex_Should_BeUniqueOnDayExpressionWithTemplatePredicate_WhenSchemaIsScripted()
    {
        // Arrange
        await using var database = await ScriptedTestDatabase.CreateAsync("corefinance");

        // Act
        var index = await ReadExpectedTransactionsIndexAsync(database.ConnectionString, "ux_expected_template_day");

        // Assert
        index.Should().NotBeNull("ux_expected_template_day must exist on expected_transactions");
        index!.Value.IsUnique.Should().BeTrue();
        index.Value.Definition.Should().Contain("recurring_transaction_template_id, ((expected_date)::date))");
        index.Value.Definition.Should().Contain("WHERE (recurring_transaction_template_id IS NOT NULL)");
    }

    /// <summary>
    ///     ExpectedActualTransactionIndex_Should_BeUniqueWithActualPredicate_WhenSchemaIsScripted: the index is unique on
    ///     actual_transaction_id and is limited to rows that have an actual transaction (EN)<br />
    ///     Index là unique trên actual_transaction_id và chỉ áp cho dòng có actual transaction (VI)
    /// </summary>
    [Fact]
    public async Task ExpectedActualTransactionIndex_Should_BeUniqueWithActualPredicate_WhenSchemaIsScripted()
    {
        // Arrange
        await using var database = await ScriptedTestDatabase.CreateAsync("corefinance");

        // Act
        var index = await ReadExpectedTransactionsIndexAsync(database.ConnectionString, "ux_expected_actual_transaction");

        // Assert
        index.Should().NotBeNull("ux_expected_actual_transaction must exist on expected_transactions");
        index!.Value.IsUnique.Should().BeTrue();
        index.Value.Definition.Should().Contain("(actual_transaction_id)");
        index.Value.Definition.Should().Contain("WHERE (actual_transaction_id IS NOT NULL)");
    }

    private static async Task<(bool IsUnique, string Definition)?> ReadExpectedTransactionsIndexAsync(
        string connectionString, string indexName)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(IndexSql, connection);
        command.Parameters.AddWithValue("name", indexName);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return (reader.GetBoolean(0), string.Join(' ', reader.GetString(1).Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    }
}
