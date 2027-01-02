using System.Net;
using CoreFinance.Api.Configuration;
using CoreFinance.Api.Tests.Helpers;
using CoreFinance.Contracts.Messages;
using MassTransit;
using MassTransit.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Release gate before the import consumer writes real data: the test publish endpoint exists only in
///     Development, the host has no default broker password, and it does not start when the import switch is not a
///     boolean. Needs no database and no broker.<br />
///     (VI) Cổng phát hành trước khi consumer import ghi dữ liệu thật: endpoint gửi message thử chỉ tồn tại ở Development,
///     host không có mật khẩu broker mặc định và không khởi động khi công tắc ghi import không phải boolean. Không cần
///     database và broker.
/// </summary>
[Trait("Category", "Characterization")]
public class BrokerReleaseGateTests
{
    private const string PublishPath = "/api/test/publish-test-message";
    private const string PasswordKey = "RabbitMQ:Password";
    private const string TestPassword = "test-broker-password";
    private const string ImportSwitchKey = "ImportPersistence:Enabled";

    /// <summary>
    ///     (EN) In Production and Docker the test publish endpoint answers 404 and publishes no upload message.<br />
    ///     (VI) Ở Production và Docker, endpoint gửi message thử trả 404 và không publish message upload nào.
    /// </summary>
    [Theory]
    [InlineData("Production")]
    [InlineData("Docker")]
    public async Task PublishTestMessage_ShouldReturnNotFoundAndPublishNothing_WhenNotDevelopment(string environment)
    {
        // Arrange
        await using var host = CreateHarnessHost(environment);
        using var client = host.CreateClient();
        var harness = host.Services.GetTestHarness();
        var bus = await StartBusAsync(host);

        // Act
        using var response = await client.PostAsync(PublishPath, null);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await harness.Published.Any<UploadTransactionDataMessage>()).Should().BeFalse();
        await bus.StopAsync();
    }

    /// <summary>
    ///     (EN) In Development the test publish endpoint still answers 200 and publishes exactly one upload message.<br />
    ///     (VI) Ở Development, endpoint gửi message thử vẫn trả 200 và publish đúng một message upload.
    /// </summary>
    [Fact]
    public async Task PublishTestMessage_ShouldPublishOneMessage_WhenDevelopment()
    {
        // Arrange
        await using var host = CreateHarnessHost("Development");
        using var client = host.CreateClient();
        var harness = host.Services.GetTestHarness();
        var bus = await StartBusAsync(host);

        // Act
        using var response = await client.PostAsync(PublishPath, null);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        harness.Published.Select<UploadTransactionDataMessage>().Should().ContainSingle();
        await bus.StopAsync();
    }

    /// <summary>
    ///     (EN) Outside Development the health and test log endpoints of the same controller keep answering 200.<br />
    ///     (VI) Ngoài Development, endpoint health và tạo log thử của cùng controller vẫn trả 200.
    /// </summary>
    [Theory]
    [InlineData("Production", "GET", "/api/test/health")]
    [InlineData("Production", "POST", "/api/test/generate-test-logs")]
    [InlineData("Docker", "GET", "/api/test/health")]
    [InlineData("Docker", "POST", "/api/test/generate-test-logs")]
    public async Task OtherTestEndpoints_ShouldKeepAnswering_WhenNotDevelopment(string environment, string method,
        string path)
    {
        // Arrange
        await using var host = CreateHarnessHost(environment);
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        // Act
        using var response = await client.SendAsync(request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    ///     (EN) With the real RabbitMQ transport, a missing, empty or whitespace password stops the host start with an
    ///     error that names the setting.<br />
    ///     (VI) Với transport RabbitMQ thật, mật khẩu thiếu, rỗng hoặc toàn khoảng trắng làm host không khởi động, lỗi
    ///     nêu tên cấu hình.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task HostStartup_ShouldFail_WhenRabbitMqPasswordIsMissingOrBlank(string? password)
    {
        // Arrange
        await using var host = CreateRabbitMqHost(password);

        // Act
        Action start = () =>
        {
            using var client = host.CreateClient();
        };

        // Assert
        start.Should().Throw<Exception>().Which.ToString().Should().Contain(PasswordKey);
    }

    /// <summary>
    ///     (EN) Once a password is set, the host starts and builds the same real RabbitMQ transport. The bus is not
    ///     started, because there is no broker.<br />
    ///     (VI) Khi có mật khẩu, host khởi động và dựng được cùng transport RabbitMQ thật. Bus không được start vì không
    ///     có broker.
    /// </summary>
    [Fact]
    public async Task HostStartup_ShouldSucceed_WhenRabbitMqPasswordIsSet()
    {
        // Arrange
        await using var host = CreateRabbitMqHost(TestPassword)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(LeaveBusToTheTest));

        // Act
        Action start = () =>
        {
            using var client = host.CreateClient();
            // Building the bus is what runs the password check.
            host.Services.GetRequiredService<IBus>();
        };

        // Assert
        start.Should().NotThrow();
    }

    /// <summary>
    ///     (EN) With the import switch set to yes, 1 or the empty string, the host start fails with an error that names the
    ///     setting, and no hosted service has started.<br />
    ///     (VI) Khi công tắc ghi import là yes, 1 hoặc chuỗi rỗng, host không khởi động, lỗi nêu tên cấu hình và chưa hosted
    ///     service nào được start.
    /// </summary>
    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("")]
    public async Task HostStartup_ShouldFailBeforeHostedServices_WhenImportSwitchIsNotBoolean(string value)
    {
        // Arrange
        var marker = new StartMarker();
        await using var host = CreateImportSwitchHost(value, marker);

        // Act
        Action start = () =>
        {
            using var client = host.CreateClient();
        };

        // Assert
        start.Should().Throw<Exception>().Which.ToString().Should().Contain(ImportSwitchKey);
        marker.Started.Should().BeFalse();
    }

    /// <summary>
    ///     (EN) The host starts with the import switch off when it is not set or is false, and on when it is true, TRUE or
    ///     true with surrounding spaces.<br />
    ///     (VI) Host khởi động với công tắc ghi import tắt khi không đặt hoặc là false, và bật khi là true, TRUE hoặc true
    ///     thừa khoảng trắng.
    /// </summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData(" true ", true)]
    [InlineData("false", false)]
    public async Task HostStartup_ShouldReadImportSwitch_WhenValidOrNotSet(string? value, bool expected)
    {
        // Arrange
        var marker = new StartMarker();
        await using var host = CreateImportSwitchHost(value, marker);

        // Act
        using var client = host.CreateClient();

        // Assert
        marker.Started.Should().BeTrue();
        host.Services.GetRequiredService<IOptions<ImportPersistenceSettings>>().Value.Enabled.Should().Be(expected);
    }

    // The in-memory source is added last, so it hides any password from appsettings files or environment variables.
    // A null value there reads as a missing setting.
    private static WebApplicationFactory<Program> CreateRabbitMqHost(string? password) =>
        CreateHost("Docker", builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?> { [PasswordKey] = password })));

    private static WebApplicationFactory<Program> CreateHarnessHost(string environment) =>
        CreateHost(environment, builder => builder.ConfigureTestServices(services =>
        {
            services.AddMassTransitTestHarness(harness =>
                harness.SetTestTimeouts(testInactivityTimeout: TimeSpan.FromSeconds(2)));
            LeaveBusToTheTest(services);
        }));

    // A null value leaves the switch as appsettings.json has it. The marker is registered before every other hosted
    // service, so it starts first: a switch that is checked only once hosted services start cannot leave it unstarted.
    private static WebApplicationFactory<Program> CreateImportSwitchHost(string? value, StartMarker marker) =>
        CreateRabbitMqHost(TestPassword).WithWebHostBuilder(builder =>
        {
            if (value != null)
                builder.UseSetting(ImportSwitchKey, value);
            builder.ConfigureTestServices(services =>
            {
                LeaveBusToTheTest(services);
                services.Insert(0, ServiceDescriptor.Singleton<IHostedService>(marker));
            });
        });

    // WebApplicationFactory stops a host twice at the same time: its own dispose, and Program's app.RunAsync() reacting
    // to the same shutdown. Both calls can then stop the bus together, and MassTransit throws from
    // ReceiveEndpoint.Stop. A host that starts here therefore never stops the bus; the test that runs one does.
    private static void LeaveBusToTheTest(IServiceCollection services) => services.RemoveMassTransitHostedService();

    private static WebApplicationFactory<Program> CreateHost(string environment, Action<IWebHostBuilder> configure)
    {
        // Program.cs reads JwtSettings before the factory overrides apply.
        TestJwt.Configure();
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            // Nothing here reads the database: both workers are off and the connection string leads nowhere.
            builder.UseSetting($"ConnectionStrings:{CoreFinanceDbContext.DEFAULT_CONNECTION_STRING}",
                "Host=127.0.0.1;Port=1;Database=unused;Username=unused");
            builder.UseSetting("RecurringGeneration:Enabled", "false");
            builder.UseSetting("BalanceRecalculation:Enabled", "false");
            // An unresolvable broker: the start-up cases must not depend on, or reach, a running RabbitMQ.
            builder.UseSetting("RabbitMQ:Host", "rabbitmq.invalid");
            builder.UseSetting("OtelSettings:TracesSamplerArg", "0");
            configure(builder);
        });
    }

    private static async Task<IBusControl> StartBusAsync(WebApplicationFactory<Program> host)
    {
        var bus = host.Services.GetRequiredService<IBusControl>();
        bus.Address.Scheme.Should().Be("loopback", "the harness must replace the RabbitMQ transport");
        await bus.StartAsync();
        return bus;
    }

    private sealed class StartMarker : IHostedService
    {
        public bool Started { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
