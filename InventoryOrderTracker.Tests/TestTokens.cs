using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace InventoryOrderTracker.Tests;

/// <summary>
/// Issues access tokens shaped like the ones Microsoft Entra ID issues, signed with a key
/// generated for the test run. The API validates them with its real pipeline (issuer,
/// audience, lifetime, signature, roles, scope); only the source of the signing keys is
/// swapped, so no test contacts Entra.
/// </summary>
public static class TestTokens
{
    public const string TenantId = "11111111-1111-1111-1111-111111111111";
    public const string ClientId = "22222222-2222-2222-2222-222222222222";
    public static readonly string Issuer = $"https://login.microsoftonline.com/{TenantId}/v2.0";

    public static readonly RsaSecurityKey SigningKey = new(RSA.Create(2048)) { KeyId = "test-key" };
    private static readonly RsaSecurityKey UntrustedKey = new(RSA.Create(2048)) { KeyId = "untrusted-key" };

    public static string Create(
        string? role,
        string name = "Test User",
        string? issuer = null,
        string? audience = null,
        string? scope = "access_as_user",
        DateTime? expires = null,
        bool signedWithUntrustedKey = false)
    {
        var claims = new List<Claim> { new("name", name), new("oid", Guid.NewGuid().ToString()) };
        if (role is not null) claims.Add(new Claim("roles", role));
        if (scope is not null) claims.Add(new Claim("scp", scope));

        var expiry = expires ?? DateTime.UtcNow.AddMinutes(30);
        var token = new JwtSecurityToken(
            issuer: issuer ?? Issuer,
            audience: audience ?? ClientId,
            claims: claims,
            notBefore: expiry.AddHours(-1),
            expires: expiry,
            signingCredentials: new SigningCredentials(
                signedWithUntrustedKey ? UntrustedKey : SigningKey, SecurityAlgorithms.RsaSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
