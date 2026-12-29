using System.ComponentModel.DataAnnotations;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/storefront")]
public class StorefrontController : ControllerBase
{
    private readonly IStorefrontConfigService _config;

    public StorefrontController(IStorefrontConfigService config)
    {
        _config = config;
    }

    [AllowAnonymous]
    [HttpGet("config")]
    public async Task<IActionResult> Config() =>
        Ok(await _config.GetResolvedConfigAsync());

    /// <summary>StoreAdmin: set stores.name for this tenant storefront (per-store brand).</summary>
    [HttpPut("identity")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> UpdateIdentity([FromBody] UpdateStoreIdentityRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.StoreName))
        {
            return BadRequest(new { message = "Store name is required." });
        }

        var name = request.StoreName.Trim();
        if (name.Length > 200)
        {
            return BadRequest(new { message = "Store name must be 200 characters or fewer." });
        }

        var (ok, error) = await _config.UpdateStoreNameAsync(name);
        if (!ok)
        {
            return BadRequest(new { message = error });
        }

        return Ok(await _config.GetResolvedConfigAsync());
    }
}

public class UpdateStoreIdentityRequest
{
    [Required, MaxLength(200)]
    public string StoreName { get; set; } = string.Empty;
}
