using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Tests.Shared.Helpers;

/// <summary>
///     Checks one way that every table, column and index of an EF Core relational model exists in a PostgreSQL
///     database built from the SQL scripts (EN)<br/>
///     Kiểm một chiều rằng mọi bảng, cột và index trong relational model của EF Core đều có trong DB PostgreSQL dựng từ
///     script SQL (VI)
/// </summary>
/// <remarks>
///     (EN) The database may hold extra objects (raw-SQL indexes, extra columns); only model objects missing from the
///     catalog fail. Before comparing:
///     <list type="bullet">
///         <item>names longer than 63 bytes are truncated the way PostgreSQL truncates identifiers;</item>
///         <item>system columns (<c>xmin</c>) are read from the catalog too;</item>
///         <item>type names are lower-cased, whitespace-collapsed, stripped of quotes and of a <c>public.</c> prefix,
///         and aliases are mapped to <c>format_type</c> spelling (<c>int4</c> → <c>integer</c>, <c>varchar(n)</c> →
///         <c>character varying(n)</c>, <c>timestamptz</c> → <c>timestamp with time zone</c>, <c>timestamp</c> →
///         <c>timestamp without time zone</c>, <c>bool</c> → <c>boolean</c>, <c>float8</c> → <c>double precision</c>,
///         <c>decimal</c> → <c>numeric</c>; array suffix <c>[]</c> kept);</item>
///         <item>table, column and index names are compared exactly (case-sensitive).</item>
///     </list>
///     Build the context with the same options as the runtime (naming convention, Npgsql AppContext switches), or the
///     model differs from what the API uses.<br/>
///     (VI) DB được phép có thêm object (index viết bằng SQL, cột thừa); chỉ object của model mà catalog không có mới
///     fail. Trước khi so: tên dài hơn 63 byte bị cắt giống PostgreSQL; đọc cả system column (<c>xmin</c>); tên kiểu
///     được đưa về chữ thường, gộp khoảng trắng, bỏ nháy và tiền tố <c>public.</c>, alias đổi về cách viết của
///     <c>format_type</c> (danh sách như trên), giữ hậu tố mảng <c>[]</c>; tên bảng, cột, index so đúng chữ hoa/thường.
///     Context phải dựng với option giống runtime (naming convention, switch AppContext của Npgsql), nếu không model sẽ
///     khác model API dùng.
/// </remarks>
public static class ModelSchemaGuard
{
    private const int MaxIdentifierBytes = 63;

    private const string ColumnsSql = """
        SELECT n.nspname, c.relname, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull
        FROM pg_attribute a
        JOIN pg_class c ON c.oid = a.attrelid
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p') AND NOT a.attisdropped
          AND n.nspname NOT IN ('pg_catalog', 'information_schema')
        """;

    private const string IndexesSql = """
        SELECT n.nspname, t.relname, i.relname
        FROM pg_index x
        JOIN pg_class i ON i.oid = x.indexrelid
        JOIN pg_class t ON t.oid = x.indrelid
        JOIN pg_namespace n ON n.oid = t.relnamespace
        WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
        """;

    private static readonly Dictionary<string, string> TypeAliases = new(StringComparer.Ordinal)
    {
        ["int2"] = "smallint",
        ["int4"] = "integer",
        ["int"] = "integer",
        ["int8"] = "bigint",
        ["bool"] = "boolean",
        ["float4"] = "real",
        ["float8"] = "double precision",
        ["decimal"] = "numeric",
        ["varchar"] = "character varying",
        ["char"] = "character",
        ["timestamptz"] = "timestamp with time zone",
        ["timestamp"] = "timestamp without time zone",
        ["timetz"] = "time with time zone",
        ["time"] = "time without time zone",
    };

    /// <summary>
    ///     Fails when a model table, column (type, nullability) or index is missing from the database (EN)<br/>
    ///     Fail khi bảng, cột (kiểu, nullability) hoặc index của model không có trong DB (VI)
    /// </summary>
    /// <param name="context">Context built with the runtime options; only its design-time relational model is read.</param>
    /// <param name="connectionString">Npgsql connection string of the database built from the SQL scripts.</param>
    /// <exception cref="InvalidOperationException">
    ///     One line per missing object: <c>MODEL NOT IN DB: &lt;kind&gt; &lt;name&gt; &lt;type&gt;</c>.
    /// </exception>
    public static async Task AssertModelMatchesAsync(DbContext context, string connectionString)
    {
        var missing = await FindMissingAsync(context, connectionString);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"{missing.Count} model object(s) missing from the database:{Environment.NewLine}"
                + string.Join(Environment.NewLine, missing));
        }
    }

    private static async Task<List<string>> FindMissingAsync(DbContext context, string connectionString)
    {
        var columns = new Dictionary<(string Schema, string Table, string Column), (string Type, bool NotNull)>();
        var indexes = new HashSet<(string Schema, string Table, string Index)>();
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using (var command = new NpgsqlCommand(ColumnsSql, connection))
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    columns[(reader.GetString(0), reader.GetString(1), reader.GetString(2))] =
                        (NormalizeType(reader.GetString(3)), reader.GetBoolean(4));
                }
            }

            await using (var command = new NpgsqlCommand(IndexesSql, connection))
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    indexes.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                }
            }
        }

        var tables = columns.Keys.Select(k => (k.Schema, k.Table)).ToHashSet();
        var missing = new List<string>();
        var model = context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        foreach (var table in model.Tables)
        {
            var schema = table.Schema ?? "public";
            var name = Truncate(table.Name);
            if (!tables.Contains((schema, name)))
            {
                missing.Add($"MODEL NOT IN DB: table {schema}.{name}");
                continue;
            }

            foreach (var column in table.Columns)
            {
                var expectedType = NormalizeType(column.StoreType);
                var columnName = Truncate(column.Name);
                if (!columns.TryGetValue((schema, name, columnName), out var actual))
                {
                    missing.Add($"MODEL NOT IN DB: column {schema}.{name}.{columnName} {expectedType}");
                }
                else if (actual.Type != expectedType || actual.NotNull == column.IsNullable)
                {
                    var nullability = column.IsNullable ? "NULL" : "NOT NULL";
                    missing.Add(
                        $"MODEL NOT IN DB: column {schema}.{name}.{columnName} {expectedType} {nullability}"
                        + $" (db: {actual.Type} {(actual.NotNull ? "NOT NULL" : "NULL")})");
                }
            }

            var indexNames = table.Indexes.Select(i => i.Name)
                .Concat(table.UniqueConstraints.Select(u => u.Name));
            foreach (var indexName in indexNames.Select(Truncate).Distinct())
            {
                if (!indexes.Contains((schema, name, indexName)))
                {
                    missing.Add($"MODEL NOT IN DB: index {schema}.{name}.{indexName}");
                }
            }
        }

        return missing;
    }

    private static string NormalizeType(string type)
    {
        var text = string.Join(' ', type.Replace("\"", string.Empty).Trim().ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (text.StartsWith("public.", StringComparison.Ordinal))
        {
            text = text["public.".Length..];
        }

        var arraySuffix = string.Empty;
        while (text.EndsWith("[]", StringComparison.Ordinal))
        {
            arraySuffix += "[]";
            text = text[..^2].TrimEnd();
        }

        // The modifier moves to the end on both sides: format_type writes "timestamp(3) with time zone"
        var modifierStart = text.IndexOf('(');
        var modifierEnd = text.IndexOf(')');
        var modifier = string.Empty;
        if (modifierStart >= 0 && modifierEnd > modifierStart)
        {
            modifier = text[modifierStart..(modifierEnd + 1)].Replace(" ", string.Empty);
            text = string.Join(' ', (text[..modifierStart] + " " + text[(modifierEnd + 1)..])
                .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        if (TypeAliases.TryGetValue(text, out var canonical))
        {
            text = canonical;
        }

        return text + modifier + arraySuffix;
    }

    private static string Truncate(string identifier)
    {
        var bytes = Encoding.UTF8.GetBytes(identifier);
        if (bytes.Length <= MaxIdentifierBytes)
        {
            return identifier;
        }

        var length = MaxIdentifierBytes;
        while (length > 0 && (bytes[length] & 0xC0) == 0x80)
        {
            length--;
        }

        return Encoding.UTF8.GetString(bytes, 0, length);
    }
}
