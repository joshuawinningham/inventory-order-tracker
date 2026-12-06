using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace InventoryOrderTracker.Api.Auth;

public static class AuthExtensions
{
    /// <summary>The delegated scope the React app requests for this API.</summary>
    public const string RequiredScope = "access_as_user";

    /// <summary>
    /// Auth:Mode = "Entra" (the default) validates Microsoft Entra ID access tokens.
    /// Auth:Mode = "Dev" trusts an X-Dev-Role header and is only allowed in Development.
    /// </summary>
    public static void AddOrderTrackerAuth(this WebApplicationBuilder builder)
    {
        var mode = builder.Configuration["Auth:Mode"] ?? "Entra";

        if (mode == "Dev")
        {
            if (!builder.Environment.IsDevelopment())
                throw new InvalidOperationException("Auth:Mode=Dev trusts a request header and may only run in Development.");

            builder.Services.AddAuthentication(DevAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, DevAuthHandler>(DevAuthHandler.SchemeName, null);
        }
        else if (mode == "Entra")
        {
            var tenantId = builder.Configuration["Entra:TenantId"];
            var clientId = builder.Configuration["Entra:ClientId"];
            if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(clientId))
                throw new InvalidOperationException("Auth:Mode=Entra needs Entra:TenantId and Entra:ClientId.");

            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    // Signing keys are downloaded from the tenant's OpenID Connect metadata.
                    options.Authority = $"https://login.microsoftonline.com/{tenantId}/v2.0";
                    // Keep Entra's claim names ("roles", "name", "scp") instead of the legacy XML ones.
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        // Single tenant: only tokens issued by this directory, for this API.
                        ValidIssuers = new[]
                        {
                            $"https://login.microsoftonline.com/{tenantId}/v2.0",
                            $"https://sts.windows.net/{tenantId}/",
                        },
                        ValidAudiences = new[] { clientId, $"api://{clientId}" },
                        NameClaimType = "name",
                        RoleClaimType = "roles",
                    };
                });
        }
        else
        {
            throw new InvalidOperationException($"Unknown Auth:Mode '{mode}'. Use Entra or Dev.");
        }

        builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, JsonAuthorizationResultHandler>();

        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(Policies.CanView, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(HasRequiredScope)
                .RequireRole(Roles.Viewer, Roles.Manager));

            options.AddPolicy(Policies.CanManage, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(HasRequiredScope)
                .RequireRole(Roles.Manager));

            // Anything not explicitly opened to guests or tied to a role needs a Manager.
            // A new endpoint that forgets its attribute is locked, not public.
            options.FallbackPolicy = options.GetPolicy(Policies.CanManage);
        });
    }

    private static bool HasRequiredScope(AuthorizationHandlerContext context) =>
        context.User.FindAll("scp")
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(RequiredScope);
}
