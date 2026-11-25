using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PlanningInvestment.Application.Interfaces;

namespace PlanningInvestment.Infrastructure.CoreFinance;

/// <inheritdoc />
/// <remarks>
///     (EN) Only 400, 404 and 409 that carry the code of the CoreFinance contract are refusals. Everything else, such as a
///     timeout, 401, 5xx or an answer of another server, leaves the outcome unknown. There is no retry.<br />
///     (VI) Chỉ 400, 404 và 409 có mã lỗi theo hợp đồng của CoreFinance mới là từ chối. Mọi trường hợp khác, như timeout,
///     401, 5xx hoặc trả lời của server khác, là không rõ kết quả. Không có thử lại.
/// </remarks>
public sealed class CoreFinanceDebtClient(HttpClient http) : ICoreFinanceDebtClient
{
    // An answer that lacks a required field is not an answer of the contract.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    /// <inheritdoc />
    public Task<CoreFinanceDisbursement> RecordDisbursementAsync(Guid debtId, CoreFinanceDisbursementRequest request) =>
        ReadAsync<CoreFinanceDisbursement>(HttpMethod.Post, $"{debtId}/disbursement", request);

    /// <inheritdoc />
    public async Task<CoreFinanceDisbursement?> GetDisbursementAsync(Guid debtId)
    {
        try
        {
            return await ReadAsync<CoreFinanceDisbursement>(HttpMethod.Get, $"{debtId}/disbursement");
        }
        catch (CoreFinanceRejectedException exception) when (exception.Code == CoreFinanceDebtValues.DisbursementNotFound)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public Task DeleteAsync(Guid debtId) => SendAsync(HttpMethod.Delete, $"{debtId}");

    /// <inheritdoc />
    public Task CloseAsync(Guid debtId) => SendAsync(HttpMethod.Post, $"{debtId}/close");

    /// <inheritdoc />
    public Task<CoreFinancePayment> RecordPaymentAsync(Guid debtId, Guid paymentId, CoreFinancePaymentRequest request) =>
        ReadAsync<CoreFinancePayment>(HttpMethod.Post, $"{debtId}/payments/{paymentId}/record", request);

    /// <inheritdoc />
    public Task SettleAsync(Guid debtId) => SendAsync(HttpMethod.Post, $"{debtId}/settle");

    /// <inheritdoc />
    public Task RestoreAsync(Guid debtId) => SendAsync(HttpMethod.Post, $"{debtId}/restore");

    /// <inheritdoc />
    public Task ReleasePaymentAsync(Guid debtId, Guid paymentId) =>
        SendAsync(HttpMethod.Post, $"{debtId}/payments/{paymentId}/release");

    /// <inheritdoc />
    public Task<CoreFinanceSchedule> ReplaceScheduleAsync(Guid debtId, int version, CoreFinanceScheduleRequest request) =>
        ReadAsync<CoreFinanceSchedule>(HttpMethod.Post, $"{debtId}/schedules/{version}", request);

    /// <inheritdoc />
    public Task<IReadOnlyList<CoreFinanceInstallment>> GetInstallmentsAsync(Guid debtId) =>
        ReadAsync<IReadOnlyList<CoreFinanceInstallment>>(HttpMethod.Get, $"{debtId}/installments");

    /// <inheritdoc />
    public Task<CoreFinanceInstallment> AdjustInstallmentAsync(Guid debtId, Guid installmentId,
        CoreFinanceAdjustment adjustment) =>
        ReadAsync<CoreFinanceInstallment>(HttpMethod.Put, $"{debtId}/installments/{installmentId}", adjustment);

    /// <inheritdoc />
    public Task UpdateLabelsAsync(Guid debtId, CoreFinanceLabels labels) =>
        SendAsync(HttpMethod.Put, $"{debtId}/labels", labels);

    private async Task<T> ReadAsync<T>(HttpMethod method, string path, object? body = null) where T : class
    {
        var answer = await SendAsync(method, path, body);
        return Parse<T>(answer) ?? throw new CoreFinanceUnknownException("CoreFinance returned an unreadable answer.");
    }

    private async Task<string> SendAsync(HttpMethod method, string path, object? body = null)
    {
        HttpStatusCode status;
        string answer;
        try
        {
            using var message = new HttpRequestMessage(method, $"internal/debt/{path}");
            if (body != null) message.Content = JsonContent.Create(body, body.GetType());
            using var response = await http.SendAsync(message);
            status = response.StatusCode;
            answer = await response.Content.ReadAsStringAsync();
            if (response.IsSuccessStatusCode) return answer;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new CoreFinanceUnknownException("CoreFinance did not answer.", exception);
        }

        if (status is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict
            && Parse<ErrorBody>(answer) is { Code.Length: > 0 } error)
            throw new CoreFinanceRejectedException((int)status, error.Code, error.Message ?? error.Code);
        throw new CoreFinanceUnknownException($"CoreFinance answered {(int)status}.");
    }

    private static T? Parse<T>(string json) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record ErrorBody(string? Code = null, string? Message = null);
}
