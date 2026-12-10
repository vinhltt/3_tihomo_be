using Npgsql;

namespace Tests.Shared.Helpers;

/// <summary>
///     A throw-away loopback database whose schema is built from <c>database/&lt;db-key&gt;/V*.sql</c> (EN)<br/>
///     DB tạm trên loopback, schema dựng từ <c>database/&lt;db-key&gt;/V*.sql</c> (VI)
/// </summary>
/// <remarks>
///     (EN) Reads <c>TIHOMO_TEST_PG</c>, refuses any host but loopback before connecting, creates a uniquely named
///     database, applies the scripts with <see cref="SqlMigrationScripts"/>, and drops the database on dispose.<br/>
///     (VI) Đọc <c>TIHOMO_TEST_PG</c>, từ chối mọi host khác loopback trước khi kết nối, tạo DB tên duy nhất, áp script
///     bằng <see cref="SqlMigrationScripts"/>, và xóa DB khi dispose.
/// </remarks>
public sealed class ScriptedTestDatabase : IAsyncDisposable
{
    private readonly string _administrationConnectionString;
    private readonly string _databaseName = $"thm25_guard_{Guid.NewGuid():N}";
    private bool _created;

    private ScriptedTestDatabase(string postgres)
    {
        if (new NpgsqlConnectionStringBuilder(postgres).Host is not ("127.0.0.1" or "localhost"))
        {
            throw new InvalidOperationException(
                "TIHOMO_TEST_PG must use Host=127.0.0.1 or Host=localhost: the test creates and drops a database, " +
                "so it never targets a shared or remote server.");
        }

        _administrationConnectionString = new NpgsqlConnectionStringBuilder(postgres)
        {
            Database = "postgres", Pooling = false
        }.ConnectionString;
        ConnectionString = new NpgsqlConnectionStringBuilder(postgres)
        {
            Database = _databaseName, Pooling = false
        }.ConnectionString;
    }

    /// <summary>
    ///     Connection string of the scripted database (EN)<br/>
    ///     Chuỗi kết nối tới DB đã dựng (VI)
    /// </summary>
    public string ConnectionString { get; }

    /// <summary>
    ///     Creates the database and applies every script of <paramref name="dbKey"/> (EN)<br/>
    ///     Tạo DB và áp mọi script của <paramref name="dbKey"/> (VI)
    /// </summary>
    /// <param name="dbKey">Script folder name, as in <see cref="SqlMigrationScripts.ApplyAsync"/>.</param>
    public static async Task<ScriptedTestDatabase> CreateAsync(string dbKey)
    {
        var database = new ScriptedTestDatabase(ExternalBackend.Require("TIHOMO_TEST_PG"));
        try
        {
            await database.ExecuteAdministrationAsync($"CREATE DATABASE \"{database._databaseName}\"");
            database._created = true;
            await SqlMigrationScripts.ApplyAsync(database.ConnectionString, dbKey);
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_created)
        {
            await ExecuteAdministrationAsync($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)");
            _created = false;
        }
    }

    private async Task ExecuteAdministrationAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_administrationConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
