using System.Data;
using Dapper;
using ECommerce.DTOs;

namespace ECommerce.Services;

public class StorefrontConfigService : IStorefrontConfigService
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
    private readonly IDbConnection _db;
    private readonly ITenantContext _tenantContext;
    private readonly IRedisService _redis;
    private readonly IEntitlementService _entitlements;
    private readonly IPlatformSettingsService _platformSettings;

    public StorefrontConfigService(
        IDbConnection db,
        ITenantContext tenantContext,
        IRedisService redis,
        IEntitlementService entitlements,
        IPlatformSettingsService platformSettings)
    {
        _db = db;
        _tenantContext = tenantContext;
        _redis = redis;
        _entitlements = entitlements;
        _platformSettings = platformSettings;
    }

    public async Task<StorefrontConfigResponse> GetResolvedConfigAsync()
    {
        var tenantId = TenantScope.TenantId(_tenantContext);
        var storeId = TenantScope.StoreId(_tenantContext);
        var cacheKey = $"{TenantScope.CachePrefix(_tenantContext)}:storefront-config:{storeId:N}";

        var branding = await _redis.GetOrSetAsync(
            cacheKey,
            async () =>
            {
                var row = await _db.QueryFirstOrDefaultAsync<StorefrontConfigResponse>(@"
                    SELECT t.id AS TenantId, s.id AS StoreId, s.name AS StoreName,
                           s.logo_url AS LogoUrl, s.primary_color AS PrimaryColor,
                           s.secondary_color AS SecondaryColor,
                           COALESCE(s.theme_id, 'default') AS ThemeId
                    FROM stores s
                    INNER JOIN tenants t ON t.id = s.tenant_id
                    WHERE s.id = @StoreId AND t.id = @TenantId
                      AND t.status = 'Active'
                      AND s.status IN ('Published', 'Active', 'Draft')
                    LIMIT 1",
                    new { StoreId = storeId, TenantId = tenantId });

                if (row == null)
                {
                    return new StorefrontConfigResponse
                    {
                        TenantId = tenantId,
                        StoreId = storeId,
                        StoreName = "",
                        ThemeId = "default"
                    };
                }

                // Cache store branding only — platform banner/maintenance applied fresh below.
                return new StorefrontConfigResponse
                {
                    TenantId = row.TenantId,
                    StoreId = row.StoreId,
                    StoreName = row.StoreName,
                    LogoUrl = row.LogoUrl,
                    PrimaryColor = row.PrimaryColor,
                    SecondaryColor = row.SecondaryColor,
                    ThemeId = row.ThemeId,
                    WhiteLabel = row.WhiteLabel,
                    GiftCardsEnabled = row.GiftCardsEnabled
                };
            },
            CacheTtl);

        branding.Hostname = _tenantContext.Hostname;
        await ApplyEntitlementFlagsAsync(branding);
        await ApplyPlatformFlagsAsync(branding);
        return branding;
    }

    private async Task ApplyEntitlementFlagsAsync(StorefrontConfigResponse cfg)
    {
        cfg.WhiteLabel = await _entitlements.HasAsync(cfg.TenantId, "white_label");
        cfg.GiftCardsEnabled = await _entitlements.HasAsync(cfg.TenantId, "gift_cards");
    }

    private async Task ApplyPlatformFlagsAsync(StorefrontConfigResponse cfg)
    {
        cfg.MaintenanceMode = await _platformSettings.GetBoolAsync(
            PlatformSettingsService.MaintenanceMode, defaultValue: false);
        var banner = await _platformSettings.GetAsync(PlatformSettingsService.PlatformBanner);
        cfg.PlatformBanner = string.IsNullOrWhiteSpace(banner) ? null : banner.Trim();
    }

    public async Task<(bool Ok, string? Error)> UpdateStoreNameAsync(string storeName)
    {
        var tenantId = TenantScope.TenantId(_tenantContext);
        var storeId = TenantScope.StoreId(_tenantContext);
        var name = storeName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return (false, "Store name is required.");
        }

        if (name.Length > 200)
        {
            return (false, "Store name must be 200 characters or fewer.");
        }

        var updated = await _db.ExecuteAsync(
            @"UPDATE stores SET name = @Name, updated_at = CURRENT_TIMESTAMP
              WHERE id = @StoreId AND tenant_id = @TenantId",
            new { Name = name, StoreId = storeId, TenantId = tenantId });

        if (updated == 0)
        {
            return (false, "Store not found for this tenant.");
        }

        await InvalidateAsync(_redis, tenantId, storeId);
        return (true, null);
    }

    public static async Task InvalidateAsync(IRedisService redis, Guid tenantId, Guid storeId)
    {
        var key = $"tenant:{tenantId:N}:storefront-config:{storeId:N}";
        await redis.DeleteAsync(key);
    }
}
