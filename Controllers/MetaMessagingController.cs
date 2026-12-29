using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Models;
using ECommerce.Services;
using ECommerce.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/meta")]
public class MetaMessagingController : ControllerBase
{
    private readonly IWhatsAppOrderService _chatOrders;
    private readonly ITenantContext _tenantContext;
    private readonly ITenantMembershipService _memberships;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<MetaMessagingController> _logger;

    public MetaMessagingController(
        IWhatsAppOrderService chatOrders,
        ITenantContext tenantContext,
        ITenantMembershipService memberships,
        IHostEnvironment environment,
        ILogger<MetaMessagingController> logger)
    {
        _chatOrders = chatOrders;
        _tenantContext = tenantContext;
        _memberships = memberships;
        _environment = environment;
        _logger = logger;
    }

    /// <summary>Meta webhook verification for Messenger and Instagram.</summary>
    [HttpGet("webhook")]
    [AllowAnonymous]
    public async Task<IActionResult> VerifyWebhook(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? verifyToken,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        if (await _chatOrders.VerifyMetaWebhookAsync(mode, verifyToken) && !string.IsNullOrEmpty(challenge))
        {
            return Content(challenge, "text/plain");
        }

        return Unauthorized();
    }

    /// <summary>Messenger and Instagram inbound messages.</summary>
    [HttpPost("webhook")]
    [AllowAnonymous]
    public async Task<IActionResult> ReceiveWebhook()
    {
        Request.EnableBuffering();
        using var reader = new StreamReader(Request.Body, leaveOpen: true);
        var raw = await reader.ReadToEndAsync();
        Request.Body.Position = 0;

        var signature = Request.Headers["X-Hub-Signature-256"].ToString();
        if (!await _chatOrders.ValidateMetaSignatureAsync(raw, signature))
        {
            return Unauthorized();
        }

        try
        {
            await _chatOrders.HandleMetaWebhookAsync(raw);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Meta messaging webhook processing failed.");
        }

        return Ok(new { received = true });
    }

    [HttpGet("settings")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(MetaMessagingSettingsResponse), 200)]
    public async Task<IActionResult> GetSettings()
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        return Ok(await _chatOrders.GetMetaSettingsAsync());
    }

    [HttpPut("settings")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(MetaMessagingSettingsResponse), 200)]
    public async Task<IActionResult> UpdateSettings([FromBody] UpdateMetaMessagingSettingsRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (request is null)
        {
            return BadRequest(new { message = "Request body is required." });
        }

        try
        {
            return Ok(await _chatOrders.UpdateMetaSettingsAsync(request));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>Owner test chat for Facebook Messenger or Instagram.</summary>
    [HttpPost("simulate")]
    [AllowAnonymous]
    [EnableRateLimiting("fixed")]
    [ProducesResponseType(typeof(WhatsAppSimulateResponse), 200)]
    public async Task<IActionResult> Simulate([FromBody] MetaSimulateRequest request)
    {
        var owner = User.Identity?.IsAuthenticated == true && await EnsureOwnerAsync();
        if (!owner && !_environment.IsDevelopment())
        {
            return Unauthorized();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.From) || string.IsNullOrWhiteSpace(request.Text))
        {
            return BadRequest(new { message = "from and text are required." });
        }

        var channel = ChatOrderChannels.Normalize(request.Channel);
        if (!ChatOrderChannels.IsSocial(channel))
        {
            return BadRequest(new { message = "channel must be messenger or instagram." });
        }

        var result = await _chatOrders.HandleInboundAsync(
            request.From,
            request.Text,
            request.Name,
            request.MessageId,
            sendReplies: false,
            channel);
        return Ok(result);
    }

    private async Task<bool> EnsureOwnerAsync()
    {
        if (User.IsInRole(nameof(UserRole.Admin)))
        {
            return true;
        }

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            return false;
        }

        var tenantId = TenantScope.TenantId(_tenantContext);
        var membership = await _memberships.GetActiveOperatorAsync(userId, tenantId);
        return membership != null
               && membership.TenantId == tenantId
               && string.Equals(membership.Role, "Owner", StringComparison.OrdinalIgnoreCase);
    }
}
