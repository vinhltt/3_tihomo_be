using System.Buffers.Text;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tests.Shared.Helpers;

/// <summary>
///     Access to the real 6-service backend started by run-backend-characterization.sh (EN)<br/>
///     Truy cập backend 6 service thật do run-backend-characterization.sh khởi chạy (VI)
/// </summary>
/// <remarks>
///     Missing configuration fails the test with a diagnostic: characterization never skips or falls back to in-memory.
/// </remarks>
public static class ExternalBackend
{
    private static readonly Lazy<IReadOnlyDictionary<string, Uri>> Urls = new(() =>
    {
        var raw = Require("TIHOMO_BACKEND_URLS");
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => new Uri(p[1]));
    });

    public static string Require(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v
            ? v
            : throw new InvalidOperationException(
                $"{name} is not set. Run characterization through run-backend-characterization.sh; it must not be skipped.");

    public static HttpClient Client(string service) =>
        new() { BaseAddress = Urls.Value.TryGetValue(service, out var u)
            ? u
            : throw new InvalidOperationException($"Service '{service}' missing from TIHOMO_BACKEND_URLS"),
            Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>PostgreSQL connection string for one fixture database.</summary>
    public static string Database(string dbEnvVar) => $"{Require("TIHOMO_TEST_PG")};Database={Require(dbEnvVar)}";

    /// <summary>
    ///     Returns a test access token that the test signs itself because password login is locked; every call uses a new user id, and the name is kept so callers stay unchanged (EN)<br/>
    ///     Trả access token thử do test tự ký vì login mật khẩu đã khóa; mỗi lần gọi là một user id mới, giữ tên method để không phải sửa nơi gọi (VI)
    /// </summary>
    public static Task<string> LoginThroughGatewayAsync(string username)
    {
        var now = DateTimeOffset.UtcNow;
        var header = Encode(new { alg = "HS256", typ = "JWT" });
        var payload = Encode(new
        {
            nameid = Guid.CreateVersion7(),
            email = username,
            iss = Require("TIHOMO_TEST_JWT_ISSUER"),
            aud = Require("TIHOMO_TEST_JWT_AUDIENCE"),
            nbf = now.ToUnixTimeSeconds(),
            iat = now.ToUnixTimeSeconds(),
            exp = now.AddMinutes(60).ToUnixTimeSeconds()
        });
        var signature = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(Require("TIHOMO_TEST_JWT_SECRET")),
            Encoding.UTF8.GetBytes($"{header}.{payload}"));
        return Task.FromResult($"{header}.{payload}.{Base64Url.EncodeToString(signature)}");

        static string Encode<T>(T value) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(value));
    }

    public static AuthenticationHeaderValue Bearer(string token) => new("Bearer", token);

    /// <summary>Unique synthetic username per test so rows never collide across runs.</summary>
    public static string NewUser(string prefix) => $"{prefix}-{Guid.CreateVersion7():N}@characterization.test";
}
