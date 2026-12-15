using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using RecruiterReply.Models;

namespace RecruiterReply.Middleware;

/// <summary>
/// Answers 404 for every support action while <c>SupportAgent:Enabled</c> is off. Runs after
/// authorization, so anonymous callers still get 401, and before the request body is read.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class RequireSupportAgentEnabledAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (!context.HttpContext.RequestServices.GetRequiredService<IOptions<SupportAgentOptions>>().Value.Enabled)
        {
            context.Result = new NotFoundResult();
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
