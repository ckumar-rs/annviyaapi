namespace ECommerce.Services;

/// <summary>
/// Resolves the active tenant/store for Dapper queries. Falls back to the Default Tenant
/// when host resolution has not run (e.g. some background work).
/// </summary>
public static class TenantScope
{
    public static readonly Guid DefaultTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid DefaultStoreId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static Guid TenantId(ITenantContext? context) =>
        context?.TenantId is { } id && id != Guid.Empty ? id : DefaultTenantId;

    public static Guid StoreId(ITenantContext? context) =>
        context?.StoreId is { } id && id != Guid.Empty ? id : DefaultStoreId;

    public static string CachePrefix(ITenantContext? context) =>
        $"tenant:{TenantId(context):N}";
}
