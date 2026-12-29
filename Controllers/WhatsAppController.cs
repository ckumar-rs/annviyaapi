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
[Route("api/whatsapp")]
public class WhatsAppController : ControllerBase
{
    private readonly IWhatsAppOrderService _whatsApp;
    private readonly ITenantContext _tenantContext;
    private readonly ITenantMembershipService _memberships;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<WhatsAppController> _logger;

    public WhatsAppController(
        IWhatsAppOrderService whatsApp,
        ITenantContext tenantContext,
        ITenantMembershipService memberships,
        IHostEnvironment environment,
        ILogger<WhatsAppController> logger)
    {
        _whatsApp = whatsApp;
        _tenantContext = tenantContext;
        _memberships = memberships;
        _environment = environment;
        _logger = logger;
    }

    /// <summary>Meta Cloud API webhook verification.</summary>
    [HttpGet("webhook")]
    [AllowAnonymous]
    public async Task<IActionResult> VerifyWebhook(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? verifyToken,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        if (await _whatsApp.VerifyWebhookAsync(mode, verifyToken) && !string.IsNullOrEmpty(challenge))
        {
            return Content(challenge, "text/plain");
        }

        return Unauthorized();
    }

    /// <summary>Meta Cloud API inbound messages. Always 200 after a valid signature so Meta does not retry forever.</summary>
    [HttpPost("webhook")]
    [AllowAnonymous]
    public async Task<IActionResult> ReceiveWebhook()
    {
        Request.EnableBuffering();
        using var reader = new StreamReader(Request.Body, leaveOpen: true);
        var raw = await reader.ReadToEndAsync();
        Request.Body.Position = 0;

        var signature = Request.Headers["X-Hub-Signature-256"].ToString();
        if (!await _whatsApp.ValidateSignatureAsync(raw, signature))
        {
            return Unauthorized();
        }

        try
        {
            await _whatsApp.HandleWebhookAsync(raw);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WhatsApp webhook processing failed.");
        }

        return Ok(new { received = true });
    }

    /// <summary>Public click-to-chat destinations. No tokens or phone-number IDs.</summary>
    [HttpGet("order-channels")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ChatOrderChannelsResponse), 200)]
    public async Task<IActionResult> GetOrderChannels()
    {
        return Ok(await _whatsApp.GetPublicOrderChannelsAsync());
    }

    /// <summary>Website chat that uses the same COD order engine as WhatsApp, Messenger, and Instagram.</summary>
    [HttpPost("order-chat")]
    [AllowAnonymous]
    [EnableRateLimiting("fixed")]
    [ProducesResponseType(typeof(WhatsAppSimulateResponse), 200)]
    public async Task<IActionResult> OrderChat([FromBody] ChatOrderMessageRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.From) || string.IsNullOrWhiteSpace(request.Text))
        {
            return BadRequest(new { message = "from and text are required." });
        }

        var text = request.Text.Trim();
        if (text.Length > 500)
        {
            return BadRequest(new { message = "Message is too long." });
        }

        var name = string.IsNullOrWhiteSpace(request.Name) ? null : request.Name.Trim();
        if (name is { Length: > 80 })
        {
            return BadRequest(new { message = "Name is too long." });
        }

        var channel = ChatOrderChannels.Normalize(request.Channel);
        if (ChatOrderChannels.IsSocial(channel) && !ChatOrderLinks.IsWebsiteSocialSender(channel, request.From))
        {
            return BadRequest(new { message = "A website chat session is required for Facebook or Instagram orders." });
        }

        var result = await _whatsApp.HandleInboundAsync(
            request.From.Trim(),
            text,
            name,
            messageId: null,
            sendReplies: false,
            channel);
        return Ok(result);
    }

    [HttpGet("settings")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(WhatsAppSettingsResponse), 200)]
    public async Task<IActionResult> GetSettings()
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        return Ok(await _whatsApp.GetSettingsAsync());
    }

    [HttpPut("settings")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(WhatsAppSettingsResponse), 200)]
    public async Task<IActionResult> UpdateSettings([FromBody] UpdateWhatsAppSettingsRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (request is null)
        {
            return BadRequest(new { message = "Request body is required." });
        }

        try
        {
            return Ok(await _whatsApp.UpdateSettingsAsync(request));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>Owner test chat, and Development local payload without Meta.</summary>
    [HttpPost("simulate")]
    [AllowAnonymous]
    [EnableRateLimiting("fixed")]
    [ProducesResponseType(typeof(WhatsAppSimulateResponse), 200)]
    public async Task<IActionResult> Simulate([FromBody] WhatsAppSimulateRequest request)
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

        var result = await _whatsApp.HandleInboundAsync(
            request.From,
            request.Text,
            request.Name,
            request.MessageId,
            sendReplies: false,
            ChatOrderChannels.WhatsApp);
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
