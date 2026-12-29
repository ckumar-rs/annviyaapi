using ECommerce.DTOs;

namespace ECommerce.Services;

public interface IStoreSettingsService
{
    /// <summary>Sales tax rate as a decimal (e.g. 0.10 = 10%).</summary>
    Task<decimal> GetSalesTaxRateAsync();

    Task SetSalesTaxRateAsync(decimal rate);

    Task<decimal> GetShippingStandardUsdAsync();

    Task<decimal> GetShippingInternationalUsdAsync();

    Task SetShippingRatesAsync(decimal standardUsd, decimal internationalUsd);

    Task<decimal> GetFreeShippingThresholdUsdAsync();

    Task SetFreeShippingThresholdUsdAsync(decimal thresholdUsd);

    Task<CurrencySettingsResponse> GetCurrencySettingsAsync();

    Task<CurrencySettingsResponse> SetCurrencySettingsAsync(UpdateCurrencySettingsRequest request);

    /// <summary>Flat shipping from country; requires non-empty country.</summary>
    Task<decimal> GetShippingAmountForCountryAsync(string country);

    Task<StorefrontSettingsResponse> GetStorefrontSettingsAsync();

    Task<StorefrontSettingsResponse> SetStorefrontSettingsAsync(UpdateStorefrontSettingsRequest request);

    Task<MarketplaceShopLinksResponse> GetMarketplaceShopLinksAsync();

    Task<MarketplaceShopLinksResponse> SetMarketplaceShopLinksAsync(UpdateMarketplaceShopLinksRequest request);

    /// <summary>Seed discovery/help-composer defaults for a newly provisioned tenant.</summary>
    Task SeedStorefrontDefaultsAsync(Guid tenantId);
}
