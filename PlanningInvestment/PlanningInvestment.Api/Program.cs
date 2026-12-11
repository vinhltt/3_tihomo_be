using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using PlanningInvestment.Api;
using PlanningInvestment.Api.Extensions;
using PlanningInvestment.Api.Filters;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Application.Services;
using PlanningInvestment.Domain.BaseRepositories;
using PlanningInvestment.Domain.UnitOfWorks;
using PlanningInvestment.Infrastructure;
using PlanningInvestment.Infrastructure.CoreFinance;
using PlanningInvestment.Infrastructure.Repositories;
using PlanningInvestment.Infrastructure.UnitOfWorks;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

// Add database context
// Thêm ngữ cảnh cơ sở dữ liệu
builder.Services.AddDbContext<PlanningInvestmentDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString(PlanningInvestmentDbContext.DEFAULT_CONNECTION_STRING))
           .UseSnakeCaseNamingConvention());

// Add controllers, default-deny authentication and owner-scoped data access
// Thêm controller, xác thực mặc định từ chối và truy cập dữ liệu theo chủ sở hữu
builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .ConfigureApiBehaviorOptions(options =>
        options.InvalidModelStateResponseFactory = _ => DebtExceptionFilter.UnreadableRequest());
builder.Services.AddHttpContextAccessor();
builder.Services.AddOwnerAuthentication(builder.Configuration);
builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
builder.Services.AddScoped(typeof(IBaseRepository<,>), typeof(BaseRepository<,>));
builder.Services.AddScoped<IDebtRepository, DebtRepository>();
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IDebtService, DebtService>();
builder.Services.AddScoped<IDebtPaymentService, DebtPaymentService>();
builder.Services.AddScoped<IDebtPaymentCancellationService, DebtPaymentCancellationService>();
builder.Services.AddScoped<IDebtScheduleService, DebtScheduleService>();

// Debt calls to CoreFinance: the token of the user goes to the configured address only, so redirects are not followed
// Lời gọi khoản nợ sang CoreFinance: token của người dùng chỉ đi tới địa chỉ đã cấu hình, nên không theo redirect
builder.Services.AddTransient<BearerTokenForwardingHandler>();
builder.Services.AddHttpClient<ICoreFinanceDebtClient, CoreFinanceDebtClient>(client =>
    {
        client.BaseAddress = new Uri(builder.Configuration["CoreFinanceApi:BaseUrl"]
                                     ?? throw new InvalidOperationException("CoreFinanceApi:BaseUrl is not configured."));
        client.Timeout = TimeSpan.FromSeconds(30);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
    .AddHttpMessageHandler<BearerTokenForwardingHandler>();

// Add health checks with DbContext
// Thêm kiểm tra sức khỏe với DbContext
builder.Services.AddHealthChecks()
    .AddDbContextCheck<PlanningInvestmentDbContext>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();

// Add health check endpoint
app.MapHealthChecks("/health").AllowAnonymous();

app.MapControllers();

var summaries = new[]
{
    "Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"
};

app.MapGet("/weatherforecast", () =>
    {
        var forecast = Enumerable.Range(1, 5).Select(index =>
                new WeatherForecast
                (
                    DateOnly.FromDateTime(DateTime.Now.AddDays(index)),
                    Random.Shared.Next(-20, 55),
                    summaries[Random.Shared.Next(summaries.Length)]
                ))
            .ToArray();
        return forecast;
    })
    .WithName("GetWeatherForecast")
    .AllowAnonymous();

app.Run();

/// <summary>
///     Entry point, visible to the host tests. (EN)<br />
///     Điểm vào, để test host truy cập được. (VI)
/// </summary>
public partial class Program;

namespace PlanningInvestment.Api
{
    internal record WeatherForecast(DateOnly Date, int TemperatureC, string? Summary)
    {
        public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);
    }
}