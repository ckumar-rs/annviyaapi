using System.ComponentModel.DataAnnotations;

namespace ECommerce.DTOs;

public class PlatformPlanResponse
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal MonthlyPrice { get; set; }
    public decimal YearlyPrice { get; set; }
    public string Currency { get; set; } = "INR";
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public List<PlanEntitlementResponse> Entitlements { get; set; } = new();
}

public class PlanEntitlementResponse
{
    public string FeatureKey { get; set; } = string.Empty;
    /// <summary>Human label from platform_feature_catalog (e.g. "Max products").</summary>
    public string Label { get; set; } = string.Empty;
    /// <summary>boolean | limit — from feature catalog.</summary>
    public string Kind { get; set; } = "boolean";
    public int SortOrder { get; set; }
    public int? LimitValue { get; set; }
    public bool IsEnabled { get; set; } = true;
    /// <summary>Current usage when returned on a tenant subscription (limits only).</summary>
    public int? Used { get; set; }
}

public class UpsertPlatformPlanRequest
{
    [Required, MaxLength(64)]
    public string Id { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(2000)]
    public string? Description { get; set; }

    [Range(0, 9999999)]
    public decimal MonthlyPrice { get; set; }

    [Range(0, 9999999)]
    public decimal YearlyPrice { get; set; }

    [MaxLength(8)]
    public string Currency { get; set; } = "INR";

    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public List<PlanEntitlementResponse>? Entitlements { get; set; }
}

public class PlatformAddOnResponse
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal MonthlyPrice { get; set; }
    public string Currency { get; set; } = "INR";
    public string? FeatureKey { get; set; }
    public bool IsActive { get; set; } = true;
}

public class UpsertPlatformAddOnRequest
{
    [Required, MaxLength(64)]
    public string Id { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(2000)]
    public string? Description { get; set; }

    [Range(0, 9999999)]
    public decimal MonthlyPrice { get; set; }

    [MaxLength(8)]
    public string Currency { get; set; } = "INR";

    [MaxLength(80)]
    public string? FeatureKey { get; set; }

    public bool IsActive { get; set; } = true;
}

public class PlatformFeeConfigResponse
{
    public Guid Id { get; set; }
    public string? PlanId { get; set; }
    public string FeeType { get; set; } = "GmvPercent";
    public decimal? Percent { get; set; }
    public decimal? FlatAmount { get; set; }
    public string Currency { get; set; } = "INR";
    public bool IsActive { get; set; } = true;
}

public class UpsertPlatformFeeConfigRequest
{
    public Guid? Id { get; set; }

    [MaxLength(64)]
    public string? PlanId { get; set; }

    [Required, MaxLength(40)]
    public string FeeType { get; set; } = "GmvPercent";

    public decimal? Percent { get; set; }
    public decimal? FlatAmount { get; set; }

    [MaxLength(8)]
    public string Currency { get; set; } = "INR";

    public bool IsActive { get; set; } = true;
}

public class ConciergePackageResponse
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public string Currency { get; set; } = "INR";
    public bool IsActive { get; set; } = true;
}

public class UpsertConciergePackageRequest
{
    [Required, MaxLength(64)]
    public string Id { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(2000)]
    public string? Description { get; set; }

    [Range(0, 9999999)]
    public decimal Price { get; set; }

    [MaxLength(8)]
    public string Currency { get; set; } = "INR";

    public bool IsActive { get; set; } = true;
}

public class PaymentGatewayProviderResponse
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
}

public class PaymentGatewayConfigResponse
{
    public Guid Id { get; set; }
    public string Scope { get; set; } = "platform";
    public Guid? TenantId { get; set; }
    public string ProviderId { get; set; } = string.Empty;
    public string? PublishableKey { get; set; }
    public bool HasSecret { get; set; }
    public bool IsActive { get; set; }
    public bool IsDefault { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class UpsertPaymentGatewayConfigRequest
{
    public Guid? Id { get; set; }

    [Required, MaxLength(20)]
    public string Scope { get; set; } = "platform";

    public Guid? TenantId { get; set; }

    [Required, MaxLength(64)]
    public string ProviderId { get; set; } = string.Empty;

    /// <summary>Secret key / key_secret — write-only; omitted keeps existing.</summary>
    [MaxLength(512)]
    public string? SecretKey { get; set; }

    [MaxLength(512)]
    public string? WebhookSecret { get; set; }

    [MaxLength(256)]
    public string? PublishableKey { get; set; }

    /// <summary>Razorpay key_id when different from publishable.</summary>
    [MaxLength(256)]
    public string? KeyId { get; set; }

    public bool IsActive { get; set; } = true;
    public bool IsDefault { get; set; }
}

public class TenantSubscriptionResponse
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string PlanId { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public string Status { get; set; } = "Active";
    public string BillingInterval { get; set; } = "monthly";
    public DateTime? CurrentPeriodStart { get; set; }
    public DateTime? CurrentPeriodEnd { get; set; }
    public string? PaymentProvider { get; set; }
    public List<PlanEntitlementResponse> Entitlements { get; set; } = new();
    public List<PlatformAddOnResponse> ActiveAddOns { get; set; } = new();
}

public class AssignTenantPlanRequest
{
    [Required, MaxLength(64)]
    public string PlanId { get; set; } = string.Empty;

    [MaxLength(20)]
    public string BillingInterval { get; set; } = "monthly";

    public string Status { get; set; } = "Active";
}

public class PlatformInvoiceResponse
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string? TenantName { get; set; }
    public string InvoiceType { get; set; } = "Plan";
    public string? ReferenceId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "INR";
    public string Status { get; set; } = "Pending";
    public string? PaymentProvider { get; set; }
    public string? ProviderPaymentId { get; set; }
    public string? CheckoutUrl { get; set; }
    public string? BillingInterval { get; set; }
    public DateTime? PaidAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class BillingCheckoutRequest
{
    [Required, MaxLength(40)]
    public string Kind { get; set; } = "Plan"; // Plan | AddOn | Concierge

    [Required, MaxLength(120)]
    public string ReferenceId { get; set; } = string.Empty;

    [MaxLength(20)]
    public string BillingInterval { get; set; } = "monthly";

    /// <summary>Relative app path after pay (e.g. /onboarding or /admin/billing).</summary>
    [MaxLength(200)]
    public string? ReturnPath { get; set; }
}

public class BillingCheckoutResponse
{
    public Guid InvoiceId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string? CheckoutUrl { get; set; }
    public string? ProviderOrderId { get; set; }
    public string? ClientSecret { get; set; }
    public string? PublishableKey { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "INR";
}

public class TenantBillingSummaryResponse
{
    public TenantSubscriptionResponse Subscription { get; set; } = new();
    public List<PlatformPlanResponse> AvailablePlans { get; set; } = new();
    public List<PlatformAddOnResponse> AvailableAddOns { get; set; } = new();
    public List<ConciergePackageResponse> ConciergePackages { get; set; } = new();
    public List<PlatformInvoiceResponse> Invoices { get; set; } = new();
    public PlatformInvoiceResponse? PayableInvoice { get; set; }
    public decimal FeeAccruedPending { get; set; }
    public string? ActiveProviderId { get; set; }
    public string? PublishableKey { get; set; }
}

public class PlatformCollectionsRow
{
    public Guid TenantId { get; set; }
    public string TenantName { get; set; } = string.Empty;
    public string? StoreName { get; set; }
    public string SubscriptionStatus { get; set; } = string.Empty;
    public string TenantStatus { get; set; } = string.Empty;
    public Guid InvoiceId { get; set; }
    public string InvoiceType { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "INR";
    public string InvoiceStatus { get; set; } = string.Empty;
    public DateTime InvoiceCreatedAt { get; set; }
    public DateTime? CurrentPeriodEnd { get; set; }
}

public class MarkInvoicePaidRequest
{
    [MaxLength(200)]
    public string? ProviderPaymentId { get; set; }
}
