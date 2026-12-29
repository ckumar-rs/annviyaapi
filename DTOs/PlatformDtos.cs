using System.ComponentModel.DataAnnotations;

namespace ECommerce.DTOs;

public class OnboardingStartRequest
{
    [Required, MaxLength(200)]
    public string BusinessName { get; set; } = string.Empty;

    [Required, MaxLength(200)]
    public string StoreName { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string StoreSlug { get; set; } = string.Empty;
}

public class OnboardingBusinessRequest
{
    [Required, MaxLength(200)]
    public string BusinessName { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? BusinessType { get; set; }
}

public class OnboardingBrandingRequest
{
    [MaxLength(500)]
    public string? LogoUrl { get; set; }

    [MaxLength(32)]
    public string? PrimaryColor { get; set; }

    [MaxLength(32)]
    public string? SecondaryColor { get; set; }

    [MaxLength(100)]
    public string? ThemeId { get; set; }
}

public class OnboardingProgressResponse
{
    public Guid? TenantId { get; set; }
    public Guid? StoreId { get; set; }
    public string Step { get; set; } = "AccountCreated";
    public string? BusinessName { get; set; }
    public string? StoreName { get; set; }
    public string? StoreSlug { get; set; }
    public string? LogoUrl { get; set; }
    public string? PrimaryColor { get; set; }
    public string? SecondaryColor { get; set; }
    public string? ThemeId { get; set; }
    public string? PrimaryHostname { get; set; }
    public bool CanPublish { get; set; }

    /// <summary>True when subscription is Active or Trialing — required before business/branding/publish.</summary>
    public bool SubscriptionActive { get; set; }

    /// <summary>True when the merchant still needs to select/pay a plan before configuring.</summary>
    public bool RequiresPlan { get; set; }

    public string? PlanId { get; set; }
    public string? PlanName { get; set; }
    public string? SubscriptionStatus { get; set; }
}

public class ThemeOptionResponse
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string PrimaryColor { get; set; } = string.Empty;
    public string SecondaryColor { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}

public class UpsertThemeRequest
{
    [Required, MaxLength(64)]
    public string Id { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string Name { get; set; } = string.Empty;

    [Required, MaxLength(32)]
    public string PrimaryColor { get; set; } = string.Empty;

    [Required, MaxLength(32)]
    public string SecondaryColor { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;
}

public class StorefrontConfigResponse
{
    public Guid TenantId { get; set; }
    public Guid StoreId { get; set; }
    public string StoreName { get; set; } = "";
    public string? LogoUrl { get; set; }
    public string? PrimaryColor { get; set; }
    public string? SecondaryColor { get; set; }
    public string ThemeId { get; set; } = "default";
    public string? Hostname { get; set; }
    /// <summary>Pro entitlement: strip StorePilot from customer-facing chrome.</summary>
    public bool WhiteLabel { get; set; }
    public bool GiftCardsEnabled { get; set; }
    /// <summary>Platform-wide maintenance / announcement (not per-tenant).</summary>
    public bool MaintenanceMode { get; set; }
    public string? PlatformBanner { get; set; }
}

public class AddStoreDomainRequest
{
    [Required, MaxLength(253)]
    public string Hostname { get; set; } = string.Empty;

    public bool IsPrimary { get; set; }
}

public class StoreDomainResponse
{
    public Guid Id { get; set; }
    public Guid? TenantId { get; set; }
    public string? TenantName { get; set; }
    public string Hostname { get; set; } = string.Empty;
    public string DomainType { get; set; } = string.Empty;
    public string VerificationStatus { get; set; } = string.Empty;
    public bool IsPrimary { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? VerificationToken { get; set; }
    /// <summary>NotRequired | Pending | Ready</summary>
    public string TlsStatus { get; set; } = "NotRequired";
    public string? DnsInstructions { get; set; }
    public string? TlsInstructions { get; set; }
}

public class PlatformTenantResponse
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? OnboardingStep { get; set; }
    public string? StoreName { get; set; }
    public string? PrimaryHostname { get; set; }
    public string? PlanId { get; set; }
    public string? PlanName { get; set; }
    public string? SubscriptionStatus { get; set; }
    public DateTime CreatedAt { get; set; }
    public int OrderCount { get; set; }
    public decimal Gmv30d { get; set; }
    public int OpenTicketCount { get; set; }
}

public class PlatformOverviewResponse
{
    public int TenantCount { get; set; }
    public int ActiveTenantCount { get; set; }
    public int SuspendedTenantCount { get; set; }
    public int OrderCount30d { get; set; }
    public decimal Gmv30d { get; set; }
    public decimal PlatformFeeAccrued30d { get; set; }
    public int OpenTicketCount { get; set; }
    public int PendingTlsDomainCount { get; set; }
    public int UnpaidInvoiceCount { get; set; }
    public int NearLimitTenantCount { get; set; }
    public List<PlatformTenantRevenueRow> TopTenantsByGmv { get; set; } = new();
    public List<PlatformAuditLogSnippet> RecentAudit { get; set; } = new();
    public List<PlatformOnboardingFunnelStep> OnboardingFunnel { get; set; } = new();
}

public class PlatformOnboardingFunnelStep
{
    public string Step { get; set; } = string.Empty;
    public int Count { get; set; }
}

public class PlatformHealthCheck
{
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = "ok"; // ok | warn | error
    public string Detail { get; set; } = string.Empty;
}

public class PlatformHealthResponse
{
    public string Overall { get; set; } = "ok";
    public DateTime CheckedAt { get; set; } = DateTime.UtcNow;
    public List<PlatformHealthCheck> Checks { get; set; } = new();
}

public class PlatformTenantNoteResponse
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Body { get; set; } = string.Empty;
    public Guid? AuthorUserId { get; set; }
    public string? AuthorEmail { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class CreatePlatformTenantNoteRequest
{
    [Required, MaxLength(4000)]
    public string Body { get; set; } = string.Empty;
}

public class UpdatePlatformTenantNoteRequest
{
    [Required, MaxLength(4000)]
    public string Body { get; set; } = string.Empty;
}

/// <summary>Safe tenant profile fields. Slug is intentionally not editable (domains/URLs).</summary>
public class UpdatePlatformTenantRequest
{
    [Required, MaxLength(200)]
    public string BusinessName { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? StoreName { get; set; }
}

public class PlatformAuditLogSnippet
{
    public Guid Id { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string? ActorEmail { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class PlatformRevenueResponse
{
    public decimal Gmv30d { get; set; }
    public decimal GmvAllTime { get; set; }
    public int OrderCount30d { get; set; }
    public int OrderCountAllTime { get; set; }
    public decimal SubscriptionMrr { get; set; }
    public decimal PlatformFeeAccrued30d { get; set; }
    public string Currency { get; set; } = "INR";
    public List<PlatformDailyRevenuePoint> DailyGmv { get; set; } = new();
    public List<PlatformTenantRevenueRow> ByTenant { get; set; } = new();
}

public class PlatformDailyRevenuePoint
{
    public DateTime Day { get; set; }
    public decimal Gmv { get; set; }
    public int OrderCount { get; set; }
}

public class PlatformTenantRevenueRow
{
    public Guid TenantId { get; set; }
    public string TenantName { get; set; } = string.Empty;
    public string? StoreName { get; set; }
    public string? PlanName { get; set; }
    public decimal Gmv30d { get; set; }
    public int OrderCount30d { get; set; }
    public decimal FeeAccrued30d { get; set; }
}

public class PlatformSupportTicketResponse
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string TenantName { get; set; } = string.Empty;
    public string? StoreName { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Status { get; set; } = "Open";
    public string Priority { get; set; } = "Normal";
    public string? RequesterEmail { get; set; }
    public string? ResolutionNote { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class CreatePlatformSupportTicketRequest
{
    [Required]
    public Guid TenantId { get; set; }

    [Required, MaxLength(200)]
    public string Subject { get; set; } = string.Empty;

    [MaxLength(8000)]
    public string Body { get; set; } = string.Empty;

    [MaxLength(20)]
    public string Priority { get; set; } = "Normal";

    [EmailAddress, MaxLength(320)]
    public string? RequesterEmail { get; set; }
}

public class UpdatePlatformSupportTicketRequest
{
    [MaxLength(40)]
    public string? Status { get; set; }

    [MaxLength(20)]
    public string? Priority { get; set; }

    [MaxLength(4000)]
    public string? ResolutionNote { get; set; }
}

public class PlatformTenantStatusRequest
{
    [Required]
    public string Status { get; set; } = "Active";
}

public class PlatformProvisionTenantRequest
{
    [Required, MaxLength(200)]
    public string BusinessName { get; set; } = string.Empty;

    [Required, MaxLength(200)]
    public string StoreName { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string StoreSlug { get; set; } = string.Empty;

    [Required, EmailAddress, MaxLength(320)]
    public string OwnerEmail { get; set; } = string.Empty;
}

public class PlatformProvisionTenantResponse
{
    public Guid TenantId { get; set; }
    public Guid StoreId { get; set; }
    public string StoreSlug { get; set; } = string.Empty;
    public string Hostname { get; set; } = string.Empty;
    public string OwnerEmail { get; set; } = string.Empty;
    public string InviteLink { get; set; } = string.Empty;
    public string OnboardingUrl { get; set; } = string.Empty;
    public bool EmailSent { get; set; }
}

/// <summary>Unified attention queue for platform operators.</summary>
public class PlatformOpsInboxResponse
{
    public int TotalCount { get; set; }
    public int HighCount { get; set; }
    public List<PlatformOpsItem> Items { get; set; } = new();
}

public class PlatformOpsItem
{
    /// <summary>StuckOnboarding | PendingTls | UnpaidInvoice | NearLimit | OverLimit | UrgentTicket | Suspended</summary>
    public string Kind { get; set; } = string.Empty;
    /// <summary>Stable key for ack/snooze: Kind:entityOrTenantId</summary>
    public string ItemKey { get; set; } = string.Empty;
    /// <summary>high | medium | low</summary>
    public string Severity { get; set; } = "medium";
    public string Title { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public Guid? TenantId { get; set; }
    public string? TenantName { get; set; }
    public string? StoreName { get; set; }
    public Guid? EntityId { get; set; }
    /// <summary>Suggested storefront/admin path (relative).</summary>
    public string Href { get; set; } = "/platform";
    public DateTime? CreatedAt { get; set; }
}

public class PlatformOpsDismissRequest
{
    [Required, MaxLength(60)]
    public string Kind { get; set; } = string.Empty;

    public Guid? TenantId { get; set; }
    public Guid? EntityId { get; set; }

    /// <summary>Hours to snooze. Ack uses 168 (7d) when omitted.</summary>
    [Range(1, 720)]
    public int? Hours { get; set; }
}

public class PlatformTenantTimelineEvent
{
    public string Kind { get; set; } = string.Empty; // Audit | Note | Ticket | Invoice
    public string Title { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public DateTime At { get; set; }
    public string? ActorEmail { get; set; }
}

public class BulkRemindInvoicesRequest
{
    [Required, MinLength(1)]
    public List<Guid> InvoiceIds { get; set; } = new();
}

public class BulkRemindInvoicesResponse
{
    public int Sent { get; set; }
    public int Failed { get; set; }
    public List<string> Errors { get; set; } = new();
}

public class PlatformOpsRunJobsRequest
{
    public bool Renewals { get; set; } = true;
    public bool GraceSuspensions { get; set; } = true;
    public bool DnsTls { get; set; } = true;
    public bool FeeInvoices { get; set; } = true;
}

public class PlatformOpsRunJobsResponse
{
    public int RenewalsCreated { get; set; }
    public int GraceSuspensions { get; set; }
    public int DnsTlsUpdated { get; set; }
    public int FeeInvoicesCreated { get; set; }
}

public class PlatformResendInviteResponse
{
    public Guid TenantId { get; set; }
    public string OwnerEmail { get; set; } = string.Empty;
    public string InviteLink { get; set; } = string.Empty;
    public string OnboardingUrl { get; set; } = string.Empty;
    public bool EmailSent { get; set; }
}

public class PlatformThemeActiveRequest
{
    public bool IsActive { get; set; } = true;
}

public class PlatformFeatureCatalogItem
{
    public string FeatureKey { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    /// <summary>boolean | limit</summary>
    public string Kind { get; set; } = "boolean";
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class PlatformNotificationSettingsResponse
{
    public string ResendApiKeyMasked { get; set; } = string.Empty;
    public bool HasResendApiKey { get; set; }
    public string FromEmail { get; set; } = string.Empty;
    public string FromName { get; set; } = string.Empty;
    public string GupshupApiKeyMasked { get; set; } = string.Empty;
    public bool HasGupshupApiKey { get; set; }
    public string GupshupAppName { get; set; } = string.Empty;
    public bool AutoMarkTlsReadyAfterDnsVerify { get; set; } = true;
    public bool HasTlsWebhookSecret { get; set; }
    public string TlsWebhookSecretMasked { get; set; } = string.Empty;
    public int AuditRetentionDays { get; set; } = 90;
    public int ImpersonationTtlMinutes { get; set; } = 60;
    public int BillingGraceDays { get; set; } = 7;
    public bool BillingDunningEmailEnabled { get; set; } = true;
    public int SupportSlaHours { get; set; } = 24;
    public string SupportSlaNote { get; set; } = string.Empty;
    public bool MaintenanceMode { get; set; }
    public string PlatformBanner { get; set; } = string.Empty;
    public bool SecretsEncryptedAtRest { get; set; } = true;
}

public class UpsertPlatformNotificationSettingsRequest
{
    public string? ResendApiKey { get; set; }
    public string? FromEmail { get; set; }
    public string? FromName { get; set; }
    public string? GupshupApiKey { get; set; }
    public string? GupshupAppName { get; set; }
    public bool? AutoMarkTlsReadyAfterDnsVerify { get; set; }
    public string? TlsWebhookSecret { get; set; }
    public int? AuditRetentionDays { get; set; }
    public int? ImpersonationTtlMinutes { get; set; }
    public int? BillingGraceDays { get; set; }
    public bool? BillingDunningEmailEnabled { get; set; }
    public int? SupportSlaHours { get; set; }
    public string? SupportSlaNote { get; set; }
    public bool? MaintenanceMode { get; set; }
    public string? PlatformBanner { get; set; }
}

public class PlatformTestMessageRequest
{
    [Required, MaxLength(255)]
    public string To { get; set; } = string.Empty;
}

public class UpsertPlatformFeatureCatalogRequest
{
    [Required, MaxLength(80)]
    public string FeatureKey { get; set; } = string.Empty;

    [Required, MaxLength(160)]
    public string Label { get; set; } = string.Empty;

    [MaxLength(20)]
    public string Kind { get; set; } = "boolean";

    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class StartImpersonationRequest
{
    [Required]
    public Guid TenantId { get; set; }
}

public class StartImpersonationResponse
{
    public Guid TenantId { get; set; }
    public string TenantName { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public int TtlMinutes { get; set; } = 60;
}

public class TlsReadyWebhookRequest
{
    [Required]
    public Guid DomainId { get; set; }

    [MaxLength(200)]
    public string? Hostname { get; set; }
}

public class PlatformStaffMemberResponse
{
    public Guid Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
}

public class InvitePlatformStaffRequest
{
    [Required, MaxLength(255), EmailAddress]
    public string Email { get; set; } = string.Empty;

    [MaxLength(255)]
    public string? Name { get; set; }
}

public class PlatformUsageRow
{
    public Guid TenantId { get; set; }
    public string TenantName { get; set; } = string.Empty;
    public string? StoreName { get; set; }
    public string PlanId { get; set; } = "starter";
    public string PlanName { get; set; } = "Free";
    public int ProductCount { get; set; }
    public int? MaxProducts { get; set; }
    public int DomainCount { get; set; }
    public int? MaxDomains { get; set; }
    public int ThemeCount { get; set; }
    public int? MaxThemes { get; set; }
    public int SeatCount { get; set; }
    public int? MaxSeats { get; set; }
    public int SmsSent30d { get; set; }
    public int? SmsCreditsLimit { get; set; }
    public decimal FeeAccrued30d { get; set; }
    public int UnpaidInvoiceCount { get; set; }
    public bool NearLimit { get; set; }
    public bool OverLimit { get; set; }
}

