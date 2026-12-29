namespace ECommerce.Services;

public interface ITenantContext
{
    Guid? TenantId { get; }
    Guid? StoreId { get; }
    string? Hostname { get; }
    string? TenantSlug { get; }
    string? StoreSlug { get; }
    bool IsResolved { get; }
    void Set(Guid tenantId, Guid storeId, string hostname, string? tenantSlug, string? storeSlug);
}

public class TenantContext : ITenantContext
{
    public Guid? TenantId { get; private set; }
    public Guid? StoreId { get; private set; }
    public string? Hostname { get; private set; }
    public string? TenantSlug { get; private set; }
    public string? StoreSlug { get; private set; }
    public bool IsResolved => TenantId.HasValue && StoreId.HasValue;

    public void Set(Guid tenantId, Guid storeId, string hostname, string? tenantSlug, string? storeSlug)
    {
        TenantId = tenantId;
        StoreId = storeId;
        Hostname = hostname;
        TenantSlug = tenantSlug;
        StoreSlug = storeSlug;
    }
}
