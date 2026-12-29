using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/gift-cards")]
public class GiftCardController : ControllerBase
{
    private readonly IGiftCardService _giftCards;
    private readonly IGiftCardPurchaseService _purchases;
    private readonly ITenantContext _tenant;

    public GiftCardController(
        IGiftCardService giftCards,
        IGiftCardPurchaseService purchases,
        ITenantContext tenant)
    {
        _giftCards = giftCards;
        _purchases = purchases;
        _tenant = tenant;
    }

    private Guid TenantId => TenantScope.TenantId(_tenant);

    private Guid? UserId
    {
        get
        {
            var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(raw, out var id) ? id : null;
        }
    }

    [HttpGet]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> List([FromQuery] int take = 100)
    {
        try
        {
            return Ok(await _giftCards.ListAsync(TenantId, take));
        }
        catch (EntitlementDeniedException ex)
        {
            return StatusCode(402, new { message = ex.Message });
        }
    }

    [HttpPost]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> Issue([FromBody] IssueGiftCardRequest request)
    {
        try
        {
            return Ok(await _giftCards.IssueAsync(TenantId, request, UserId));
        }
        catch (EntitlementDeniedException ex)
        {
            return StatusCode(402, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> Get(Guid id)
    {
        var card = await _giftCards.GetAsync(TenantId, id);
        return card == null ? NotFound() : Ok(card);
    }

    [HttpGet("{id:guid}/ledger")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> Ledger(Guid id)
    {
        try
        {
            return Ok(await _giftCards.ListLedgerAsync(TenantId, id));
        }
        catch (EntitlementDeniedException ex)
        {
            return StatusCode(402, new { message = ex.Message });
        }
    }

    [HttpPost("{id:guid}/adjust")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> Adjust(Guid id, [FromBody] AdjustGiftCardRequest request)
    {
        try
        {
            return Ok(await _giftCards.AdjustAsync(TenantId, id, request, UserId));
        }
        catch (EntitlementDeniedException ex)
        {
            return StatusCode(402, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("{id:guid}/status")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] Dictionary<string, string> body)
    {
        try
        {
            var status = body.GetValueOrDefault("status") ?? "";
            return Ok(await _giftCards.SetStatusAsync(TenantId, id, status));
        }
        catch (EntitlementDeniedException ex)
        {
            return StatusCode(402, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("preview")]
    [AllowAnonymous]
    public async Task<IActionResult> Preview([FromBody] PreviewGiftCardRequest request)
    {
        try
        {
            return Ok(await _giftCards.PreviewAsync(TenantId, request.Code, request.OrderTotal));
        }
        catch (EntitlementDeniedException ex)
        {
            return StatusCode(402, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("store-credit/me")]
    [Authorize]
    public async Task<IActionResult> MyStoreCredit()
    {
        if (UserId is not Guid uid) return Unauthorized();
        var balance = await _giftCards.GetStoreCreditBalanceAsync(TenantId, uid);
        return Ok(new StoreCreditBalanceResponse { Balance = balance });
    }

    [HttpPost("lookup")]
    [AllowAnonymous]
    public async Task<IActionResult> Lookup([FromBody] LookupGiftCardRequest request)
    {
        try
        {
            return Ok(await _giftCards.LookupAsync(TenantId, request.Code));
        }
        catch (EntitlementDeniedException ex)
        {
            return StatusCode(402, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("purchase/checkout")]
    [AllowAnonymous]
    public async Task<IActionResult> PurchaseCheckout([FromBody] PurchaseGiftCardCheckoutRequest request)
    {
        try
        {
            return Ok(await _purchases.StartCheckoutAsync(TenantId, request, UserId));
        }
        catch (EntitlementDeniedException ex)
        {
            return StatusCode(402, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("purchase/resolve")]
    [AllowAnonymous]
    public async Task<IActionResult> ResolvePurchase([FromQuery] string sessionId)
    {
        try
        {
            var result = await _purchases.ResolveSessionAsync(TenantId, sessionId);
            return result == null ? NotFound(new { message = "Purchase not found." }) : Ok(result);
        }
        catch (EntitlementDeniedException ex)
        {
            return StatusCode(402, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
