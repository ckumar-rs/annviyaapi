using System.Security.Claims;
using System.Data;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Models;
using ECommerce.Services;
using ECommerce.Services.PaymentGateway;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/billing")]
public class BillingController : ControllerBase
{
    private readonly IPlatformBillingService _billing;
    private readonly IPaymentGatewayFactory _gatewayFactory;
    private readonly IDbConnection _db;
    private readonly ITenantMembershipService _memberships;
    private readonly ITenantContext _tenantContext;

    public BillingController(
        IPlatformBillingService billing,
        IPaymentGatewayFactory gatewayFactory,
        IDbConnection db,
        ITenantMembershipService memberships,
        ITenantContext tenantContext)
    {
        _billing = billing;
        _gatewayFactory = gatewayFactory;
        _db = db;
        _memberships = memberships;
        _tenantContext = tenantContext;
    }

    [HttpGet("current")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> Current()
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        var tenantId = await ResolveTenantIdAsync();
        if (tenantId == null) return BadRequest(new { message = "No tenant membership found." });
        return Ok(await _billing.GetTenantBillingSummaryAsync(tenantId.Value));
    }

    [HttpGet("plans")]
    [AllowAnonymous]
    public async Task<IActionResult> PublicPlans() =>
        Ok(await _billing.ListPlansAsync(activeOnly: true));

    [HttpPost("checkout")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> Checkout([FromBody] BillingCheckoutRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        var tenantId = await ResolveTenantIdAsync();
        if (tenantId == null) return BadRequest(new { message = "No tenant membership found." });
        var email = User.FindFirstValue(ClaimTypes.Email);
        var (ok, checkout, error) = await _billing.StartCheckoutAsync(tenantId.Value, request, email);
        if (!ok) return BadRequest(new { message = error });
        return Ok(checkout);
    }

    [HttpPost("pay-invoice/{invoiceId:guid}")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> PayInvoice(Guid invoiceId, [FromQuery] string? returnPath = null)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        var tenantId = await ResolveTenantIdAsync();
        if (tenantId == null) return BadRequest(new { message = "No tenant membership found." });
        var email = User.FindFirstValue(ClaimTypes.Email);
        var (ok, checkout, error) = await _billing.PayInvoiceAsync(tenantId.Value, invoiceId, email, returnPath);
        if (!ok) return BadRequest(new { message = error });
        return Ok(checkout);
    }

    [HttpPost("confirm-razorpay")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> ConfirmRazorpay([FromBody] ConfirmRazorpayBillingRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (request.InvoiceId == Guid.Empty || string.IsNullOrWhiteSpace(request.RazorpayPaymentId))
        {
            return BadRequest(new { message = "InvoiceId and RazorpayPaymentId are required." });
        }

        var tenantId = await ResolveTenantIdAsync();
        if (tenantId == null) return BadRequest(new { message = "No tenant membership found." });

        var owned = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM platform_invoices WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = request.InvoiceId, TenantId = tenantId.Value });
        if (owned == 0) return NotFound(new { message = "Invoice not found." });

        var (ok, error) = await _billing.MarkInvoicePaidAsync(request.InvoiceId, request.RazorpayPaymentId, null);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPost("webhooks/{provider}")]
    [AllowAnonymous]
    public async Task<IActionResult> Webhook(string provider)
    {
        using var reader = new StreamReader(Request.Body);
        var payload = await reader.ReadToEndAsync();
        var headers = Request.Headers.ToDictionary(
            h => h.Key,
            h => h.Value.ToString(),
            StringComparer.OrdinalIgnoreCase);

        var providerId = provider?.Trim().ToLowerInvariant() ?? "";
        var resolved = await _gatewayFactory.ResolveAsync(preferredProviderId: providerId);
        if (resolved == null)
        {
            return BadRequest(new { message = "Provider not configured." });
        }

        var (gateway, credentials) = resolved.Value;
        var result = await gateway.VerifyWebhookAsync(credentials, payload, headers);
        if (!result.Handled)
        {
            return BadRequest(new { message = "Invalid webhook signature or payload." });
        }

        await _billing.ApplyWebhookPaymentAsync(providerId, result);
        return Ok(new { received = true });
    }

    private async Task<Guid?> ResolveTenantIdAsync()
    {
        if (_tenantContext.TenantId != Guid.Empty)
        {
            return _tenantContext.TenantId;
        }

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            return null;
        }

        return await _db.ExecuteScalarAsync<Guid?>(@"
            SELECT tenant_id FROM tenant_memberships
            WHERE user_id = @UserId AND status = 'Active'
            ORDER BY created_at
            LIMIT 1",
            new { UserId = userId });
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

        var tenantId = await ResolveTenantIdAsync();
        if (tenantId == null) return false;

        var membership = await _memberships.GetActiveOperatorAsync(userId, tenantId);
        return membership != null
               && membership.TenantId == tenantId
               && string.Equals(membership.Role, "Owner", StringComparison.OrdinalIgnoreCase);
    }
}

public class ConfirmRazorpayBillingRequest
{
    public Guid InvoiceId { get; set; }
    public string RazorpayPaymentId { get; set; } = string.Empty;
    public string? RazorpayOrderId { get; set; }
    public string? RazorpaySignature { get; set; }
}
