using Microsoft.AspNetCore.Authorization;

namespace ECommerce.Authorization;

/// <summary>
/// Allows JWT Admin on the Default Tenant, or active Owner/Admin/Staff membership for the resolved tenant.
/// </summary>
public sealed class StoreAdminRequirement : IAuthorizationRequirement
{
}

/// <summary>
/// Platform lifecycle APIs only — JWT Admin role (not retailer membership).
/// </summary>
public sealed class PlatformAdminRequirement : IAuthorizationRequirement
{
}
