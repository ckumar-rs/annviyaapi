using System.Data;
using Dapper;

namespace ECommerce.Services;

public interface IEntitlementService
{
    Task<bool> HasAsync(Guid tenantId, string featureKey);
    Task<int?> GetLimitAsync(Guid tenantId, string featureKey);
    Task EnsureAllowedAsync(Guid tenantId, string featureKey);
    Task EnsureWithinLimitAsync(Guid tenantId, string featureKey, int currentCount);
}

public class EntitlementService : IEntitlementService
{
    private readonly IDbConnection _db;

    public EntitlementService(IDbConnection db)
    {
        _db = db;
    }

    public async Task<bool> HasAsync(Guid tenantId, string featureKey)
    {
        var row = await LoadEntitlementAsync(tenantId, featureKey);
        if (row == null) return false;
        return row.IsEnabled;
    }

    public async Task<int?> GetLimitAsync(Guid tenantId, string featureKey)
    {
        var row = await LoadEntitlementAsync(tenantId, featureKey);
        return row?.LimitValue;
    }

    public async Task EnsureAllowedAsync(Guid tenantId, string featureKey)
    {
        if (!await HasAsync(tenantId, featureKey))
        {
            throw new EntitlementDeniedException(
                $"Your plan does not include '{featureKey}'. Upgrade in Billing to unlock this feature.");
        }
    }

    public async Task EnsureWithinLimitAsync(Guid tenantId, string featureKey, int currentCount)
    {
        var row = await LoadEntitlementAsync(tenantId, featureKey);
        if (row == null || !row.IsEnabled)
        {
            throw new EntitlementDeniedException(
                $"Your plan does not include '{featureKey}'. Upgrade in Billing to unlock this feature.");
        }

        if (row.LimitValue.HasValue && currentCount >= row.LimitValue.Value)
        {
            throw new EntitlementDeniedException(
                $"Plan limit reached for '{featureKey}' ({row.LimitValue}). Upgrade in Billing for a higher limit.");
        }
    }

    private async Task<EntitlementRow?> LoadEntitlementAsync(Guid tenantId, string featureKey)
    {
        // Prefer plan entitlement; add-ons can enable a feature_key when subscribed
        var planRow = await _db.QuerySingleOrDefaultAsync<EntitlementRow>(@"
            SELECT e.feature_key AS FeatureKey, e.limit_value AS LimitValue, e.is_enabled AS IsEnabled
            FROM tenant_subscriptions s
            JOIN platform_plan_entitlements e ON e.plan_id = s.plan_id
            WHERE s.tenant_id = @TenantId
              AND s.status IN ('Active', 'Trialing', 'PastDue')
              AND e.feature_key = @FeatureKey
            LIMIT 1",
            new { TenantId = tenantId, FeatureKey = featureKey });

        if (planRow != null && planRow.IsEnabled)
        {
            return planRow;
        }

        var addOn = await _db.QuerySingleOrDefaultAsync<EntitlementRow>(@"
            SELECT a.feature_key AS FeatureKey, NULL::INT AS LimitValue, TRUE AS IsEnabled
            FROM tenant_add_on_subscriptions tas
            JOIN platform_add_ons a ON a.id = tas.add_on_id
            WHERE tas.tenant_id = @TenantId
              AND tas.status = 'Active'
              AND a.feature_key = @FeatureKey
              AND a.is_active = TRUE
            LIMIT 1",
            new { TenantId = tenantId, FeatureKey = featureKey });

        return addOn ?? planRow;
    }

    private sealed class EntitlementRow
    {
        public string FeatureKey { get; set; } = string.Empty;
        public int? LimitValue { get; set; }
        public bool IsEnabled { get; set; }
    }
}

public class EntitlementDeniedException : Exception
{
    public EntitlementDeniedException(string message) : base(message) { }
}
