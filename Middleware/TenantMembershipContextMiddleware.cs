using System.Data;
using System.Security.Claims;
using Dapper;
using ECommerce.Services;

namespace ECommerce.Middleware;

/// <summary>
/// After authentication: bind store Owners/Admins to their membership tenant for management APIs
/// when the shared API host resolved to the Default Tenant. JWT Admin is never overridden by membership,
/// but may impersonate via X-Tenant-Id (platform only).
/// </summary>
public class TenantMembershipContextMiddleware
{
    private readonly RequestDelegate _next;

    public TenantMembershipContextMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(
        HttpContext context,
        ITenantContext tenantContext,
        ITenantMembershipService memberships,
        IDbConnection db)
    {
        var user = context.User;

        // Platform Admin impersonation: X-Tenant-Id rebinds store context for management APIs.
        if (IsStoreManagementPath(context)
            && user?.Identity?.IsAuthenticated == true
            && user.IsInRole("Admin")
            && context.Request.Headers.TryGetValue("X-Tenant-Id", out var rawTenant)
            && Guid.TryParse(rawTenant.ToString(), out var impersonateTenantId)
            && impersonateTenantId != Guid.Empty)
        {
            var store = await db.QueryFirstOrDefaultAsync<ImpersonationStoreRow>(@"
                SELECT s.id AS StoreId, t.slug AS TenantSlug, s.slug AS StoreSlug
                FROM stores s
                INNER JOIN tenants t ON t.id = s.tenant_id
                WHERE s.tenant_id = @TenantId
                  AND t.status = 'Active'
                ORDER BY CASE WHEN s.status IN ('Published', 'Active') THEN 0 ELSE 1 END, s.created_at
                LIMIT 1",
                new { TenantId = impersonateTenantId });

            if (store != null)
            {
                tenantContext.Set(
                    impersonateTenantId,
                    store.StoreId,
                    tenantContext.Hostname ?? "impersonation",
                    store.TenantSlug,
                    store.StoreSlug);
            }

            await _next(context);
            return;
        }

        if (IsStoreManagementPath(context)
            && user?.Identity?.IsAuthenticated == true
            && !user.IsInRole("Admin")
            && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            var hostTenantId = TenantScope.TenantId(tenantContext);
            var preferred =
                hostTenantId != TenantScope.DefaultTenantId ? hostTenantId : (Guid?)null;

            // Prefer JWT tenant_id claim when present
            var claimTenant = user.FindFirstValue("tenant_id");
            if (Guid.TryParse(claimTenant, out var jwtTenantId) && jwtTenantId != Guid.Empty)
            {
                preferred = jwtTenantId;
            }

            var membership = await memberships.GetActiveOperatorAsync(userId, preferred);
            if (membership != null
                && (hostTenantId == TenantScope.DefaultTenantId
                    || membership.TenantId == hostTenantId
                    || !tenantContext.IsResolved))
            {
                tenantContext.Set(
                    membership.TenantId,
                    membership.StoreId,
                    tenantContext.Hostname ?? "membership",
                    membership.TenantSlug,
                    membership.StoreSlug);
            }
        }

        await _next(context);
    }

    private static bool IsStoreManagementPath(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var method = context.Request.Method;

        if (path.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/analytics", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/images", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/store-domains", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/onboarding", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/billing", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/conversion", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/reviews", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (path.StartsWith("/api/store-settings", StringComparison.OrdinalIgnoreCase)
            && !HttpMethods.IsGet(method)
            && !HttpMethods.IsHead(method))
        {
            return true;
        }

        if (path.StartsWith("/api/products", StringComparison.OrdinalIgnoreCase)
            && !HttpMethods.IsGet(method)
            && !HttpMethods.IsHead(method))
        {
            return true;
        }

        if (path.Equals("/api/coupons", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/slideshow", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if ((path.StartsWith("/api/coupons/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/api/slideshow/", StringComparison.OrdinalIgnoreCase))
            && !HttpMethods.IsGet(method)
            && !HttpMethods.IsHead(method))
        {
            return true;
        }

        if (path.StartsWith("/api/contact", StringComparison.OrdinalIgnoreCase)
            && (path.Contains("messages", StringComparison.OrdinalIgnoreCase)
                || !HttpMethods.IsPost(method)))
        {
            return !HttpMethods.IsPost(method) || path.Contains("messages", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private sealed class ImpersonationStoreRow
    {
        public Guid StoreId { get; set; }
        public string? TenantSlug { get; set; }
        public string? StoreSlug { get; set; }
    }
}
