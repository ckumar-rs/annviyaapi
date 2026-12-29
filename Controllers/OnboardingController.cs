using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/onboarding")]
[Authorize]
public class OnboardingController : ControllerBase
{
    private readonly IOnboardingService _onboarding;

    public OnboardingController(IOnboardingService onboarding)
    {
        _onboarding = onboarding;
    }

    [HttpGet("progress")]
    public async Task<IActionResult> Progress()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        return Ok(await _onboarding.GetProgressAsync(userId.Value));
    }

    [HttpGet("themes")]
    [AllowAnonymous]
    public async Task<IActionResult> Themes() => Ok(await _onboarding.ListThemesAsync());

    [HttpPost("store")]
    public async Task<IActionResult> Start([FromBody] OnboardingStartRequest request)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        var (ok, progress, error) = await _onboarding.StartAsync(userId.Value, request);
        if (!ok) return BadRequest(new { message = error });
        return Ok(progress);
    }

    [HttpPut("business")]
    public async Task<IActionResult> Business([FromBody] OnboardingBusinessRequest request)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        var (ok, progress, error) = await _onboarding.UpdateBusinessAsync(userId.Value, request);
        if (!ok) return BadRequest(new { message = error });
        return Ok(progress);
    }

    [HttpPut("store/branding")]
    public async Task<IActionResult> Branding([FromBody] OnboardingBrandingRequest request)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        var (ok, progress, error) = await _onboarding.UpdateBrandingAsync(userId.Value, request);
        if (!ok) return BadRequest(new { message = error });
        return Ok(progress);
    }

    [HttpPost("store/publish")]
    public async Task<IActionResult> Publish()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        var (ok, progress, error) = await _onboarding.PublishAsync(userId.Value);
        if (!ok) return BadRequest(new { message = error });
        return Ok(progress);
    }

    private Guid? GetUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(raw, out var id) ? id : null;
    }
}
