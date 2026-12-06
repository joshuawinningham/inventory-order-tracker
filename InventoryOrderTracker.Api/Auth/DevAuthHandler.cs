using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace InventoryOrderTracker.Api.Auth;

/// <summary>
/// Local development stand-in for Entra sign-in: the caller names a role in the
/// X-Dev-Role header and is trusted. Program.cs refuses to start with this handler
/// outside the Development environment.
/// </summary>
public class DevAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "Dev";
    public const string RoleHeader = "X-Dev-Role";

    public DevAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder) { }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var role = Request.Headers[RoleHeader].ToString();
        if (role is not (Roles.Manager or Roles.Viewer))
            return Task.FromResult(AuthenticateResult.NoResult());

        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim("name", $"Dev {role}"),
                new Claim("roles", role),
                new Claim("scp", AuthExtensions.RequiredScope),
            },
            SchemeName, nameType: "name", roleType: "roles");

        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
