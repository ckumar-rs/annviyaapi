using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api")]
public class ReturnController : ControllerBase
{
    private readonly IReturnService _returns;
    private readonly ITenantContext _tenant;

    public ReturnController(IReturnService returns, ITenantContext tenant)
    {
        _returns = returns;
        _tenant = tenant;
    }

    private Guid TenantId => TenantScope.TenantId(_tenant);

    private Guid UserId
    {
        get
        {
            var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(raw, out var id))
                throw new UnauthorizedAccessException();
            return id;
        }
    }

    [HttpPost("orders/{orderId:guid}/returns")]
    [Authorize]
    public async Task<IActionResult> RequestReturn(Guid orderId, [FromBody] CreateOrderReturnRequest request)
    {
        try
        {
            return Ok(await _returns.RequestAsync(TenantId, UserId, orderId, request));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("orders/{orderId:guid}/returns")]
    [Authorize]
    public async Task<IActionResult> ListForOrder(Guid orderId)
    {
        return Ok(await _returns.ListForOrderAsync(TenantId, UserId, orderId));
    }

    [HttpGet("returns/me")]
    [Authorize]
    public async Task<IActionResult> MyReturns()
    {
        return Ok(await _returns.ListForUserAsync(TenantId, UserId));
    }

    [HttpPost("returns/{id:guid}/cancel")]
    [Authorize]
    public async Task<IActionResult> Cancel(Guid id)
    {
        try
        {
            return Ok(await _returns.CancelAsync(TenantId, UserId, id));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("admin/returns")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> AdminList([FromQuery] int take = 100)
    {
        return Ok(await _returns.AdminListAsync(TenantId, take));
    }

    [HttpPost("admin/returns/{id:guid}/status")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] UpdateOrderReturnStatusRequest request)
    {
        try
        {
            return Ok(await _returns.SetStatusAsync(TenantId, id, request));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("admin/returns/{id:guid}/scan")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> Scan(Guid id, [FromQuery] string code)
    {
        var match = await _returns.ScanAsync(TenantId, id, code);
        if (match == null)
        {
            return NotFound(new { message = "No item on this return matches that barcode or SKU." });
        }

        return Ok(match);
    }
}
