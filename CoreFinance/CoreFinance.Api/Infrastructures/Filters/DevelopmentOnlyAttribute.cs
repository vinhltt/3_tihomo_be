using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CoreFinance.Api.Infrastructures.Filters;

/// <summary>
///     (EN) Answers 404 outside Development. A resource filter runs before model binding, so the request is refused
///     whatever it carries.<br />
///     (VI) Trả 404 ngoài Development. Resource filter chạy trước model binding, nên request bị từ chối dù gửi gì.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class DevelopmentOnlyAttribute : Attribute, IResourceFilter
{
    /// <inheritdoc />
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (!context.HttpContext.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment())
            context.Result = new NotFoundResult();
    }

    /// <inheritdoc />
    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
