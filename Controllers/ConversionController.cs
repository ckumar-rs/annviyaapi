using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/conversion")]
public class ConversionController : ControllerBase
{
    private readonly IAbandonedCartService _abandoned;
    private readonly IUpsellService _upsells;
    private readonly IBundleService _bundles;
    private readonly ITenantContext _tenant;

    public ConversionController(
        IAbandonedCartService abandoned,
        IUpsellService upsells,
        IBundleService bundles,
        ITenantContext tenant)
    {
        _abandoned = abandoned;
        _upsells = upsells;
        _bundles = bundles;
        _tenant = tenant;
    }

    private Guid TenantId => TenantScope.TenantId(_tenant);
    private Guid StoreId => TenantScope.StoreId(_tenant);
    private Guid ActorId =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : Guid.Empty;

    // ——— Abandoned cart (admin) ———

    [HttpGet("abandoned-cart/settings")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> GetAbandonedSettings() =>
        Ok(await _abandoned.GetSettingsAsync(TenantId));

    [HttpPut("abandoned-cart/settings")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> UpsertAbandonedSettings([FromBody] UpsertAbandonedCartSettingsRequest request)
    {
        var (ok, settings, error) = await _abandoned.UpsertSettingsAsync(TenantId, request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(settings);
    }

    [HttpGet("abandoned-cart")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> ListAbandoned() =>
        Ok(await _abandoned.ListAsync(TenantId));

    // ——— Abandoned cart (public / customer) ———

    [HttpPost("abandoned-cart/capture")]
    [AllowAnonymous]
    public async Task<IActionResult> Capture([FromBody] CaptureAbandonedCartRequest request)
    {
        Guid? userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : null;
        var (ok, error) = await _abandoned.CaptureAsync(TenantId, StoreId, userId, request);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpGet("abandoned-cart/recover/{token}")]
    [AllowAnonymous]
    public async Task<IActionResult> Recover(string token)
    {
        var cart = await _abandoned.GetByTokenAsync(token);
        if (cart == null) return NotFound(new { message = "Recovery link expired or invalid." });
        return Ok(cart);
    }

    [HttpPost("abandoned-cart/recover/{token}/complete")]
    [AllowAnonymous]
    public async Task<IActionResult> RecoverComplete(string token)
    {
        await _abandoned.MarkRecoveredAsync(token);
        return Ok(new { success = true });
    }

    // ——— Upsells ———

    [HttpGet("upsells")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> ListUpsellsAdmin() =>
        Ok(await _upsells.ListAdminAsync(TenantId));

    [HttpGet("upsells/product/{productId:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> ListUpsellsForProduct(Guid productId, [FromQuery] int limit = 4) =>
        Ok(await _upsells.ListForProductAsync(TenantId, productId, limit));

    [HttpPost("upsells/cart")]
    [AllowAnonymous]
    public async Task<IActionResult> ListUpsellsForCart([FromBody] Guid[] productIds, [FromQuery] int limit = 3) =>
        Ok(await _upsells.ListForCartAsync(TenantId, productIds ?? Array.Empty<Guid>(), limit));

    [HttpPut("upsells")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> UpsertUpsell([FromBody] UpsertProductUpsellRequest request)
    {
        var (ok, upsell, error) = await _upsells.UpsertAsync(TenantId, StoreId, request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(upsell);
    }

    [HttpDelete("upsells/{id:guid}")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> DeleteUpsell(Guid id)
    {
        var (ok, error) = await _upsells.DeleteAsync(TenantId, id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    // ——— Bundles ———

    [HttpGet("bundles")]
    [AllowAnonymous]
    public async Task<IActionResult> ListBundles([FromQuery] bool activeOnly = true) =>
        Ok(await _bundles.ListAsync(TenantId, activeOnly));

    [HttpGet("bundles/admin")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> ListBundlesAdmin() =>
        Ok(await _bundles.ListAsync(TenantId, activeOnly: false));

    [HttpGet("bundles/{id:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetBundle(Guid id)
    {
        var bundle = await _bundles.GetAsync(TenantId, id);
        if (bundle == null) return NotFound();
        return Ok(bundle);
    }

    [HttpPut("bundles")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> UpsertBundle([FromBody] UpsertProductBundleRequest request)
    {
        var (ok, bundle, error) = await _bundles.UpsertAsync(TenantId, StoreId, request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(bundle);
    }

    [HttpDelete("bundles/{id:guid}")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> DeleteBundle(Guid id)
    {
        var (ok, error) = await _bundles.DeleteAsync(TenantId, id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }
}
