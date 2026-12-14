using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using RecruiterReply.Services;

namespace RecruiterReply.Middleware;

/// <summary>
/// Answers 404 for every action on the controller while the Career Agent flag is off. Runs after
/// authorization, so anonymous callers still get 401, and before the request body is read.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class RequireCareerAgentEnabledAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (!context.HttpContext.RequestServices.GetRequiredService<ICareerAgentAccessService>().IsEnabled)
        {
            context.Result = new NotFoundResult();
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
