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
///     integer version exactly as Flyway orders them. Because there is no history table, a second call must skip what
///     the first one applied. A future script with a data backfill is tested by applying up to the previous version,
///     inserting rows, applying the rest and asserting:
///     <c>ApplyAsync(cs, key, targetVersion: n - 1)</c>, insert, <c>ApplyAsync(cs, key, fromVersion: n - 1)</c>, assert.<br/>
///     (VI) Runner chỉ dùng cho DB test sống ngắn: không có bảng lịch sử, mỗi file một transaction, sắp theo version số
///     nguyên giống Flyway. Vì không có bảng lịch sử, lần gọi thứ hai phải bỏ qua phần lần đầu đã áp. Script sau này có
///     backfill dữ liệu thì test bằng cách áp tới version trước, insert dữ liệu, áp phần còn lại rồi assert:
///     <c>ApplyAsync(cs, key, targetVersion: n - 1)</c>, insert, <c>ApplyAsync(cs, key, fromVersion: n - 1)</c>, assert.
/// </remarks>
public static class SqlMigrationScripts
{
    private static readonly Regex VersionedName = new(@"^V([0-9]+)__[a-z0-9_]+\.sql$", RegexOptions.CultureInvariant);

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
    ///     Applies <c>V&lt;n&gt;__*.sql</c> of one database in version order, each file in its own transaction; only
    ///     versions with <c>fromVersion &lt; version &lt;= targetVersion</c>, a <c>null</c> bound meaning no bound (EN)<br/>
    ///     Áp các file <c>V&lt;n&gt;__*.sql</c> của một DB theo thứ tự version, mỗi file một transaction; chỉ các version thỏa
    ///     <c>fromVersion &lt; version &lt;= targetVersion</c>, cận nào <c>null</c> thì bỏ cận đó (VI)
    /// </summary>
    /// <param name="connectionString">Npgsql connection string of an empty test database.</param>
    /// <param name="dbKey">Script folder name: <c>identity</c>, <c>corefinance</c>, <c>moneymanagement</c>, <c>planninginvestment</c>.</param>
    /// <param name="targetVersion">
    ///     (EN) Highest version to apply; <c>null</c> applies up to the last script.<br/>
    ///     (VI) Version cao nhất được áp; <c>null</c> áp tới script cuối.
    /// </param>
    /// <param name="fromVersion">
    ///     (EN) Version already applied by an earlier call; only later versions are applied. <c>null</c> starts at the first
    ///     script. Second step of a backfill test: <c>ApplyAsync(cs, key, fromVersion: n - 1)</c>.<br/>
    ///     (VI) Version mà lần gọi trước đã áp; chỉ áp các version sau nó. <c>null</c> bắt đầu từ script đầu tiên. Bước thứ
    ///     hai của test backfill: <c>ApplyAsync(cs, key, fromVersion: n - 1)</c>.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="fromVersion"/> is not lower than <paramref name="targetVersion"/>.</exception>
    /// <exception cref="InvalidOperationException">
    ///     A <c>.sql</c> file does not match <c>^V[0-9]+__[a-z0-9_]+\.sql$</c> (the deploy wrapper's allowlist), two files
    ///     share a version, or a script fails (the failing file is rolled back and named in the message).
    /// </exception>
    public static async Task ApplyAsync(
        string connectionString, string dbKey, long? targetVersion = null, long? fromVersion = null)
    {
        if (fromVersion >= targetVersion)
        {
            throw new ArgumentException(
                $"fromVersion ({fromVersion}) must be lower than targetVersion ({targetVersion}).", nameof(fromVersion));
        }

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
                throw new InvalidOperationException($"Invalid migration script name: {name} (expected {VersionedName})");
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
            if (version <= fromVersion)
            {
                continue;
            }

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
