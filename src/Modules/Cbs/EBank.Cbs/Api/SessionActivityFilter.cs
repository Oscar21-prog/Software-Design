using EBank.Cbs.Application;
using Microsoft.AspNetCore.Mvc.Filters;

namespace EBank.Cbs.Api;

/// <summary>
/// BR-15: every authenticated CBS request checks that the Session is still open and records the activity,
/// so the session ends after 15 minutes without requests and logout takes effect at once.
/// </summary>
public sealed class SessionActivityFilter(AuthService auth) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var user = CurrentUser.From(context.HttpContext.User);
        await auth.TouchSessionAsync(user.SessionId, context.HttpContext.RequestAborted);
        await next();
    }
}
