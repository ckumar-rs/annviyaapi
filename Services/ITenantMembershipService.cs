namespace ECommerce.Services;

public interface ITenantMembershipService
{
    Task<TenantOperatorMembership?> GetActiveOperatorAsync(Guid userId, Guid? preferredTenantId = null);
    Task<IReadOnlyList<TenantOperatorMembership>> ListOperatorMembershipsAsync(Guid userId);
    Task<bool> IsStoreOperatorAsync(Guid userId, Guid tenantId);
}

public sealed class TenantOperatorMembership
{
    public Guid TenantId { get; init; }
    public Guid StoreId { get; init; }
    public string Role { get; init; } = "Owner";
    public string? TenantName { get; init; }
    public string? StoreName { get; init; }
    public string? TenantSlug { get; init; }
    public string? StoreSlug { get; init; }
}
