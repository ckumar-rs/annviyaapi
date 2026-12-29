using System.Security.Claims;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace ECommerce.Authorization;

public sealed class StoreAdminHandler : AuthorizationHandler<StoreAdminRequirement>
{
    private readonly ITenantContext _tenantContext;
    private readonly ITenantMembershipService _memberships;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public StoreAdminHandler(
        ITenantContext tenantContext,
        ITenantMembershipService memberships,
        IHttpContextAccessor httpContextAccessor)
    {
        _tenantContext = tenantContext;
        _memberships = memberships;
        _httpContextAccessor = httpContextAccessor;
    }

    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        StoreAdminRequirement requirement)
    {
        if (context.User?.Identity?.IsAuthenticated != true)
        {
            return;
        }

        var userIdValue = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdValue, out var userId))
        {
            return;
        }

        var isJwtAdmin = context.User.IsInRole("Admin");
        var tenantId = TenantScope.TenantId(_tenantContext);

        // Platform JWT Admin may manage Default Tenant, or any tenant when impersonating via X-Tenant-Id.
        if (isJwtAdmin)
        {
            if (tenantId == TenantScope.DefaultTenantId || IsImpersonatingTenant(tenantId))
            {
                context.Succeed(requirement);
                return;
            }
        }

        if (await _memberships.IsStoreOperatorAsync(userId, tenantId))
        {
            context.Succeed(requirement);
        }
    }

    private bool IsImpersonatingTenant(Guid tenantId)
    {
        var http = _httpContextAccessor.HttpContext;
        if (http == null) return false;
        if (!http.Request.Headers.TryGetValue("X-Tenant-Id", out var raw)) return false;
        return Guid.TryParse(raw.ToString(), out var headerTenantId) && headerTenantId == tenantId;
    }
}

public sealed class PlatformAdminHandler : AuthorizationHandler<PlatformAdminRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PlatformAdminRequirement requirement)
    {
        if (context.User?.Identity?.IsAuthenticated == true && context.User.IsInRole("Admin"))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
