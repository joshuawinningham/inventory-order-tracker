using System.Security.Claims;

namespace InventoryOrderTracker.Api.Auth;

/// <summary>App roles defined on the Entra app registration and assigned to users there.</summary>
public static class Roles
{
    public const string Manager = "Manager";
    public const string Viewer = "Viewer";
}

public static class Policies
{
    /// <summary>Signed in as a Viewer or Manager: exports, attachments, import history.</summary>
    public const string CanView = nameof(CanView);

    /// <summary>Signed in as a Manager: anything that changes data.</summary>
    public const string CanManage = nameof(CanManage);
}

public static class ClaimsPrincipalExtensions
{
    /// <summary>A label for audit columns such as "uploaded by".</summary>
    public static string DisplayName(this ClaimsPrincipal user) =>
        user.FindFirstValue("name")
        ?? user.FindFirstValue("preferred_username")
        ?? "Unknown user";
}
