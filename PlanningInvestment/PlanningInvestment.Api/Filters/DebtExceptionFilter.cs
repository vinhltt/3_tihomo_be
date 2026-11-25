using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;

namespace PlanningInvestment.Api.Filters;

/// <summary>
///     Turns the refusals of the debt API into an answer of the form <c>{ code, message }</c>. (EN)<br />
///     Đổi các từ chối của API khoản nợ thành câu trả lời dạng <c>{ code, message }</c>. (VI)
/// </summary>
public sealed class DebtExceptionFilter : IExceptionFilter
{
    private const string Unavailable =
        "The accounting service did not answer; sync the debt again later / Dịch vụ sổ thu chi không trả lời; hãy đồng bộ lại khoản nợ sau";

    /// <inheritdoc />
    public void OnException(ExceptionContext context)
    {
        context.Result = context.Exception switch
        {
            DebtRuleException rule => Answer(rule.Failure switch
            {
                DebtRuleFailure.InvalidRequest => StatusCodes.Status400BadRequest,
                DebtRuleFailure.NotFound => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status409Conflict
            }, rule.Code, rule.Message),
            CoreFinanceRejectedException rejected => Answer(rejected.StatusCode, rejected.Code, rejected.Message),
            CoreFinanceUnknownException => Answer(StatusCodes.Status503ServiceUnavailable,
                DebtErrorCodes.CoreFinanceUnavailable, Unavailable),
            _ => null
        };
    }

    /// <summary>
    ///     Answers a request that could not be read. (EN)<br />
    ///     Trả lời yêu cầu không đọc được. (VI)
    /// </summary>
    public static IActionResult UnreadableRequest() => Answer(StatusCodes.Status400BadRequest,
        DebtErrorCodes.InvalidRequest, "The request is invalid / Yêu cầu không hợp lệ");

    private static ObjectResult Answer(int status, string code, string message) =>
        new(new { code, message }) { StatusCode = status };
}
