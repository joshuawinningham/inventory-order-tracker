using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using InventoryOrderTracker.Api.Auth;

namespace InventoryOrderTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MeController : ControllerBase
{
    private readonly IAuthorizationService _authorization;

    public MeController(IAuthorizationService authorization)
    {
        _authorization = authorization;
    }

    /// <summary>Who the API thinks the caller is, and what they may do. Guests get all-false.</summary>
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Get()
    {
        var isAuthenticated = User.Identity?.IsAuthenticated == true;
        return Ok(new
        {
            isAuthenticated,
            name = isAuthenticated ? User.DisplayName() : null,
            roles = User.FindAll("roles").Select(c => c.Value).ToArray(),
            canView = (await _authorization.AuthorizeAsync(User, Policies.CanView)).Succeeded,
            canManage = (await _authorization.AuthorizeAsync(User, Policies.CanManage)).Succeeded,
        });
    }
}
