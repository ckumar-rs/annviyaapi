using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Models;
using ECommerce.Services;
using ECommerce.Services.PaymentGateway;
using ECommerce.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/store-settings")]
public class StoreSettingsController : ControllerBase
{
    private readonly IStoreSettingsService _storeSettings;
    private readonly IPaymentGatewayFactory _gatewayFactory;
    private readonly ITenantContext _tenantContext;
    private readonly ITenantMembershipService _memberships;
    private readonly ISocialAuthConfigService _socialAuth;

    public StoreSettingsController(
        IStoreSettingsService storeSettings,
        IPaymentGatewayFactory gatewayFactory,
        ITenantContext tenantContext,
        ITenantMembershipService memberships,
        ISocialAuthConfigService socialAuth)
    {
        _storeSettings = storeSettings;
        _gatewayFactory = gatewayFactory;
        _tenantContext = tenantContext;
        _memberships = memberships;
        _socialAuth = socialAuth;
    }

    /// <summary>Public storefront layout + payment method availability.</summary>
    [HttpGet("storefront")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(StorefrontSettingsResponse), 200)]
    public async Task<IActionResult> GetStorefront()
    {
        var settings = await _storeSettings.GetStorefrontSettingsAsync();
        await EnrichPaymentMethodsAsync(settings);
        return Ok(settings);
    }

    [HttpPut("storefront")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(StorefrontSettingsResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> UpdateStorefront([FromBody] UpdateStorefrontSettingsRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (request is null)
        {
            return BadRequest(new { message = "Request body is required." });
        }

        if (request.HelpComposerHeadline is { Length: > 120 })
        {
            return BadRequest(new { message = "Headline must be 120 characters or fewer." });
        }

        if (request.HelpComposerPlaceholder is { Length: > 240 })
        {
            return BadRequest(new { message = "Placeholder must be 240 characters or fewer." });
        }

        try
        {
            var settings = await _storeSettings.SetStorefrontSettingsAsync(request);
            await EnrichPaymentMethodsAsync(settings);
            return Ok(settings);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>Public Amazon, Flipkart, Zepto, and Meesho shop links.</summary>
    [HttpGet("marketplaces")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(MarketplaceShopLinksResponse), 200)]
    public async Task<IActionResult> GetMarketplaces()
    {
        return Ok(await _storeSettings.GetMarketplaceShopLinksAsync());
    }

    [HttpPut("marketplaces")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(MarketplaceShopLinksResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> UpdateMarketplaces([FromBody] UpdateMarketplaceShopLinksRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (request is null)
        {
            return BadRequest(new { message = "Request body is required." });
        }

        try
        {
            return Ok(await _storeSettings.SetMarketplaceShopLinksAsync(request));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>Public Google/Apple button availability + client IDs (no secrets).</summary>
    [HttpGet("auth-providers")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(PublicAuthProvidersResponse), 200)]
    public async Task<IActionResult> GetAuthProviders()
    {
        var tenantId = TenantScope.TenantId(_tenantContext);
        return Ok(await _socialAuth.GetPublicProvidersAsync(tenantId));
    }

    [HttpGet("social-auth")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(StoreSocialAuthSettingsResponse), 200)]
    public async Task<IActionResult> GetSocialAuthSettings()
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        var tenantId = TenantScope.TenantId(_tenantContext);
        return Ok(await _socialAuth.GetStoreSettingsAsync(tenantId));
    }

    [HttpPut("social-auth")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(StoreSocialAuthSettingsResponse), 200)]
    public async Task<IActionResult> UpdateSocialAuthSettings([FromBody] UpdateStoreSocialAuthSettingsRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
        {
            return Unauthorized();
        }

        var tenantId = TenantScope.TenantId(_tenantContext);
        var (ok, settings, error) = await _socialAuth.UpdateStoreEnableFlagsAsync(tenantId, request, actorId);
        if (!ok) return BadRequest(new { message = error });
        return Ok(settings);
    }

    [HttpPut("social-auth/config")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(SocialAuthConfigResponse), 200)]
    public async Task<IActionResult> UpsertTenantSocialAuth([FromBody] UpsertSocialAuthConfigRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
        {
            return Unauthorized();
        }

        request.Scope = "tenant";
        request.TenantId = TenantScope.TenantId(_tenantContext);
        var (ok, config, error) = await _socialAuth.UpsertAsync(request, actorId, isPlatformAdmin: false);
        if (!ok) return BadRequest(new { message = error });
        return Ok(config);
    }

    [HttpDelete("social-auth/config/{id:guid}")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> DeleteTenantSocialAuth(Guid id)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
        {
            return Unauthorized();
        }

        var (ok, error) = await _socialAuth.DeleteAsync(id, actorId, isPlatformAdmin: false);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }

    /// <summary>Public currency regions for the storefront switcher.</summary>
    [HttpGet("currency")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(CurrencySettingsResponse), 200)]
    public async Task<IActionResult> GetCurrency()
    {
        return Ok(await _storeSettings.GetCurrencySettingsAsync());
    }

    [HttpPut("currency")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(CurrencySettingsResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> UpdateCurrency([FromBody] UpdateCurrencySettingsRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        try
        {
            return Ok(await _storeSettings.SetCurrencySettingsAsync(request));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>Public sales tax rate for storefront estimates.</summary>
    [HttpGet("sales-tax")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(SalesTaxSettingsResponse), 200)]
    public async Task<IActionResult> GetSalesTax()
    {
        var rate = await _storeSettings.GetSalesTaxRateAsync();
        return Ok(ToResponse(rate));
    }

    [HttpPut("sales-tax")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(SalesTaxSettingsResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> UpdateSalesTax([FromBody] UpdateSalesTaxRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (request.SalesTaxPercent is < 0 or > 100)
        {
            return BadRequest(new { message = "Sales tax percent must be between 0 and 100." });
        }

        var rate = request.SalesTaxPercent / 100m;
        await _storeSettings.SetSalesTaxRateAsync(rate);
        return Ok(ToResponse(rate));
    }

    /// <summary>Public flat shipping rates (USD).</summary>
    [HttpGet("shipping")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ShippingSettingsResponse), 200)]
    public async Task<IActionResult> GetShipping()
    {
        var standard = await _storeSettings.GetShippingStandardUsdAsync();
        var international = await _storeSettings.GetShippingInternationalUsdAsync();
        var freeAt = await _storeSettings.GetFreeShippingThresholdUsdAsync();
        return Ok(new ShippingSettingsResponse(standard, international, freeAt));
    }

    [HttpGet("free-shipping-threshold")]
    [AllowAnonymous]
    public async Task<IActionResult> GetFreeShippingThreshold()
    {
        var threshold = await _storeSettings.GetFreeShippingThresholdUsdAsync();
        return Ok(new { freeShippingThresholdUsd = threshold });
    }

    [HttpPut("free-shipping-threshold")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> UpdateFreeShippingThreshold([FromBody] UpdateFreeShippingThresholdRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (request.FreeShippingThresholdUsd is < 0 or > 100000)
        {
            return BadRequest(new { message = "Threshold must be between 0 and 100000." });
        }

        await _storeSettings.SetFreeShippingThresholdUsdAsync(request.FreeShippingThresholdUsd);
        return Ok(new { freeShippingThresholdUsd = request.FreeShippingThresholdUsd });
    }

    [HttpPut("shipping")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(ShippingSettingsResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> UpdateShipping([FromBody] UpdateShippingRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (request.StandardUsd is < 0 or > 10000 || request.InternationalUsd is < 0 or > 10000)
        {
            return BadRequest(new { message = "Shipping amounts must be between 0 and 10000." });
        }

        await _storeSettings.SetShippingRatesAsync(request.StandardUsd, request.InternationalUsd);
        var freeAt = await _storeSettings.GetFreeShippingThresholdUsdAsync();
        return Ok(new ShippingSettingsResponse(request.StandardUsd, request.InternationalUsd, freeAt));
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

    private async Task EnrichPaymentMethodsAsync(StorefrontSettingsResponse settings)
    {
        var tenantId = TenantScope.TenantId(_tenantContext);
        var resolved = await _gatewayFactory.ResolveAsync(tenantId);
        var instruments = new List<string>();

        if (resolved is null)
        {
            settings.CardEnabled = false;
            settings.ActivePaymentProvider = null;
            settings.PaymentProviderDisplayName = null;
            settings.OnlineCheckoutLabel = null;
            settings.OnlineCheckoutDescription = null;
        }
        else
        {
            var providerId = resolved.Value.Gateway.ProviderId.Trim().ToLowerInvariant();
            settings.CardEnabled = true;
            settings.ActivePaymentProvider = providerId;

            if (providerId == "razorpay")
            {
                settings.PaymentProviderDisplayName = "Razorpay";
                settings.OnlineCheckoutLabel = "UPI / Cards / Wallets";
                settings.OnlineCheckoutDescription = "Pay with UPI, debit/credit card, netbanking, or wallets via Razorpay";
                instruments.AddRange(new[] { "UPI", "Cards", "Netbanking", "Wallets" });
            }
            else
            {
                // stripe (and any future card-first gateways)
                settings.PaymentProviderDisplayName = "Stripe";
                settings.OnlineCheckoutLabel = "Credit / Debit Card";
                settings.OnlineCheckoutDescription = "Pay securely with card or digital wallets via Stripe";
                instruments.AddRange(new[] { "Visa", "Mastercard", "American Express", "Apple Pay", "Google Pay" });
            }
        }

        if (settings.CodEnabled)
        {
            instruments.Add("Cash on Delivery");
        }

        settings.AcceptedPaymentInstruments = instruments;
    }

    private static SalesTaxSettingsResponse ToResponse(decimal rate) =>
        new(rate, Math.Round(rate * 100m, 4, MidpointRounding.AwayFromZero));
}

public record SalesTaxSettingsResponse(decimal SalesTaxRate, decimal SalesTaxPercent);

public record UpdateSalesTaxRequest(decimal SalesTaxPercent);

public record ShippingSettingsResponse(
    decimal StandardUsd,
    decimal InternationalUsd,
    decimal FreeShippingThresholdUsd = 75m);

public record UpdateShippingRequest(decimal StandardUsd, decimal InternationalUsd);

public record UpdateFreeShippingThresholdRequest(decimal FreeShippingThresholdUsd);
