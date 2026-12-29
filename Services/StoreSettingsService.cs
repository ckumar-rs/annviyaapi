using System.Data;
using System.Globalization;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Utils;

namespace ECommerce.Services;

public class StoreSettingsService : IStoreSettingsService
{
    public const string SalesTaxRateKey = "sales_tax_rate";
    public const string ShippingStandardKey = "shipping_standard_usd";
    public const string ShippingInternationalKey = "shipping_international_usd";
    public const string FreeShippingThresholdKey = "free_shipping_threshold_usd";
    public const string CurrencyEnabledRegionsKey = "currency_enabled_regions";
    public const string CurrencyDefaultRegionKey = "currency_default_region";
    public const decimal DefaultSalesTaxRate = 0.10m;
    public const decimal DefaultShippingStandardUsd = 7m;
    public const decimal DefaultShippingInternationalUsd = 10m;
    public const decimal DefaultFreeShippingThresholdUsd = 75m;

    /// <summary>Supported storefront display FX regions (catalog remains USD).</summary>
    public static readonly string[] AllowedCurrencyRegions = { "US", "IND", "EU", "DXB" };
    /// <summary>Locked to default until the store enables more regions.</summary>
    public const string DefaultCurrencyRegionsCsv = "IND";
    public const string DefaultCurrencyRegion = "IND";

    public const string HomeDiscoveryEnabledKey = "home_discovery_enabled";
    public const string HelpComposerEnabledKey = "help_composer_enabled";
    public const string HelpComposerHeadlineKey = "help_composer_headline";
    public const string HelpComposerPlaceholderKey = "help_composer_placeholder";
    public const string HelpComposerCameraKey = "help_composer_camera";
    public const string HelpComposerMicKey = "help_composer_mic";
    public const string HelpComposerOnHomeKey = "help_composer_on_home";
    public const string HelpComposerOnHelpKey = "help_composer_on_help";
    public const string HelpComposerOnContactKey = "help_composer_on_contact";
    public const string HelpComposerOnChatbotKey = "help_composer_on_chatbot";
    public const string CodEnabledKey = "cod_enabled";
    public const string HomeHeadlineKey = "home_headline";
    public const string HomeSubheadKey = "home_subhead";
    public const string HomeShowCategoriesKey = "home_show_categories";
    public const string HomeShowDealsKey = "home_show_deals";
    public const string HomeShowFeaturedKey = "home_show_featured";
    public const string HomeShowBundlesKey = "home_show_bundles";
    public const string HomeShowRecentlyViewedKey = "home_show_recently_viewed";
    public const string AmazonShopUrlKey = "amazon_shop_url";
    public const string FlipkartShopUrlKey = "flipkart_shop_url";
    public const string ZeptoShopUrlKey = "zepto_shop_url";
    public const string MeeshoShopUrlKey = "meesho_shop_url";
    public const string FooterCtaEnabledKey = "footer_cta_enabled";
    public const string FooterCtaHeadlineKey = "footer_cta_headline";
    public const string FooterCtaSubheadKey = "footer_cta_subhead";
    public const string FooterCtaButtonLabelKey = "footer_cta_button_label";
    public const string FooterCtaButtonHrefKey = "footer_cta_button_href";
    public const string FooterAboutKey = "footer_about";
    public const string FooterShowProductsKey = "footer_show_products";
    public const string FooterShowPricingKey = "footer_show_pricing";
    public const string FooterShowAboutKey = "footer_show_about";
    public const string FooterShowCartKey = "footer_show_cart";
    public const string FooterShowHelpKey = "footer_show_help";
    public const string FooterShowContactKey = "footer_show_contact";
    public const string FooterShowTermsKey = "footer_show_terms";
    public const string FooterShowPrivacyKey = "footer_show_privacy";
    public const string FooterShowConnectKey = "footer_show_connect";

    /// <summary>
    /// Initial rows written into <c>store_settings</c> for new tenants only.
    /// Reads never invent these — missing keys map to false / empty.
    /// </summary>
    private static readonly (string Key, string Value)[] SeedStorefrontPairs =
    {
        (HomeDiscoveryEnabledKey, "true"),
        (HelpComposerEnabledKey, "false"),
        (HelpComposerHeadlineKey, "How can we help?"),
        (HelpComposerPlaceholderKey, "Describe what you are looking for…"),
        (HelpComposerCameraKey, "true"),
        (HelpComposerMicKey, "true"),
        (HelpComposerOnHomeKey, "true"),
        (HelpComposerOnHelpKey, "true"),
        (HelpComposerOnContactKey, "true"),
        (HelpComposerOnChatbotKey, "true"),
        (CodEnabledKey, "true"),
        (HomeHeadlineKey, ""),
        (HomeSubheadKey, ""),
        (HomeShowCategoriesKey, "true"),
        (HomeShowDealsKey, "true"),
        (HomeShowFeaturedKey, "true"),
        (HomeShowBundlesKey, "true"),
        (HomeShowRecentlyViewedKey, "true"),
        (FooterCtaEnabledKey, "true"),
        (FooterCtaHeadlineKey, ""),
        (FooterCtaSubheadKey, ""),
        (FooterCtaButtonLabelKey, ""),
        (FooterCtaButtonHrefKey, ""),
        (FooterAboutKey, ""),
        (FooterShowProductsKey, "true"),
        (FooterShowPricingKey, "false"),
        (FooterShowAboutKey, "true"),
        (FooterShowCartKey, "true"),
        (FooterShowHelpKey, "true"),
        (FooterShowContactKey, "true"),
        (FooterShowTermsKey, "true"),
        (FooterShowPrivacyKey, "true"),
        (FooterShowConnectKey, "true"),
        (CurrencyEnabledRegionsKey, DefaultCurrencyRegionsCsv),
        (CurrencyDefaultRegionKey, DefaultCurrencyRegion),
    };

    private readonly IDbConnection _connection;
    private readonly ITenantContext _tenantContext;

    private Guid TenantId => TenantScope.TenantId(_tenantContext);

    public StoreSettingsService(IDbConnection connection, ITenantContext tenantContext)
    {
        _connection = connection;
        _tenantContext = tenantContext;
    }

    public async Task<decimal> GetSalesTaxRateAsync()
    {
        var value = await _connection.QueryFirstOrDefaultAsync<string>(
            "SELECT value FROM store_settings WHERE key = @Key AND tenant_id = @TenantId",
            new { Key = SalesTaxRateKey, TenantId });

        if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var rate)
            && rate >= 0m
            && rate <= 1m)
        {
            return rate;
        }

        return DefaultSalesTaxRate;
    }

    public async Task SetSalesTaxRateAsync(decimal rate)
    {
        if (rate < 0m || rate > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(rate), "Tax rate must be between 0 and 1 (e.g. 0.10 for 10%).");
        }

        var formatted = rate.ToString("0.####", CultureInfo.InvariantCulture);
        await UpsertSettingAsync(SalesTaxRateKey, formatted);
    }

    public async Task<decimal> GetShippingStandardUsdAsync() =>
        await GetDecimalSettingAsync(ShippingStandardKey, DefaultShippingStandardUsd);

    public async Task<decimal> GetShippingInternationalUsdAsync() =>
        await GetDecimalSettingAsync(ShippingInternationalKey, DefaultShippingInternationalUsd);

    public async Task SetShippingRatesAsync(decimal standardUsd, decimal internationalUsd)
    {
        if (standardUsd < 0m || internationalUsd < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(standardUsd), "Shipping amounts must be zero or greater.");
        }

        await UpsertSettingAsync(ShippingStandardKey, standardUsd.ToString("0.##", CultureInfo.InvariantCulture));
        await UpsertSettingAsync(
            ShippingInternationalKey,
            internationalUsd.ToString("0.##", CultureInfo.InvariantCulture));
    }

    public async Task<decimal> GetFreeShippingThresholdUsdAsync() =>
        await GetDecimalSettingAsync(FreeShippingThresholdKey, DefaultFreeShippingThresholdUsd);

    public async Task SetFreeShippingThresholdUsdAsync(decimal thresholdUsd)
    {
        if (thresholdUsd < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(thresholdUsd), "Threshold must be zero or greater.");
        }

        await UpsertSettingAsync(
            FreeShippingThresholdKey,
            thresholdUsd.ToString("0.##", CultureInfo.InvariantCulture));
    }

    public async Task<decimal> GetShippingAmountForCountryAsync(string country)
    {
        if (string.IsNullOrWhiteSpace(country))
        {
            throw new ArgumentException("Country is required to calculate shipping.", nameof(country));
        }

        var amount = ShippingCountryRules.IsUnitedStates(country)
            ? await GetShippingStandardUsdAsync()
            : await GetShippingInternationalUsdAsync();
        return Math.Round(amount, 2, MidpointRounding.AwayFromZero);
    }

    private async Task<decimal> GetDecimalSettingAsync(string key, decimal defaultValue)
    {
        var value = await _connection.QueryFirstOrDefaultAsync<string>(
            "SELECT value FROM store_settings WHERE key = @Key AND tenant_id = @TenantId",
            new { Key = key, TenantId });

        if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && parsed >= 0m)
        {
            return parsed;
        }

        return defaultValue;
    }

    public async Task<StorefrontSettingsResponse> GetStorefrontSettingsAsync()
    {
        var rows = (await _connection.QueryAsync<(string Key, string Value)>(
            """
            SELECT key, value FROM store_settings
            WHERE tenant_id = @TenantId
              AND key = ANY(@Keys)
            """,
            new
            {
                TenantId,
                Keys = new[]
                {
                    HomeDiscoveryEnabledKey,
                    HelpComposerEnabledKey,
                    HelpComposerHeadlineKey,
                    HelpComposerPlaceholderKey,
                    HelpComposerCameraKey,
                    HelpComposerMicKey,
                    HelpComposerOnHomeKey,
                    HelpComposerOnHelpKey,
                    HelpComposerOnContactKey,
                    HelpComposerOnChatbotKey,
                    CodEnabledKey,
                    FreeShippingThresholdKey,
                    HomeHeadlineKey,
                    HomeSubheadKey,
                    HomeShowCategoriesKey,
                    HomeShowDealsKey,
                    HomeShowFeaturedKey,
                    HomeShowBundlesKey,
                    HomeShowRecentlyViewedKey,
                    FooterCtaEnabledKey,
                    FooterCtaHeadlineKey,
                    FooterCtaSubheadKey,
                    FooterCtaButtonLabelKey,
                    FooterCtaButtonHrefKey,
                    FooterAboutKey,
                    FooterShowProductsKey,
                    FooterShowPricingKey,
                    FooterShowAboutKey,
                    FooterShowCartKey,
                    FooterShowHelpKey,
                    FooterShowContactKey,
                    FooterShowTermsKey,
                    FooterShowPrivacyKey,
                    FooterShowConnectKey,
                },
            })).ToDictionary(r => r.Key, r => r.Value, StringComparer.OrdinalIgnoreCase);

        var settings = MapStorefront(rows);
        settings.FreeShippingThresholdUsd = await GetFreeShippingThresholdUsdAsync();
        return settings;
    }

    public async Task<StorefrontSettingsResponse> SetStorefrontSettingsAsync(UpdateStorefrontSettingsRequest request)
    {
        var headline = (request.HelpComposerHeadline ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(headline))
        {
            throw new ArgumentException("Help composer headline is required.", nameof(request));
        }
        if (headline.Length > 120)
        {
            headline = headline[..120];
        }

        var placeholder = (request.HelpComposerPlaceholder ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(placeholder))
        {
            throw new ArgumentException("Help composer placeholder is required.", nameof(request));
        }
        if (placeholder.Length > 240)
        {
            placeholder = placeholder[..240];
        }

        await UpsertSettingAsync(HomeDiscoveryEnabledKey, Bool(request.HomeDiscoveryEnabled));
        await UpsertSettingAsync(HelpComposerEnabledKey, Bool(request.HelpComposerEnabled));
        await UpsertSettingAsync(HelpComposerHeadlineKey, headline);
        await UpsertSettingAsync(HelpComposerPlaceholderKey, placeholder);
        await UpsertSettingAsync(HelpComposerCameraKey, Bool(request.HelpComposerCamera));
        await UpsertSettingAsync(HelpComposerMicKey, Bool(request.HelpComposerMic));
        await UpsertSettingAsync(HelpComposerOnHomeKey, Bool(request.HelpComposerOnHome));
        await UpsertSettingAsync(HelpComposerOnHelpKey, Bool(request.HelpComposerOnHelp));
        await UpsertSettingAsync(HelpComposerOnContactKey, Bool(request.HelpComposerOnContact));
        await UpsertSettingAsync(HelpComposerOnChatbotKey, Bool(request.HelpComposerOnChatbot));
        await UpsertSettingAsync(CodEnabledKey, Bool(request.CodEnabled));
        if (request.FreeShippingThresholdUsd.HasValue)
        {
            await SetFreeShippingThresholdUsdAsync(request.FreeShippingThresholdUsd.Value);
        }

        var homeHeadline = (request.HomeHeadline ?? string.Empty).Trim();
        if (homeHeadline.Length > 120) homeHeadline = homeHeadline[..120];
        var homeSubhead = (request.HomeSubhead ?? string.Empty).Trim();
        if (homeSubhead.Length > 240) homeSubhead = homeSubhead[..240];
        await UpsertSettingAsync(HomeHeadlineKey, homeHeadline);
        await UpsertSettingAsync(HomeSubheadKey, homeSubhead);
        await UpsertSettingAsync(HomeShowCategoriesKey, Bool(request.HomeShowCategories));
        await UpsertSettingAsync(HomeShowDealsKey, Bool(request.HomeShowDeals));
        await UpsertSettingAsync(HomeShowFeaturedKey, Bool(request.HomeShowFeatured));
        await UpsertSettingAsync(HomeShowBundlesKey, Bool(request.HomeShowBundles));
        await UpsertSettingAsync(HomeShowRecentlyViewedKey, Bool(request.HomeShowRecentlyViewed));

        var footerCtaHeadline = Clip(request.FooterCtaHeadline, 120);
        var footerCtaSubhead = Clip(request.FooterCtaSubhead, 240);
        var footerCtaButtonLabel = Clip(request.FooterCtaButtonLabel, 80);
        var footerCtaButtonHref = NormalizeInternalHref(request.FooterCtaButtonHref);
        var footerAbout = Clip(request.FooterAbout, 400);

        await UpsertSettingAsync(FooterCtaEnabledKey, Bool(request.FooterCtaEnabled));
        await UpsertSettingAsync(FooterCtaHeadlineKey, footerCtaHeadline);
        await UpsertSettingAsync(FooterCtaSubheadKey, footerCtaSubhead);
        await UpsertSettingAsync(FooterCtaButtonLabelKey, footerCtaButtonLabel);
        await UpsertSettingAsync(FooterCtaButtonHrefKey, footerCtaButtonHref);
        await UpsertSettingAsync(FooterAboutKey, footerAbout);
        await UpsertSettingAsync(FooterShowProductsKey, Bool(request.FooterShowProducts));
        await UpsertSettingAsync(FooterShowPricingKey, Bool(request.FooterShowPricing));
        await UpsertSettingAsync(FooterShowAboutKey, Bool(request.FooterShowAbout));
        await UpsertSettingAsync(FooterShowCartKey, Bool(request.FooterShowCart));
        await UpsertSettingAsync(FooterShowHelpKey, Bool(request.FooterShowHelp));
        await UpsertSettingAsync(FooterShowContactKey, Bool(request.FooterShowContact));
        await UpsertSettingAsync(FooterShowTermsKey, Bool(request.FooterShowTerms));
        await UpsertSettingAsync(FooterShowPrivacyKey, Bool(request.FooterShowPrivacy));
        await UpsertSettingAsync(FooterShowConnectKey, Bool(request.FooterShowConnect));

        return await GetStorefrontSettingsAsync();
    }

    public async Task<MarketplaceShopLinksResponse> GetMarketplaceShopLinksAsync()
    {
        var rows = (await _connection.QueryAsync<(string Key, string Value)>(
            """
            SELECT key, value FROM store_settings
            WHERE tenant_id = @TenantId
              AND key = ANY(@Keys)
            """,
            new
            {
                TenantId,
                Keys = new[] { AmazonShopUrlKey, FlipkartShopUrlKey, ZeptoShopUrlKey, MeeshoShopUrlKey },
            })).ToDictionary(r => r.Key, r => r.Value, StringComparer.OrdinalIgnoreCase);

        return new MarketplaceShopLinksResponse(new[]
        {
            ToShopLink(MarketplaceShopLinks.Amazon, ParseString(rows, AmazonShopUrlKey)),
            ToShopLink(MarketplaceShopLinks.Flipkart, ParseString(rows, FlipkartShopUrlKey)),
            ToShopLink(MarketplaceShopLinks.Zepto, ParseString(rows, ZeptoShopUrlKey)),
            ToShopLink(MarketplaceShopLinks.Meesho, ParseString(rows, MeeshoShopUrlKey)),
        });
    }

    public async Task<MarketplaceShopLinksResponse> SetMarketplaceShopLinksAsync(UpdateMarketplaceShopLinksRequest request)
    {
        await UpsertMarketplaceUrlAsync(AmazonShopUrlKey, MarketplaceShopLinks.Amazon, request.AmazonUrl);
        await UpsertMarketplaceUrlAsync(FlipkartShopUrlKey, MarketplaceShopLinks.Flipkart, request.FlipkartUrl);
        await UpsertMarketplaceUrlAsync(ZeptoShopUrlKey, MarketplaceShopLinks.Zepto, request.ZeptoUrl);
        await UpsertMarketplaceUrlAsync(MeeshoShopUrlKey, MarketplaceShopLinks.Meesho, request.MeeshoUrl);
        return await GetMarketplaceShopLinksAsync();
    }

    public async Task<CurrencySettingsResponse> GetCurrencySettingsAsync()
    {
        var enabledRaw = await _connection.QueryFirstOrDefaultAsync<string>(
            "SELECT value FROM store_settings WHERE key = @Key AND tenant_id = @TenantId",
            new { Key = CurrencyEnabledRegionsKey, TenantId });
        var defaultRaw = await _connection.QueryFirstOrDefaultAsync<string>(
            "SELECT value FROM store_settings WHERE key = @Key AND tenant_id = @TenantId",
            new { Key = CurrencyDefaultRegionKey, TenantId });

        var enabled = ParseCurrencyRegions(enabledRaw);
        var defaultRegion = NormalizeCurrencyRegion(defaultRaw) ?? DefaultCurrencyRegion;
        if (!enabled.Contains(defaultRegion, StringComparer.OrdinalIgnoreCase))
        {
            enabled.Insert(0, defaultRegion);
        }

        return new CurrencySettingsResponse
        {
            EnabledRegions = enabled,
            DefaultRegion = defaultRegion,
            AvailableRegions = AllowedCurrencyRegions.ToList(),
        };
    }

    public async Task<CurrencySettingsResponse> SetCurrencySettingsAsync(UpdateCurrencySettingsRequest request)
    {
        var enabled = (request.EnabledRegions ?? new List<string>())
            .Select(NormalizeCurrencyRegion)
            .Where(r => r != null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (enabled.Count == 0)
        {
            throw new ArgumentException("Select at least one currency region.");
        }

        var defaultRegion = NormalizeCurrencyRegion(request.DefaultRegion) ?? enabled[0];
        if (!enabled.Contains(defaultRegion, StringComparer.OrdinalIgnoreCase))
        {
            enabled.Insert(0, defaultRegion);
        }

        await UpsertSettingAsync(CurrencyEnabledRegionsKey, string.Join(",", enabled));
        await UpsertSettingAsync(CurrencyDefaultRegionKey, defaultRegion);
        return await GetCurrencySettingsAsync();
    }

    public async Task SeedStorefrontDefaultsAsync(Guid tenantId)
    {
        foreach (var (key, value) in SeedStorefrontPairs)
        {
            await UpsertSettingForTenantAsync(tenantId, key, value);
        }
    }

    private static List<string> ParseCurrencyRegions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new List<string> { DefaultCurrencyRegion };
        }

        var parsed = raw
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(NormalizeCurrencyRegion)
            .Where(r => r != null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Missing / invalid → lock to default until admin enables more
        return parsed.Count > 0 ? parsed : new List<string> { DefaultCurrencyRegion };
    }

    private static string? NormalizeCurrencyRegion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim().ToUpperInvariant();
        return AllowedCurrencyRegions.Contains(trimmed, StringComparer.OrdinalIgnoreCase)
            ? trimmed
            : null;
    }

    /// <summary>Map DB rows only — missing keys are false / empty (never invent enabled features).</summary>
    private static StorefrontSettingsResponse MapStorefront(IReadOnlyDictionary<string, string> rows) =>
        new()
        {
            HomeDiscoveryEnabled = ParseBool(rows, HomeDiscoveryEnabledKey),
            HelpComposerEnabled = ParseBool(rows, HelpComposerEnabledKey),
            HelpComposerHeadline = ParseString(rows, HelpComposerHeadlineKey),
            HelpComposerPlaceholder = ParseString(rows, HelpComposerPlaceholderKey),
            HelpComposerCamera = ParseBool(rows, HelpComposerCameraKey),
            HelpComposerMic = ParseBool(rows, HelpComposerMicKey),
            HelpComposerOnHome = ParseBool(rows, HelpComposerOnHomeKey),
            HelpComposerOnHelp = ParseBool(rows, HelpComposerOnHelpKey),
            HelpComposerOnContact = ParseBool(rows, HelpComposerOnContactKey),
            HelpComposerOnChatbot = ParseBool(rows, HelpComposerOnChatbotKey),
            CodEnabled = ParseBool(rows, CodEnabledKey),
            HomeHeadline = ParseString(rows, HomeHeadlineKey),
            HomeSubhead = ParseString(rows, HomeSubheadKey),
            // Section toggles default ON when unset so existing stores keep current home layout.
            HomeShowCategories = ParseBoolDefaultTrue(rows, HomeShowCategoriesKey),
            HomeShowDeals = ParseBoolDefaultTrue(rows, HomeShowDealsKey),
            HomeShowFeatured = ParseBoolDefaultTrue(rows, HomeShowFeaturedKey),
            HomeShowBundles = ParseBoolDefaultTrue(rows, HomeShowBundlesKey),
            HomeShowRecentlyViewed = ParseBoolDefaultTrue(rows, HomeShowRecentlyViewedKey),
            FooterCtaEnabled = ParseBoolDefaultTrue(rows, FooterCtaEnabledKey),
            FooterCtaHeadline = ParseString(rows, FooterCtaHeadlineKey),
            FooterCtaSubhead = ParseString(rows, FooterCtaSubheadKey),
            FooterCtaButtonLabel = ParseString(rows, FooterCtaButtonLabelKey),
            FooterCtaButtonHref = ParseString(rows, FooterCtaButtonHrefKey),
            FooterAbout = ParseString(rows, FooterAboutKey),
            FooterShowProducts = ParseBoolDefaultTrue(rows, FooterShowProductsKey),
            // Platform pricing is marketed off-storefront; default off for existing + new tenants.
            FooterShowPricing = ParseBool(rows, FooterShowPricingKey),
            FooterShowAbout = ParseBoolDefaultTrue(rows, FooterShowAboutKey),
            FooterShowCart = ParseBoolDefaultTrue(rows, FooterShowCartKey),
            FooterShowHelp = ParseBoolDefaultTrue(rows, FooterShowHelpKey),
            FooterShowContact = ParseBoolDefaultTrue(rows, FooterShowContactKey),
            FooterShowTerms = ParseBoolDefaultTrue(rows, FooterShowTermsKey),
            FooterShowPrivacy = ParseBoolDefaultTrue(rows, FooterShowPrivacyKey),
            FooterShowConnect = ParseBoolDefaultTrue(rows, FooterShowConnectKey),
        };

    private static string Clip(string? value, int max)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    /// <summary>Allow only relative storefront paths (no protocol / open redirects).</summary>
    private static string NormalizeInternalHref(string? value)
    {
        var href = (value ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(href)) return string.Empty;
        if (href.StartsWith('/') && !href.StartsWith("//", StringComparison.Ordinal)
            && !href.Contains('\\') && !href.Contains("://", StringComparison.Ordinal))
        {
            return href.Length > 200 ? href[..200] : href;
        }

        throw new ArgumentException("CTA button link must be a relative path starting with /.");
    }

    private static bool ParseBoolDefaultTrue(IReadOnlyDictionary<string, string> rows, string key)
    {
        if (!rows.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        return ParseBool(rows, key);
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static bool ParseBool(IReadOnlyDictionary<string, string> rows, string key)
    {
        if (!rows.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (bool.TryParse(raw, out var parsed))
        {
            return parsed;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "1" or "yes" or "on" => true,
            _ => false,
        };
    }

    private async Task UpsertMarketplaceUrlAsync(string key, MarketplaceShopDefault marketplace, string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            await UpsertSettingAsync(key, string.Empty);
            return;
        }

        if (!MarketplaceShopLinks.TryNormalize(marketplace, value, out var href))
        {
            throw new ArgumentException($"{marketplace.Label} shop URL must be an https link on {marketplace.Label}.");
        }

        await UpsertSettingAsync(key, href);
    }

    private static MarketplaceShopLink ToShopLink(MarketplaceShopDefault marketplace, string stored) =>
        new(
            marketplace.Id,
            marketplace.Label,
            MarketplaceShopLinks.Resolve(marketplace, stored),
            MarketplaceShopLinks.TryNormalize(marketplace, stored, out _));

    private static string ParseString(IReadOnlyDictionary<string, string> rows, string key)
    {
        if (!rows.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        return raw.Trim();
    }

    /// <summary>Upsert by composite PK (tenant_id, key).</summary>
    private async Task UpsertSettingAsync(string key, string value) =>
        await UpsertSettingForTenantAsync(TenantId, key, value);

    private async Task UpsertSettingForTenantAsync(Guid tenantId, string key, string value)
    {
        await _connection.ExecuteAsync(
            """
            INSERT INTO store_settings (key, value, tenant_id, updated_at)
            VALUES (@Key, @Value, @TenantId, NOW())
            ON CONFLICT (tenant_id, key) DO UPDATE
            SET value = EXCLUDED.value, updated_at = NOW()
            """,
            new { Key = key, Value = value, TenantId = tenantId });
    }
}