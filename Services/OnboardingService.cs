using System.Data;
using System.Text.RegularExpressions;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Utils;

namespace ECommerce.Services;

public class OnboardingService : IOnboardingService
{
    private static readonly Regex SlugRegex = new("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.Compiled);
    private static readonly HashSet<string> ReservedSlugs = new(StringComparer.OrdinalIgnoreCase)
    {
        "www", "api", "admin", "app", "storepilot", "default", "mail", "ftp", "localhost"
    };

    private readonly IDbConnection _db;
    private readonly IConfiguration _config;
    private readonly IRedisService _redis;
    private readonly IThemeService _themes;
    private readonly IEntitlementService _entitlements;
    private readonly IStoreSettingsService _storeSettings;

    public OnboardingService(
        IDbConnection db,
        IConfiguration config,
        IRedisService redis,
        IThemeService themes,
        IEntitlementService entitlements,
        IStoreSettingsService storeSettings)
    {
        _db = db;
        _config = config;
        _redis = redis;
        _themes = themes;
        _entitlements = entitlements;
        _storeSettings = storeSettings;
    }

    public Task<IReadOnlyList<ThemeOptionResponse>> ListThemesAsync() =>
        _themes.ListAsync(activeOnly: true);

    public async Task<OnboardingProgressResponse> GetProgressAsync(Guid userId)
    {
        var membership = await GetMembershipAsync(userId);
        if (membership == null)
        {
            return new OnboardingProgressResponse { Step = "AccountCreated", CanPublish = false };
        }

        return await BuildProgressAsync(membership.TenantId, membership.StoreId);
    }

    public async Task<(bool Success, OnboardingProgressResponse? Progress, string? Error)> StartAsync(
        Guid userId, OnboardingStartRequest request)
    {
        var slug = NormalizeSlug(request.StoreSlug);
        if (!IsValidSlug(slug))
        {
            return (false, null, "Store slug must be lowercase letters, numbers, and hyphens (3–40 chars).");
        }

        if (ReservedSlugs.Contains(slug))
        {
            return (false, null, "That store slug is reserved.");
        }

        var existing = await GetMembershipAsync(userId);
        if (existing != null)
        {
            return (false, null, "You already have a store. Resume onboarding from progress.");
        }

        var shopperOrders = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM orders WHERE user_id = @UserId",
            new { UserId = userId });
        if (shopperOrders > 0)
        {
            return (false, null, "This account is a shopper account. Create a store with a merchant signup.");
        }

        var taken = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM stores WHERE lower(slug) = @Slug", new { slug });
        if (taken > 0)
        {
            return (false, null, "That store slug is already taken.");
        }

        var tenantId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var domainId = Guid.NewGuid();
        var membershipId = Guid.NewGuid();
        var baseDomain = (_config["Platform:BaseDomain"] ?? "localhost").Trim().ToLowerInvariant();
        var hostname = baseDomain is "localhost" or "127.0.0.1"
            ? $"{slug}.localhost"
            : $"{slug}.{baseDomain}";

        var theme = ThemeService.BuiltInThemes[0];

        // Host GUC is still the storefront tenant; new-tenant rows need RLS bypass until tenant_id is switched.
        await _db.ExecuteAsync("SELECT set_config('app.bypass_rls', 'on', false);");
        try
        {
            await _db.ExecuteAsync(@"
                INSERT INTO tenants (id, name, slug, status, created_at)
                VALUES (@TenantId, @BusinessName, @Slug, 'Provisioning', CURRENT_TIMESTAMP);

                INSERT INTO stores (id, tenant_id, name, slug, status, theme_id, primary_color, secondary_color, created_at)
                VALUES (@StoreId, @TenantId, @StoreName, @Slug, 'Draft', @ThemeId, @PrimaryColor, @SecondaryColor, CURRENT_TIMESTAMP);

                INSERT INTO tenant_memberships (id, tenant_id, user_id, role, status, created_at)
                VALUES (@MembershipId, @TenantId, @UserId, 'Owner', 'Active', CURRENT_TIMESTAMP);

                INSERT INTO store_domains (id, store_id, tenant_id, hostname, domain_type, verification_status, is_primary, status, tls_status, verified_at, created_at)
                VALUES (@DomainId, @StoreId, @TenantId, @Hostname, 'PlatformSubdomain', 'Verified', TRUE, 'Active', 'NotRequired', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);

                INSERT INTO onboarding_progress (tenant_id, step, updated_at)
                VALUES (@TenantId, 'StoreCreated', CURRENT_TIMESTAMP)
                ON CONFLICT (tenant_id) DO UPDATE SET step = EXCLUDED.step, updated_at = CURRENT_TIMESTAMP;

                UPDATE tenants SET status = 'Active', updated_at = CURRENT_TIMESTAMP WHERE id = @TenantId;

                INSERT INTO tenant_subscriptions (tenant_id, plan_id, status, billing_interval, current_period_start, current_period_end, created_at)
                VALUES (@TenantId, 'starter', 'PendingPlan', 'monthly', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP + INTERVAL '30 days', CURRENT_TIMESTAMP)
                ON CONFLICT (tenant_id) DO NOTHING;
                ",
                new
                {
                    TenantId = tenantId,
                    StoreId = storeId,
                    MembershipId = membershipId,
                    DomainId = domainId,
                    UserId = userId,
                    BusinessName = request.BusinessName.Trim(),
                    StoreName = request.StoreName.Trim(),
                    Slug = slug,
                    Hostname = hostname,
                    ThemeId = theme.Id,
                    PrimaryColor = theme.PrimaryColor,
                    SecondaryColor = theme.SecondaryColor
                });

            await _db.ExecuteAsync(
                @"SELECT set_config('app.tenant_id', @TenantId, false),
                         set_config('app.store_id', @StoreId, false),
                         set_config('app.bypass_rls', 'off', false);",
                new { TenantId = tenantId.ToString(), StoreId = storeId.ToString() });

            await _storeSettings.SeedStorefrontDefaultsAsync(tenantId);
        }
        catch
        {
            await _db.ExecuteAsync("SELECT set_config('app.bypass_rls', 'off', false);");
            throw;
        }

        var progress = await BuildProgressAsync(tenantId, storeId);
        return (true, progress, null);
    }

    public async Task<(bool Success, OnboardingProgressResponse? Progress, string? Error)> UpdateBusinessAsync(
        Guid userId, OnboardingBusinessRequest request)
    {
        var membership = await RequireOwnerAsync(userId);
        if (membership == null)
        {
            return (false, null, "No store found. Start onboarding first.");
        }

        if (!await IsSubscriptionActiveAsync(membership.TenantId))
        {
            return (false, null, "Select and activate a plan before configuring your store.");
        }

        await _db.ExecuteAsync(@"
            UPDATE tenants SET name = @Name, updated_at = CURRENT_TIMESTAMP WHERE id = @TenantId;
            INSERT INTO onboarding_progress (tenant_id, step, updated_at)
            VALUES (@TenantId, 'BusinessCompleted', CURRENT_TIMESTAMP)
            ON CONFLICT (tenant_id) DO UPDATE SET
                step = CASE
                    WHEN onboarding_progress.step IN ('Published', 'ReadyToPublish', 'BrandingConfigured', 'BusinessCompleted')
                        THEN onboarding_progress.step
                    ELSE 'BusinessCompleted'
                END,
                updated_at = CURRENT_TIMESTAMP;
            ",
            new { TenantId = membership.TenantId, Name = request.BusinessName.Trim() });

        if (!string.IsNullOrWhiteSpace(request.BusinessType))
        {
            await _db.ExecuteAsync(@"
                INSERT INTO store_settings (key, value, tenant_id, updated_at)
                VALUES ('business_type', @Value, @TenantId, CURRENT_TIMESTAMP)
                ON CONFLICT (tenant_id, key) DO UPDATE
                SET value = EXCLUDED.value, updated_at = CURRENT_TIMESTAMP",
                new { Value = request.BusinessType.Trim(), membership.TenantId });
        }

        return (true, await BuildProgressAsync(membership.TenantId, membership.StoreId), null);
    }

    public async Task<(bool Success, OnboardingProgressResponse? Progress, string? Error)> UpdateBrandingAsync(
        Guid userId, OnboardingBrandingRequest request)
    {
        var membership = await RequireOwnerAsync(userId);
        if (membership == null)
        {
            return (false, null, "No store found. Start onboarding first.");
        }

        if (!await IsSubscriptionActiveAsync(membership.TenantId))
        {
            return (false, null, "Select and activate a plan before configuring branding.");
        }

        if (!IsSafeColor(request.PrimaryColor) || !IsSafeColor(request.SecondaryColor))
        {
            return (false, null, "Colors must be hex values like #DC2626.");
        }

        var themes = (await _themes.ListAsync(activeOnly: true)).OrderBy(t => t.Name).ToList();
        var themeId = string.IsNullOrWhiteSpace(request.ThemeId) ? "default" : request.ThemeId.Trim();
        var theme = themes.FirstOrDefault(t => t.Id == themeId);
        if (theme == null)
        {
            return (false, null, "Unknown or inactive theme.");
        }

        var maxThemes = await _entitlements.GetLimitAsync(membership.TenantId, "max_themes");
        if (maxThemes.HasValue)
        {
            var allowed = themes.Take(maxThemes.Value).Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!allowed.Contains(themeId))
            {
                return (false, null,
                    $"Your plan allows {maxThemes.Value} theme(s). Upgrade in Billing to unlock more themes.");
            }
        }

        var primary = string.IsNullOrWhiteSpace(request.PrimaryColor) ? theme.PrimaryColor : request.PrimaryColor!.Trim();
        var secondary = string.IsNullOrWhiteSpace(request.SecondaryColor) ? theme.SecondaryColor : request.SecondaryColor!.Trim();

        await _db.ExecuteAsync(@"
            UPDATE stores SET
                logo_url = @LogoUrl,
                primary_color = @PrimaryColor,
                secondary_color = @SecondaryColor,
                theme_id = @ThemeId,
                updated_at = CURRENT_TIMESTAMP
            WHERE id = @StoreId;

            INSERT INTO onboarding_progress (tenant_id, step, updated_at)
            VALUES (@TenantId, 'BrandingConfigured', CURRENT_TIMESTAMP)
            ON CONFLICT (tenant_id) DO UPDATE SET
                step = CASE WHEN onboarding_progress.step = 'Published' THEN 'Published' ELSE 'BrandingConfigured' END,
                updated_at = CURRENT_TIMESTAMP;
            ",
            new
            {
                membership.StoreId,
                membership.TenantId,
                LogoUrl = string.IsNullOrWhiteSpace(request.LogoUrl) ? null : request.LogoUrl.Trim(),
                PrimaryColor = primary,
                SecondaryColor = secondary,
                ThemeId = themeId
            });

        await StorefrontConfigService.InvalidateAsync(_redis, membership.TenantId, membership.StoreId);
        return (true, await BuildProgressAsync(membership.TenantId, membership.StoreId), null);
    }

    public async Task<(bool Success, OnboardingProgressResponse? Progress, string? Error)> PublishAsync(Guid userId)
    {
        var membership = await RequireOwnerAsync(userId);
        if (membership == null)
        {
            return (false, null, "No store found. Start onboarding first.");
        }

        var progress = await BuildProgressAsync(membership.TenantId, membership.StoreId);
        if (!progress.SubscriptionActive)
        {
            return (false, null, "Activate a subscription plan before publishing.");
        }

        if (!progress.CanPublish && progress.Step != "ReadyToPublish" && progress.Step != "BrandingConfigured"
            && progress.Step != "BusinessCompleted" && progress.Step != "PlanSelected")
        {
            return (false, null, "Complete store setup before publishing.");
        }

        if (string.IsNullOrWhiteSpace(progress.StoreName) || string.IsNullOrWhiteSpace(progress.StoreSlug))
        {
            return (false, null, "Store name and slug are required before publishing.");
        }

        await _db.ExecuteAsync(@"
            UPDATE stores SET status = 'Published', updated_at = CURRENT_TIMESTAMP WHERE id = @StoreId;
            UPDATE tenants SET status = 'Active', updated_at = CURRENT_TIMESTAMP WHERE id = @TenantId;
            INSERT INTO onboarding_progress (tenant_id, step, updated_at)
            VALUES (@TenantId, 'Published', CURRENT_TIMESTAMP)
            ON CONFLICT (tenant_id) DO UPDATE SET step = 'Published', updated_at = CURRENT_TIMESTAMP;
            ",
            new { membership.StoreId, membership.TenantId });

        return (true, await BuildProgressAsync(membership.TenantId, membership.StoreId), null);
    }

    private async Task<OnboardingProgressResponse> BuildProgressAsync(Guid tenantId, Guid storeId)
    {
        var row = await _db.QueryFirstOrDefaultAsync<ProgressRow>(@"
            SELECT t.id AS TenantId, t.name AS BusinessName, t.slug AS TenantSlug,
                   s.id AS StoreId, s.name AS StoreName, s.slug AS StoreSlug,
                   s.logo_url AS LogoUrl, s.primary_color AS PrimaryColor, s.secondary_color AS SecondaryColor,
                   s.theme_id AS ThemeId, s.status AS StoreStatus,
                   COALESCE(p.step, 'StoreCreated') AS Step,
                   d.hostname AS PrimaryHostname
            FROM tenants t
            INNER JOIN stores s ON s.tenant_id = t.id AND s.id = @StoreId
            LEFT JOIN onboarding_progress p ON p.tenant_id = t.id
            LEFT JOIN store_domains d ON d.store_id = s.id AND d.is_primary = TRUE AND d.status = 'Active'
            WHERE t.id = @TenantId
            LIMIT 1",
            new { TenantId = tenantId, StoreId = storeId });

        if (row == null)
        {
            return new OnboardingProgressResponse { Step = "AccountCreated" };
        }

        var step = row.Step ?? "StoreCreated";
        var sub = await _db.QueryFirstOrDefaultAsync<SubscriptionSnap>(@"
            SELECT s.plan_id AS PlanId, p.name AS PlanName, s.status AS Status
            FROM tenant_subscriptions s
            LEFT JOIN platform_plans p ON p.id = s.plan_id
            WHERE s.tenant_id = @TenantId
            LIMIT 1",
            new { TenantId = tenantId });

        var subscriptionActive = sub != null && IsActiveSubscriptionStatus(sub.Status);
        var requiresPlan = !subscriptionActive;
        // Effective step: stay on StoreCreated until plan is active (even if older rows advanced).
        if (requiresPlan && step is not ("AccountCreated" or "StoreCreated" or "Published"))
        {
            step = "StoreCreated";
        }

        var canPublish = subscriptionActive && (
            step is "PlanSelected" or "BusinessCompleted" or "BrandingConfigured" or "ReadyToPublish");

        return new OnboardingProgressResponse
        {
            TenantId = row.TenantId,
            StoreId = row.StoreId,
            Step = step,
            BusinessName = row.BusinessName,
            StoreName = row.StoreName,
            StoreSlug = row.StoreSlug,
            LogoUrl = row.LogoUrl,
            PrimaryColor = row.PrimaryColor,
            SecondaryColor = row.SecondaryColor,
            ThemeId = row.ThemeId,
            PrimaryHostname = row.PrimaryHostname,
            CanPublish = canPublish && step != "Published",
            SubscriptionActive = subscriptionActive,
            RequiresPlan = requiresPlan,
            PlanId = sub?.PlanId,
            PlanName = sub?.PlanName,
            SubscriptionStatus = sub?.Status
        };
    }

    private async Task<bool> IsSubscriptionActiveAsync(Guid tenantId)
    {
        var status = await _db.ExecuteScalarAsync<string?>(@"
            SELECT status FROM tenant_subscriptions WHERE tenant_id = @TenantId LIMIT 1",
            new { TenantId = tenantId });
        return IsActiveSubscriptionStatus(status);
    }

    private static bool IsActiveSubscriptionStatus(string? status) =>
        status is "Active" or "Trialing";

    private async Task<MembershipRow?> GetMembershipAsync(Guid userId) =>
        await _db.QueryFirstOrDefaultAsync<MembershipRow>(@"
            SELECT m.tenant_id AS TenantId, s.id AS StoreId, m.role AS Role
            FROM tenant_memberships m
            INNER JOIN stores s ON s.tenant_id = m.tenant_id
            WHERE m.user_id = @UserId AND m.status = 'Active'
            ORDER BY m.created_at
            LIMIT 1",
            new { UserId = userId });

    private async Task<MembershipRow?> RequireOwnerAsync(Guid userId)
    {
        var m = await GetMembershipAsync(userId);
        if (m == null)
        {
            return null;
        }

        if (!string.Equals(m.Role, "Owner", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(m.Role, "Admin", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return m;
    }

    private static string NormalizeSlug(string slug) =>
        slug.Trim().ToLowerInvariant().Replace(' ', '-');

    private static bool IsValidSlug(string slug) =>
        slug.Length is >= 3 and <= 40 && SlugRegex.IsMatch(slug);

    private static bool IsSafeColor(string? color) => ThemeColorRules.IsSafeHex(color);

    private sealed class MembershipRow
    {
        public Guid TenantId { get; set; }
        public Guid StoreId { get; set; }
        public string Role { get; set; } = "Owner";
    }

    private sealed class ProgressRow
    {
        public Guid TenantId { get; set; }
        public Guid StoreId { get; set; }
        public string? BusinessName { get; set; }
        public string? TenantSlug { get; set; }
        public string? StoreName { get; set; }
        public string? StoreSlug { get; set; }
        public string? LogoUrl { get; set; }
        public string? PrimaryColor { get; set; }
        public string? SecondaryColor { get; set; }
        public string? ThemeId { get; set; }
        public string? StoreStatus { get; set; }
        public string? Step { get; set; }
        public string? PrimaryHostname { get; set; }
    }

    private sealed class SubscriptionSnap
    {
        public string? PlanId { get; set; }
        public string? PlanName { get; set; }
        public string? Status { get; set; }
    }
}
