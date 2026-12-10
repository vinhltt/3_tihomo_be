using System.Text.RegularExpressions;
using Npgsql;

namespace Tests.Shared.Helpers;

/// <summary>
///     Builds a test database schema from the same versioned SQL scripts that Flyway applies in deploy
///     (<c>database/&lt;db-key&gt;/V&lt;n&gt;__*.sql</c> in the be repository) (EN)<br/>
///     Dựng schema DB test từ cùng bộ script SQL có version mà Flyway áp khi deploy
///     (<c>database/&lt;db-key&gt;/V&lt;n&gt;__*.sql</c> trong repo be) (VI)
/// </summary>
/// <remarks>
///     (EN) Test-only runner for short-lived databases: no history table, one transaction per file, scripts ordered by
///     integer version exactly as Flyway orders them. A future script with a data backfill is tested by applying up to
///     the previous version, inserting rows, applying the rest and asserting:
///     <c>ApplyAsync(cs, key, targetVersion: n - 1)</c>, insert, <c>ApplyAsync(cs, key)</c>, assert.<br/>
///     (VI) Runner chỉ dùng cho DB test sống ngắn: không có bảng lịch sử, mỗi file một transaction, sắp theo version số
///     nguyên giống Flyway. Script sau này có backfill dữ liệu thì test bằng cách áp tới version trước, insert dữ liệu,
///     áp phần còn lại rồi assert: <c>ApplyAsync(cs, key, targetVersion: n - 1)</c>, insert, <c>ApplyAsync(cs, key)</c>, assert.
/// </remarks>
public static class SqlMigrationScripts
{
    private static readonly Regex VersionedName = new(@"^V(\d+)__.+\.sql$", RegexOptions.CultureInvariant);

    /// <summary>
    ///     The <c>database</c> folder of the be repository, found by walking up from the test binaries to
    ///     <c>TiHoMo.sln</c> (EN)<br/>
    ///     Thư mục <c>database</c> của repo be, tìm bằng cách đi ngược từ thư mục chạy test tới <c>TiHoMo.sln</c> (VI)
    /// </summary>
    /// <exception cref="InvalidOperationException">No <c>TiHoMo.sln</c> above the test binaries, or no <c>database</c> folder next to it.</exception>
    public static string ScriptRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "TiHoMo.sln")))
            {
                continue;
            }

            var root = Path.Combine(dir.FullName, "database");
            return Directory.Exists(root)
                ? root
                : throw new InvalidOperationException($"SQL script folder not found: {root}");
        }

        throw new InvalidOperationException(
            $"TiHoMo.sln not found above {AppContext.BaseDirectory}; cannot locate the database/ script folder.");
    }

    /// <summary>
    ///     Applies <c>V&lt;n&gt;__*.sql</c> of one database in version order, each file in its own transaction (EN)<br/>
    ///     Áp các file <c>V&lt;n&gt;__*.sql</c> của một DB theo thứ tự version, mỗi file một transaction (VI)
    /// </summary>
    /// <param name="connectionString">Npgsql connection string of an empty test database.</param>
    /// <param name="dbKey">Script folder name: <c>identity</c>, <c>corefinance</c>, <c>moneymanagement</c>, <c>planninginvestment</c>.</param>
    /// <param name="targetVersion">Highest version to apply; <c>null</c> applies every script.</param>
    /// <exception cref="InvalidOperationException">
    ///     A <c>.sql</c> file does not match <c>V&lt;n&gt;__&lt;name&gt;.sql</c>, two files share a version, or a script fails
    ///     (the failing file is rolled back and named in the message).
    /// </exception>
    public static async Task ApplyAsync(string connectionString, string dbKey, long? targetVersion = null)
    {
        var folder = Path.Combine(ScriptRoot(), dbKey);
        if (!Directory.Exists(folder))
        {
            throw new InvalidOperationException($"SQL script folder not found: {folder}");
        }

        var scripts = new SortedDictionary<long, string>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.sql"))
        {
            var name = Path.GetFileName(path);
            var match = VersionedName.Match(name);
            if (!match.Success)
            {
                throw new InvalidOperationException($"Invalid migration script name: {name} (expected V<n>__<name>.sql)");
            }

            var version = long.Parse(match.Groups[1].Value);
            if (!scripts.TryAdd(version, path))
            {
                throw new InvalidOperationException(
                    $"Duplicate migration version {version}: {Path.GetFileName(scripts[version])} and {name}");
            }
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        foreach (var (version, path) in scripts)
        {
            if (version > targetVersion)
            {
                break;
            }

            await using var transaction = await connection.BeginTransactionAsync();
            try
            {
                await using var command = new NpgsqlCommand(await File.ReadAllTextAsync(path), connection, transaction);
                await command.ExecuteNonQueryAsync();
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                throw new InvalidOperationException($"Migration script {Path.GetFileName(path)} failed: {ex.Message}", ex);
            }
        }
    }
}
