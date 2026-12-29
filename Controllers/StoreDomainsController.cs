using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/store-domains")]
[Authorize]
public class StoreDomainsController : ControllerBase
{
    private readonly IStoreDomainService _domains;

    public StoreDomainsController(IStoreDomainService domains)
    {
        _domains = domains;
    }

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        return Ok(await _domains.ListAsync(userId.Value));
    }

    [HttpPost]
    public async Task<IActionResult> Add([FromBody] AddStoreDomainRequest request)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        var (ok, domain, error) = await _domains.AddAsync(userId.Value, request);
        if (!ok) return BadRequest(new { message = error });
        return Ok(domain);
    }

    [HttpPost("{id:guid}/verify")]
    public async Task<IActionResult> Verify(Guid id)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        var (ok, domain, error) = await _domains.VerifyAsync(userId.Value, id);
        if (!ok) return BadRequest(new { message = error });
        return Ok(domain);
    }

    [HttpPost("{id:guid}/primary")]
    public async Task<IActionResult> SetPrimary(Guid id)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        var (ok, error) = await _domains.SetPrimaryAsync(userId.Value, id);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPost("{id:guid}/tls-ready")]
    public async Task<IActionResult> MarkTlsReady(Guid id)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        var (ok, domain, error) = await _domains.MarkTlsReadyAsync(userId.Value, id);
        if (!ok) return BadRequest(new { message = error });
        return Ok(domain);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();
        var (ok, error) = await _domains.DeleteAsync(userId.Value, id);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    private Guid? GetUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(raw, out var id) ? id : null;
    }
}
