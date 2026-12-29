using System.Data;
using Dapper;
using ECommerce.Services;

namespace ECommerce.Middleware;

/// <summary>
/// Sets PostgreSQL session GUCs for shared-schema RLS after host-based tenant resolution.
/// Always overwrites on each request so pooled connections cannot leak tenant context.
/// </summary>
public class TenantDbSessionMiddleware
{
    private readonly RequestDelegate _next;

    public TenantDbSessionMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, ITenantContext tenantContext, IDbConnection db)
    {
        if (db.State != ConnectionState.Open)
        {
            if (db is Npgsql.NpgsqlConnection npgsql)
            {
                await npgsql.OpenAsync(context.RequestAborted);
            }
            else
            {
                db.Open();
            }
        }

        var tenantId = TenantScope.TenantId(tenantContext);
        var storeId = TenantScope.StoreId(tenantContext);
        var path = context.Request.Path.Value ?? "";
        // Platform-wide operations and schema/health paths may read across tenants.
        var bypass =
            path.StartsWith("/api/platform", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/health", StringComparison.OrdinalIgnoreCase);

        await db.ExecuteAsync(
            @"SELECT set_config('app.tenant_id', @TenantId, false),
                     set_config('app.store_id', @StoreId, false),
                     set_config('app.bypass_rls', @Bypass, false);",
            new
            {
                TenantId = tenantId.ToString(),
                StoreId = storeId.ToString(),
                Bypass = bypass ? "on" : "off"
            });

        await _next(context);
    }
}
