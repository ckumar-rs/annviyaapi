using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/platform")]
[Authorize(Policy = "PlatformAdmin")]
public class PlatformAdminController : ControllerBase
{
    private readonly IPlatformAdminService _platform;
    private readonly IThemeService _themes;
    private readonly IStoreDomainService _domains;
    private readonly IPlatformBillingService _billing;
    private readonly ISocialAuthConfigService _socialAuth;
    private readonly IAuditLogService _audit;
    private readonly IPlatformSettingsService _settings;
    private readonly IPlatformStaffService _staff;
    private readonly IEmailService _email;
    private readonly ISMSService _sms;

    public PlatformAdminController(
        IPlatformAdminService platform,
        IThemeService themes,
        IStoreDomainService domains,
        IPlatformBillingService billing,
        ISocialAuthConfigService socialAuth,
        IAuditLogService audit,
        IPlatformSettingsService settings,
        IPlatformStaffService staff,
        IEmailService email,
        ISMSService sms)
    {
        _platform = platform;
        _themes = themes;
        _domains = domains;
        _billing = billing;
        _socialAuth = socialAuth;
        _audit = audit;
        _settings = settings;
        _staff = staff;
        _email = email;
        _sms = sms;
    }

    private Guid ActorId =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : Guid.Empty;

    [HttpGet("overview")]
    public async Task<IActionResult> Overview() =>
        Ok(await _platform.GetOverviewAsync());

    [HttpGet("ops")]
    public async Task<IActionResult> OpsInbox() =>
        Ok(await _platform.GetOpsInboxAsync());

    [HttpPost("ops/ack")]
    public async Task<IActionResult> AckOpsItem([FromBody] PlatformOpsDismissRequest request)
    {
        var (ok, error) = await _platform.DismissOpsItemAsync(request, ActorId, ack: true);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPost("ops/snooze")]
    public async Task<IActionResult> SnoozeOpsItem([FromBody] PlatformOpsDismissRequest request)
    {
        var (ok, error) = await _platform.DismissOpsItemAsync(request, ActorId, ack: false);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpGet("health")]
    public async Task<IActionResult> PlatformHealth() =>
        Ok(await _platform.GetHealthAsync());

    [HttpPost("ops/run-jobs")]
    public async Task<IActionResult> RunOpsJobs([FromBody] PlatformOpsRunJobsRequest? request)
    {
        request ??= new PlatformOpsRunJobsRequest();
        var result = new PlatformOpsRunJobsResponse();
        if (request.Renewals)
            result.RenewalsCreated = await _billing.ProcessRenewalsAsync();
        if (request.GraceSuspensions)
            result.GraceSuspensions = await _billing.ProcessGraceSuspensionsAsync();
        if (request.DnsTls)
            result.DnsTlsUpdated = await _domains.ProcessPendingDnsAndTlsAsync();
        if (request.FeeInvoices)
            result.FeeInvoicesCreated = await _billing.CreateFeeInvoicesFromLedgerAsync();

        _audit.LogPlatformAction(ActorId, "RunOpsJobs", "Platform", null, result);
        return Ok(result);
    }

    [HttpGet("revenue")]
    public async Task<IActionResult> Revenue() =>
        Ok(await _platform.GetRevenueAsync());

    [HttpGet("support/tickets")]
    public async Task<IActionResult> ListTickets([FromQuery] Guid? tenantId = null, [FromQuery] string? status = null) =>
        Ok(await _platform.ListSupportTicketsAsync(tenantId, status));

    [HttpPost("support/tickets")]
    public async Task<IActionResult> CreateTicket([FromBody] CreatePlatformSupportTicketRequest request)
    {
        var (ok, ticket, error) = await _platform.CreateSupportTicketAsync(request, ActorId);
        if (!ok || ticket == null) return BadRequest(new { message = error });
        return Ok(ticket);
    }

    [HttpPut("support/tickets/{id:guid}")]
    public async Task<IActionResult> UpdateTicket(Guid id, [FromBody] UpdatePlatformSupportTicketRequest request)
    {
        var (ok, ticket, error) = await _platform.UpdateSupportTicketAsync(id, request, ActorId);
        if (!ok || ticket == null) return BadRequest(new { message = error });
        return Ok(ticket);
    }

    [HttpDelete("support/tickets/{id:guid}")]
    public async Task<IActionResult> DeleteTicket(Guid id)
    {
        var (ok, error) = await _platform.DeleteSupportTicketAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpGet("tenants")]
    public async Task<IActionResult> ListTenants() =>
        Ok(await _platform.ListTenantsAsync());

    [HttpPost("tenants")]
    public async Task<IActionResult> ProvisionTenant([FromBody] PlatformProvisionTenantRequest request)
    {
        var (ok, result, error) = await _platform.ProvisionTenantWithOwnerInviteAsync(request, ActorId);
        if (!ok || result == null) return BadRequest(new { message = error });
        return Ok(result);
    }

    [HttpPost("tenants/{id:guid}/resend-invite")]
    public async Task<IActionResult> ResendOwnerInvite(Guid id)
    {
        var (ok, result, error) = await _platform.ResendOwnerInviteAsync(id, ActorId);
        if (!ok || result == null) return BadRequest(new { message = error });
        return Ok(result);
    }

    [HttpGet("tenants/{id:guid}/notes")]
    public async Task<IActionResult> ListTenantNotes(Guid id) =>
        Ok(await _platform.ListTenantNotesAsync(id));

    [HttpPost("tenants/{id:guid}/notes")]
    public async Task<IActionResult> AddTenantNote(Guid id, [FromBody] CreatePlatformTenantNoteRequest request)
    {
        var (ok, note, error) = await _platform.AddTenantNoteAsync(id, request.Body, ActorId);
        if (!ok || note == null) return BadRequest(new { message = error });
        return Ok(note);
    }

    [HttpPut("tenants/{id:guid}/notes/{noteId:guid}")]
    public async Task<IActionResult> UpdateTenantNote(
        Guid id,
        Guid noteId,
        [FromBody] UpdatePlatformTenantNoteRequest request)
    {
        var (ok, note, error) = await _platform.UpdateTenantNoteAsync(id, noteId, request.Body, ActorId);
        if (!ok || note == null) return BadRequest(new { message = error });
        return Ok(note);
    }

    [HttpDelete("tenants/{id:guid}/notes/{noteId:guid}")]
    public async Task<IActionResult> DeleteTenantNote(Guid id, Guid noteId)
    {
        var (ok, error) = await _platform.DeleteTenantNoteAsync(id, noteId, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPut("tenants/{id:guid}")]
    public async Task<IActionResult> UpdateTenant(Guid id, [FromBody] UpdatePlatformTenantRequest request)
    {
        var (ok, tenant, error) = await _platform.UpdateTenantAsync(id, request, ActorId);
        if (!ok || tenant == null) return BadRequest(new { message = error });
        return Ok(tenant);
    }

    [HttpGet("tenants/{id:guid}/timeline")]
    public async Task<IActionResult> TenantTimeline(Guid id, [FromQuery] int take = 50) =>
        Ok(await _platform.GetTenantTimelineAsync(id, take));

    [HttpGet("domains")]
    public async Task<IActionResult> ListDomains() =>
        Ok(await _domains.ListAllForPlatformAsync());

    [HttpPost("domains/{id:guid}/tls-ready")]
    public async Task<IActionResult> MarkDomainTlsReady(Guid id)
    {
        var (ok, domain, error) = await _domains.MarkTlsReadyAsync(ActorId, id, isPlatformAdmin: true);
        if (!ok) return BadRequest(new { message = error });
        return Ok(domain);
    }

    [HttpPost("domains/{id:guid}/recheck")]
    public async Task<IActionResult> RecheckDomain(Guid id)
    {
        var (ok, domain, error) = await _domains.RecheckForPlatformAsync(ActorId, id);
        if (!ok) return BadRequest(new { message = error });
        return Ok(domain);
    }

    /// <summary>Edge/TLS provider callback. Header: X-Tls-Webhook-Secret</summary>
    [AllowAnonymous]
    [HttpPost("domains/tls-webhook")]
    public async Task<IActionResult> TlsWebhook(
        [FromBody] TlsReadyWebhookRequest request,
        [FromHeader(Name = "X-Tls-Webhook-Secret")] string? secret)
    {
        var expected = await _settings.GetAsync(PlatformSettingsService.TlsWebhookSecret);
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(secret)
            || !string.Equals(expected, secret, StringComparison.Ordinal))
        {
            return Unauthorized(new { message = "Invalid TLS webhook secret." });
        }

        var (ok, domain, error) = await _domains.MarkTlsReadyAsync(Guid.Empty, request.DomainId, isPlatformAdmin: true);
        if (!ok) return BadRequest(new { message = error });
        _audit.LogPlatformAction(Guid.Empty, "TlsWebhookReady", "StoreDomain", request.DomainId.ToString(),
            new { RequestHostname = request.Hostname, DomainHostname = domain?.Hostname });
        return Ok(domain);
    }

    [HttpDelete("domains/{id:guid}")]
    public async Task<IActionResult> DeleteDomain(Guid id)
    {
        var (ok, error) = await _domains.DeleteAsync(ActorId, id, isPlatformAdmin: true);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpGet("themes")]
    public async Task<IActionResult> ListThemes() =>
        Ok(await _themes.ListAsync(activeOnly: false));

    [HttpPut("themes")]
    public async Task<IActionResult> UpsertTheme([FromBody] UpsertThemeRequest request)
    {
        var (ok, theme, error) = await _themes.UpsertAsync(request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(theme);
    }

    [HttpPut("themes/{id}/active")]
    public async Task<IActionResult> SetThemeActive(string id, [FromBody] PlatformThemeActiveRequest request)
    {
        var (ok, error) = await _themes.SetActiveAsync(id, request.IsActive, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpDelete("themes/{id}")]
    public async Task<IActionResult> DeleteTheme(string id)
    {
        var (ok, error) = await _themes.DeleteAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPut("tenants/{id:guid}/status")]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] PlatformTenantStatusRequest request)
    {
        var (ok, error) = await _platform.SetTenantStatusAsync(id, request.Status);
        if (!ok) return BadRequest(new { message = error });
        _platform.AuditStatusChange(ActorId, id, request.Status);
        return Ok(new { success = true });
    }

    [HttpPut("tenants/{id:guid}/plan")]
    public async Task<IActionResult> AssignPlan(Guid id, [FromBody] AssignTenantPlanRequest request)
    {
        var (ok, error) = await _billing.AssignPlanAsync(id, request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpGet("tenants/{id:guid}/subscription")]
    public async Task<IActionResult> TenantSubscription(Guid id)
    {
        var sub = await _billing.GetSubscriptionAsync(id);
        if (sub == null) return NotFound(new { message = "No subscription." });
        return Ok(sub);
    }

    [HttpGet("tenants/{id:guid}/billing")]
    public async Task<IActionResult> TenantBilling(Guid id) =>
        Ok(await _billing.GetTenantBillingSummaryAsync(id));

    [HttpGet("feature-catalog")]
    public async Task<IActionResult> FeatureCatalog([FromQuery] bool activeOnly = true) =>
        Ok(await _billing.GetFeatureCatalogAsync(activeOnly));

    [HttpPut("feature-catalog")]
    public async Task<IActionResult> UpsertFeatureCatalog([FromBody] UpsertPlatformFeatureCatalogRequest request)
    {
        var (ok, item, error) = await _billing.UpsertFeatureCatalogAsync(request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(item);
    }

    [HttpDelete("feature-catalog/{featureKey}")]
    public async Task<IActionResult> DeleteFeatureCatalog(string featureKey)
    {
        var (ok, error) = await _billing.DeleteFeatureCatalogAsync(featureKey, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPost("tenants/{id:guid}/impersonate")]
    public async Task<IActionResult> StartImpersonation(Guid id)
    {
        var tenants = await _platform.ListTenantsAsync();
        var tenant = tenants.FirstOrDefault(t => t.Id == id);
        if (tenant == null) return NotFound(new { message = "Tenant not found." });

        var ttlRaw = await _settings.GetAsync(PlatformSettingsService.ImpersonationTtlMinutes);
        var ttlMinutes = int.TryParse(ttlRaw, out var parsedTtl) ? parsedTtl : 60;
        ttlMinutes = Math.Clamp(ttlMinutes, 5, 24 * 60);
        var expiresAt = DateTime.UtcNow.AddMinutes(ttlMinutes);
        _audit.LogPlatformAction(ActorId, "StartImpersonation", "Tenant", id.ToString(),
            new { tenant.Name, expiresAt, ttlMinutes });

        return Ok(new StartImpersonationResponse
        {
            TenantId = tenant.Id,
            TenantName = string.IsNullOrWhiteSpace(tenant.StoreName) ? tenant.Name : tenant.StoreName,
            ExpiresAt = expiresAt,
            TtlMinutes = ttlMinutes
        });
    }

    [HttpGet("plans")]
    public async Task<IActionResult> ListPlans() =>
        Ok(await _billing.ListPlansAsync(activeOnly: false));

    [HttpPut("plans")]
    public async Task<IActionResult> UpsertPlan([FromBody] UpsertPlatformPlanRequest request)
    {
        var (ok, plan, error) = await _billing.UpsertPlanAsync(request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(plan);
    }

    [HttpDelete("plans/{id}")]
    public async Task<IActionResult> DeletePlan(string id)
    {
        var (ok, error) = await _billing.DeletePlanAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpGet("add-ons")]
    public async Task<IActionResult> ListAddOns() =>
        Ok(await _billing.ListAddOnsAsync(activeOnly: false));

    [HttpPut("add-ons")]
    public async Task<IActionResult> UpsertAddOn([FromBody] UpsertPlatformAddOnRequest request)
    {
        var (ok, addOn, error) = await _billing.UpsertAddOnAsync(request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(addOn);
    }

    [HttpDelete("add-ons/{id}")]
    public async Task<IActionResult> DeleteAddOn(string id)
    {
        var (ok, error) = await _billing.DeleteAddOnAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpGet("fees")]
    public async Task<IActionResult> ListFees() =>
        Ok(await _billing.ListFeeConfigsAsync());

    [HttpPut("fees")]
    public async Task<IActionResult> UpsertFee([FromBody] UpsertPlatformFeeConfigRequest request)
    {
        var (ok, fee, error) = await _billing.UpsertFeeConfigAsync(request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(fee);
    }

    [HttpDelete("fees/{id:guid}")]
    public async Task<IActionResult> DeleteFee(Guid id)
    {
        var (ok, error) = await _billing.DeleteFeeConfigAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpGet("concierge")]
    public async Task<IActionResult> ListConcierge() =>
        Ok(await _billing.ListConciergeAsync(activeOnly: false));

    [HttpPut("concierge")]
    public async Task<IActionResult> UpsertConcierge([FromBody] UpsertConciergePackageRequest request)
    {
        var (ok, pkg, error) = await _billing.UpsertConciergeAsync(request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(pkg);
    }

    [HttpGet("gateways/providers")]
    public async Task<IActionResult> ListProviders() =>
        Ok(await _billing.ListProvidersAsync());

    [HttpGet("gateways")]
    public async Task<IActionResult> ListGateways([FromQuery] string? scope = null, [FromQuery] Guid? tenantId = null) =>
        Ok(await _billing.ListGatewayConfigsAsync(scope, tenantId));

    [HttpPut("gateways")]
    public async Task<IActionResult> UpsertGateway([FromBody] UpsertPaymentGatewayConfigRequest request)
    {
        var (ok, config, error) = await _billing.UpsertGatewayConfigAsync(request, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(config);
    }

    [HttpDelete("gateways/{id:guid}")]
    public async Task<IActionResult> DeleteGateway(Guid id)
    {
        var (ok, error) = await _billing.DeleteGatewayConfigAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpGet("invoices")]
    public async Task<IActionResult> ListInvoices(
        [FromQuery] string? status = null,
        [FromQuery] Guid? tenantId = null,
        [FromQuery] int take = 100) =>
        Ok(await _billing.ListInvoicesAsync(status, tenantId, take));

    [HttpPost("invoices/{id:guid}/mark-paid")]
    public async Task<IActionResult> MarkInvoicePaid(Guid id, [FromBody] MarkInvoicePaidRequest? request)
    {
        var (ok, error) = await _billing.MarkInvoicePaidAsync(id, request?.ProviderPaymentId, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPost("invoices/{id:guid}/cancel")]
    public async Task<IActionResult> CancelInvoice(Guid id)
    {
        var (ok, error) = await _billing.CancelInvoiceAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPost("invoices/{id:guid}/refund")]
    public async Task<IActionResult> RefundInvoice(Guid id)
    {
        var (ok, error) = await _billing.RefundInvoiceAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPost("invoices/{id:guid}/remind")]
    public async Task<IActionResult> RemindInvoice(Guid id)
    {
        var (ok, error) = await _billing.SendInvoicePaymentReminderAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPost("invoices/remind-bulk")]
    public async Task<IActionResult> RemindInvoicesBulk([FromBody] BulkRemindInvoicesRequest request)
    {
        var result = new BulkRemindInvoicesResponse();
        foreach (var invoiceId in request.InvoiceIds.Distinct())
        {
            var (ok, error) = await _billing.SendInvoicePaymentReminderAsync(invoiceId, ActorId);
            if (ok) result.Sent++;
            else
            {
                result.Failed++;
                if (!string.IsNullOrWhiteSpace(error))
                    result.Errors.Add($"{invoiceId}: {error}");
            }
        }

        _audit.LogPlatformAction(ActorId, "BulkRemindInvoices", "Invoice", null,
            new { result.Sent, result.Failed });
        return Ok(result);
    }

    [HttpGet("invoices/{id:guid}")]
    public async Task<IActionResult> GetInvoice(Guid id)
    {
        var (ok, invoice, html, error) = await _billing.GetInvoiceDetailAsync(id);
        if (!ok || invoice == null) return NotFound(new { message = error });
        return Ok(new { invoice, html });
    }

    [HttpGet("invoices/{id:guid}/html")]
    public async Task<IActionResult> GetInvoiceHtml(Guid id)
    {
        var (ok, _, html, error) = await _billing.GetInvoiceDetailAsync(id);
        if (!ok || html == null) return NotFound(new { message = error });
        return Content(html, "text/html");
    }

    [HttpGet("usage")]
    public async Task<IActionResult> ListUsage() =>
        Ok(await _billing.ListUsageAsync());

    [HttpGet("collections")]
    public async Task<IActionResult> ListCollections([FromQuery] int take = 100) =>
        Ok(await _billing.ListCollectionsAsync(take));

    [HttpPost("fees/invoice-pending")]
    public async Task<IActionResult> InvoicePendingFees()
    {
        var n = await _billing.CreateFeeInvoicesFromLedgerAsync();
        return Ok(new { invoicesCreated = n });
    }

    [HttpGet("audit")]
    public async Task<IActionResult> ListAudit(
        [FromQuery] string? action = null,
        [FromQuery] string? entityType = null,
        [FromQuery] int take = 100) =>
        Ok(await _audit.ListAsync(action, entityType, take));

    [HttpGet("audit/export")]
    public async Task<IActionResult> ExportAudit(
        [FromQuery] string? action = null,
        [FromQuery] string? entityType = null,
        [FromQuery] int take = 2000)
    {
        var csv = await _audit.ExportCsvAsync(action, entityType, take);
        return File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv", "platform-audit.csv");
    }

    [HttpGet("settings/notifications")]
    public async Task<IActionResult> GetNotificationSettings() =>
        Ok(await _settings.GetNotificationSettingsAsync());

    [HttpPut("settings/notifications")]
    public async Task<IActionResult> UpsertNotificationSettings([FromBody] UpsertPlatformNotificationSettingsRequest request) =>
        Ok(await _settings.UpsertNotificationSettingsAsync(request, ActorId));

    [HttpPost("settings/test-email")]
    public async Task<IActionResult> TestEmail([FromBody] PlatformTestMessageRequest request)
    {
        var key = await _settings.GetAsync(PlatformSettingsService.EmailResendApiKey);
        if (string.IsNullOrWhiteSpace(key))
        {
            return BadRequest(new { message = "Resend API key is not configured." });
        }

        if (string.IsNullOrWhiteSpace(request.To) || !request.To.Contains('@'))
        {
            return BadRequest(new { message = "Valid email is required." });
        }

        await _email.SendEmailAsync(
            request.To.Trim(),
            "StorePilot test email",
            "This is a platform test email from StorePilot settings.",
            "<p>This is a platform test email from StorePilot settings.</p>");
        _audit.LogPlatformAction(ActorId, "SendTestEmail", "PlatformSettings", null, new { request.To });
        return Ok(new { success = true });
    }

    [HttpPost("settings/test-sms")]
    public async Task<IActionResult> TestSms([FromBody] PlatformTestMessageRequest request)
    {
        var key = await _settings.GetAsync(PlatformSettingsService.SmsGupshupApiKey);
        if (string.IsNullOrWhiteSpace(key))
        {
            return BadRequest(new { message = "Gupshup API key is not configured." });
        }

        if (string.IsNullOrWhiteSpace(request.To))
        {
            return BadRequest(new { message = "Phone number is required." });
        }

        await _sms.SendSMSAsync(request.To.Trim(), "StorePilot test SMS from platform settings.", tenantId: null);
        _audit.LogPlatformAction(ActorId, "SendTestSms", "PlatformSettings", null, new { request.To });
        return Ok(new { success = true });
    }

    [HttpGet("staff")]
    public async Task<IActionResult> ListStaff() =>
        Ok(await _staff.ListAsync());

    [HttpPost("staff/invite")]
    public async Task<IActionResult> InviteStaff([FromBody] InvitePlatformStaffRequest request)
    {
        var (ok, member, error) = await _staff.InviteAsync(request, ActorId);
        if (!ok || member == null) return BadRequest(new { message = error });
        if (!string.IsNullOrWhiteSpace(error))
        {
            return Ok(new { member, warning = error });
        }

        return Ok(member);
    }

    [HttpPost("staff/{id:guid}/deactivate")]
    public async Task<IActionResult> DeactivateStaff(Guid id)
    {
        var (ok, error) = await _staff.DeactivateAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpPost("staff/{id:guid}/reactivate")]
    public async Task<IActionResult> ReactivateStaff(Guid id)
    {
        var (ok, error) = await _staff.ReactivateAsync(id, ActorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    [HttpGet("social-auth")]
    public async Task<IActionResult> ListSocialAuth([FromQuery] string? scope = null, [FromQuery] Guid? tenantId = null) =>
        Ok(await _socialAuth.ListAsync(scope, tenantId));

    [HttpPut("social-auth")]
    public async Task<IActionResult> UpsertSocialAuth([FromBody] UpsertSocialAuthConfigRequest request)
    {
        var (ok, config, error) = await _socialAuth.UpsertAsync(request, ActorId, isPlatformAdmin: true);
        if (!ok) return BadRequest(new { message = error });
        return Ok(config);
    }

    [HttpDelete("social-auth/{id:guid}")]
    public async Task<IActionResult> DeleteSocialAuth(Guid id)
    {
        var (ok, error) = await _socialAuth.DeleteAsync(id, ActorId, isPlatformAdmin: true);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }
}
