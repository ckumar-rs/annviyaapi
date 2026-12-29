using System.Security.Claims;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/referral")]
public class ReferralController : ControllerBase
{
    private readonly IReferralService _referral;
    private readonly ITenantContext _tenant;

    public ReferralController(IReferralService referral, ITenantContext tenant)
    {
        _referral = referral;
        _tenant = tenant;
    }

    private Guid TenantId => TenantScope.TenantId(_tenant);

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me()
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        return Ok(await _referral.GetOrCreateCodeAsync(TenantId, userId));
    }

    [HttpPost("attach")]
    [Authorize]
    public async Task<IActionResult> Attach([FromBody] AttachReferralRequest request)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        var (ok, error) = await _referral.AttachReferrerAsync(TenantId, userId, request.Code);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }
}

public record AttachReferralRequest(string? Code);
