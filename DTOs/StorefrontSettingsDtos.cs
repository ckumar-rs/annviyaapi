namespace ECommerce.DTOs;

public class StorefrontSettingsResponse
{
    /// <summary>Values come from store_settings rows (and gateway resolution for card).</summary>
    public bool HomeDiscoveryEnabled { get; set; }
    public bool HelpComposerEnabled { get; set; }
    public string HelpComposerHeadline { get; set; } = "";
    public string HelpComposerPlaceholder { get; set; } = "";
    public bool HelpComposerCamera { get; set; }
    public bool HelpComposerMic { get; set; }
    public bool HelpComposerOnHome { get; set; }
    public bool HelpComposerOnHelp { get; set; }
    public bool HelpComposerOnContact { get; set; }
    public bool HelpComposerOnChatbot { get; set; }

    /// <summary>Merchant toggle from store_settings.cod_enabled.</summary>
    public bool CodEnabled { get; set; }

    /// <summary>True when an active Stripe/Razorpay gateway is configured in DB.</summary>
    public bool CardEnabled { get; set; }

    /// <summary>Active online gateway id (stripe | razorpay) when CardEnabled.</summary>
    public string? ActivePaymentProvider { get; set; }

    /// <summary>Display name for the active gateway (Stripe / Razorpay).</summary>
    public string? PaymentProviderDisplayName { get; set; }

    /// <summary>Checkout radio label for online pay (e.g. includes UPI for Razorpay).</summary>
    public string? OnlineCheckoutLabel { get; set; }

    /// <summary>Short subtitle under the online pay option.</summary>
    public string? OnlineCheckoutDescription { get; set; }

    /// <summary>Footer / trust instruments offered for this store (from gateway + COD).</summary>
    public List<string> AcceptedPaymentInstruments { get; set; } = new();

    /// <summary>Cart subtotal (USD) at or above which shipping is free.</summary>
    public decimal FreeShippingThresholdUsd { get; set; } = 75m;

    /// <summary>Optional home hero headline (classic layout).</summary>
    public string HomeHeadline { get; set; } = "";

    /// <summary>Optional home hero supporting sentence.</summary>
    public string HomeSubhead { get; set; } = "";

    public bool HomeShowCategories { get; set; } = true;
    public bool HomeShowDeals { get; set; } = true;
    public bool HomeShowFeatured { get; set; } = true;
    public bool HomeShowBundles { get; set; } = true;
    public bool HomeShowRecentlyViewed { get; set; } = true;

    /// <summary>Pre-footer teal CTA band.</summary>
    public bool FooterCtaEnabled { get; set; } = true;
    /// <summary>Empty uses Shop + store name.</summary>
    public string FooterCtaHeadline { get; set; } = "";
    /// <summary>Empty uses payment-derived checkout blurb.</summary>
    public string FooterCtaSubhead { get; set; } = "";
    /// <summary>Empty uses Browse products.</summary>
    public string FooterCtaButtonLabel { get; set; } = "";
    /// <summary>Empty uses /products.</summary>
    public string FooterCtaButtonHref { get; set; } = "";

    /// <summary>Empty uses Live catalog and secure checkout from store name.</summary>
    public string FooterAbout { get; set; } = "";
    public bool FooterShowProducts { get; set; } = true;
    public bool FooterShowPricing { get; set; } = true;
    public bool FooterShowAbout { get; set; } = true;
    public bool FooterShowCart { get; set; } = true;
    public bool FooterShowHelp { get; set; } = true;
    public bool FooterShowContact { get; set; } = true;
    public bool FooterShowTerms { get; set; } = true;
    public bool FooterShowPrivacy { get; set; } = true;
    public bool FooterShowConnect { get; set; } = true;
}

public class CurrencySettingsResponse
{
    /// <summary>Regions shoppers may pick in the storefront switcher (US, IND, EU, DXB).</summary>
    public List<string> EnabledRegions { get; set; } = new();

    /// <summary>Default region when the shopper has no saved preference.</summary>
    public string DefaultRegion { get; set; } = "US";

    /// <summary>All regions the platform supports.</summary>
    public List<string> AvailableRegions { get; set; } = new();
}

public class UpdateCurrencySettingsRequest
{
    public List<string> EnabledRegions { get; set; } = new();
    public string DefaultRegion { get; set; } = "US";
}

public record MarketplaceShopLink(string Id, string Label, string Href, bool CustomUrl);

public record MarketplaceShopLinksResponse(IReadOnlyList<MarketplaceShopLink> Shops);

public class UpdateMarketplaceShopLinksRequest
{
    public string? AmazonUrl { get; set; }
    public string? FlipkartUrl { get; set; }
    public string? ZeptoUrl { get; set; }
    public string? MeeshoUrl { get; set; }
}

public class UpdateStorefrontSettingsRequest
{
    public bool HomeDiscoveryEnabled { get; set; }
    public bool HelpComposerEnabled { get; set; }
    public string? HelpComposerHeadline { get; set; }
    public string? HelpComposerPlaceholder { get; set; }
    public bool HelpComposerCamera { get; set; }
    public bool HelpComposerMic { get; set; }
    public bool HelpComposerOnHome { get; set; }
    public bool HelpComposerOnHelp { get; set; }
    public bool HelpComposerOnContact { get; set; }
    public bool HelpComposerOnChatbot { get; set; }
    public bool CodEnabled { get; set; }
    public decimal? FreeShippingThresholdUsd { get; set; }

    public string? HomeHeadline { get; set; }
    public string? HomeSubhead { get; set; }
    public bool HomeShowCategories { get; set; } = true;
    public bool HomeShowDeals { get; set; } = true;
    public bool HomeShowFeatured { get; set; } = true;
    public bool HomeShowBundles { get; set; } = true;
    public bool HomeShowRecentlyViewed { get; set; } = true;

    public bool FooterCtaEnabled { get; set; } = true;
    public string? FooterCtaHeadline { get; set; }
    public string? FooterCtaSubhead { get; set; }
    public string? FooterCtaButtonLabel { get; set; }
    public string? FooterCtaButtonHref { get; set; }

    public string? FooterAbout { get; set; }
    public bool FooterShowProducts { get; set; } = true;
    public bool FooterShowPricing { get; set; } = true;
    public bool FooterShowAbout { get; set; } = true;
    public bool FooterShowCart { get; set; } = true;
    public bool FooterShowHelp { get; set; } = true;
    public bool FooterShowContact { get; set; } = true;
    public bool FooterShowTerms { get; set; } = true;
    public bool FooterShowPrivacy { get; set; } = true;
    public bool FooterShowConnect { get; set; } = true;
}
