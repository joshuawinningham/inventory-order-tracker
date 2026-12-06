using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace InventoryOrderTracker.Api.Auth;

/// <summary>
/// Gives 401 and 403 responses the same { message, code } body as every other API error,
/// so the UI can show them without special cases.
/// </summary>
public class JsonAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Challenged)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            await context.Response.WriteAsJsonAsync(new { message = "Sign in to do this.", code = "UNAUTHENTICATED" });
            return;
        }

        if (result.Forbidden)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { message = "Your role does not allow this.", code = "FORBIDDEN" });
            return;
        }

        await _default.HandleAsync(next, context, policy, result);
    }
}
