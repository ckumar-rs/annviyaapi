using System.ComponentModel.DataAnnotations;

namespace ECommerce.DTOs;

public class AbandonedCartSettingsResponse
{
    public Guid TenantId { get; set; }
    public bool IsEnabled { get; set; }
    /// <summary>Minutes after capture before email #1 (default 60 ≈ 1h).</summary>
    public int DelayMinutes { get; set; } = 60;
    /// <summary>Minutes after capture before email #2 (default 1440 ≈ 24h).</summary>
    public int Step2DelayMinutes { get; set; } = 1440;
    /// <summary>Minutes after capture before email #3 (default 2880 ≈ 48h).</summary>
    public int Step3DelayMinutes { get; set; } = 2880;
    /// <summary>Only attach recovery coupon/free-ship incentive on step 3 when cart ≥ this.</summary>
    public decimal IncentiveMinCartTotal { get; set; } = 75;
    public string EmailSubject { get; set; } = "You left something in your cart";
    public string EmailIntro { get; set; } = "Still thinking it over? Your cart is waiting.";
    public string? DiscountCouponCode { get; set; }
}

public class UpsertAbandonedCartSettingsRequest
{
    public bool IsEnabled { get; set; }
    [Range(5, 10080)]
    public int DelayMinutes { get; set; } = 60;
    [Range(30, 20160)]
    public int Step2DelayMinutes { get; set; } = 1440;
    [Range(60, 43200)]
    public int Step3DelayMinutes { get; set; } = 2880;
    [Range(0, 100000)]
    public decimal IncentiveMinCartTotal { get; set; } = 75;
    [Required, MaxLength(200)]
    public string EmailSubject { get; set; } = "You left something in your cart";
    [Required, MaxLength(2000)]
    public string EmailIntro { get; set; } = "Still thinking it over? Your cart is waiting.";
    [MaxLength(64)]
    public string? DiscountCouponCode { get; set; }
}

public class AbandonedCartListItem
{
    public Guid Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public decimal CartTotal { get; set; }
    public string Currency { get; set; } = "INR";
    public string Status { get; set; } = "Open";
    public DateTime? ReminderSentAt { get; set; }
    public DateTime? RecoveredAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public int ItemCount { get; set; }
}

public class AbandonedCartRecoverResponse
{
    public Guid Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public decimal CartTotal { get; set; }
    public string Currency { get; set; } = "INR";
    public string Status { get; set; } = "Open";
    public string? DiscountCouponCode { get; set; }
    public List<AbandonedCartLineDto> Items { get; set; } = new();
}

public class AbandonedCartLineDto
{
    public Guid ProductId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public string? SelectedColor { get; set; }
    public string? SelectedSize { get; set; }
}

public class CaptureAbandonedCartRequest
{
    [Required, EmailAddress, MaxLength(256)]
    public string Email { get; set; } = string.Empty;

    [MaxLength(8)]
    public string Currency { get; set; } = "INR";

    [MaxLength(30)]
    public string? Phone { get; set; }

    public bool SmsConsent { get; set; }

    public bool WhatsAppConsent { get; set; }

    public List<AbandonedCartLineDto> Items { get; set; } = new();
}

public class ProductUpsellResponse
{
    public Guid Id { get; set; }
    public Guid SourceProductId { get; set; }
    public Guid TargetProductId { get; set; }
    public string? Headline { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; }
    public string? TargetName { get; set; }
    public decimal? TargetPrice { get; set; }
    public string? TargetImageUrl { get; set; }
    public string? TargetSlug { get; set; }
}

public class UpsertProductUpsellRequest
{
    public Guid? Id { get; set; }
    [Required]
    public Guid SourceProductId { get; set; }
    [Required]
    public Guid TargetProductId { get; set; }
    [MaxLength(200)]
    public string? Headline { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class ProductBundleResponse
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal DiscountPercent { get; set; }
    public bool IsActive { get; set; }
    public decimal ListTotal { get; set; }
    public decimal BundleTotal { get; set; }
    public List<ProductBundleItemResponse> Items { get; set; } = new();
}

public class ProductBundleItemResponse
{
    public Guid ProductId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string? Slug { get; set; }
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
}

public class UpsertProductBundleRequest
{
    public Guid? Id { get; set; }
    [Required, MaxLength(160)]
    public string Name { get; set; } = string.Empty;
    [MaxLength(2000)]
    public string? Description { get; set; }
    [Range(0, 90)]
    public decimal DiscountPercent { get; set; }
    public bool IsActive { get; set; } = true;
    [MinLength(2)]
    public List<BundleItemInput> Items { get; set; } = new();
}

public class BundleItemInput
{
    [Required]
    public Guid ProductId { get; set; }
    [Range(1, 99)]
    public int Quantity { get; set; } = 1;
}
