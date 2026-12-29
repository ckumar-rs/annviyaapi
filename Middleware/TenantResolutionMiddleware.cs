using System.Data;
using Dapper;
using ECommerce.Services;

namespace ECommerce.Middleware;

/// <summary>
/// Resolves tenant/store from the request Host header via store_domains.
/// Falls back to Default Tenant hostnames (localhost) when no mapping exists yet.
/// </summary>
public class TenantResolutionMiddleware
{
    public static Guid DefaultTenantId => TenantScope.DefaultTenantId;
    public static Guid DefaultStoreId => TenantScope.DefaultStoreId;

    private readonly RequestDelegate _next;
    private readonly ILogger<TenantResolutionMiddleware> _logger;

    public TenantResolutionMiddleware(RequestDelegate next, ILogger<TenantResolutionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, ITenantContext tenantContext, IDbConnection db)
    {
        var host = NormalizeHost(context.Request.Host.Host);

        try
        {
            var row = await db.QueryFirstOrDefaultAsync<DomainRow>(@"
                SELECT d.tenant_id AS TenantId,
                       d.store_id AS StoreId,
                       t.slug AS TenantSlug,
                       s.slug AS StoreSlug,
                       d.is_primary AS IsPrimary,
                       d.store_id AS DomainStoreId
                FROM store_domains d
                INNER JOIN tenants t ON t.id = d.tenant_id
                INNER JOIN stores s ON s.id = d.store_id
                WHERE d.hostname = @host
                  AND d.status = 'Active'
                  AND d.verification_status = 'Verified'
                  AND t.status = 'Active'
                  AND s.status IN ('Published', 'Active', 'Draft')
                LIMIT 1",
                new { host });

            if (row != null)
            {
                // Secondary domains redirect to the primary hostname for browser traffic (not /api).
                if (!row.IsPrimary
                    && !IsApiRequest(context)
                    && await TryRedirectToPrimaryAsync(context, db, row.StoreId, host))
                {
                    return;
                }

                tenantContext.Set(row.TenantId, row.StoreId, host, row.TenantSlug, row.StoreSlug);
            }
            else if (await TryResolveSlugSubdomainAsync(db, tenantContext, host))
            {
                // resolved via {slug}.localhost / {slug}.basedomain
            }
            else if (IsDefaultHost(host))
            {
                tenantContext.Set(DefaultTenantId, DefaultStoreId, host, "default", "default");
            }
            else
            {
                _logger.LogDebug("No tenant mapping for host {Host}; leaving tenant unresolved", host);
            }
        }
        catch (Exception ex)
        {
            // Tables may not exist on first boot before migrations finish; fall back for local hosts.
            _logger.LogWarning(ex, "Tenant resolution failed for host {Host}", host);
            if (IsDefaultHost(host))
            {
                tenantContext.Set(DefaultTenantId, DefaultStoreId, host, "default", "default");
            }
        }

        await _next(context);
    }

    private static string NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return "localhost";
        }

        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (host == "127.0.0.1" || host == "::1")
        {
            return "localhost";
        }

        return host;
    }

    private static bool IsDefaultHost(string host) =>
        host is "localhost" or "127.0.0.1" or "::1";

    private static bool IsApiRequest(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        return path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
               || path.StartsWith("/health", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<bool> TryRedirectToPrimaryAsync(
        HttpContext context, IDbConnection db, Guid storeId, string currentHost)
    {
        var primary = await db.QueryFirstOrDefaultAsync<string>(@"
            SELECT hostname FROM store_domains
            WHERE store_id = @StoreId
              AND is_primary = TRUE
              AND status = 'Active'
              AND verification_status = 'Verified'
            LIMIT 1",
            new { StoreId = storeId });

        if (string.IsNullOrWhiteSpace(primary) || string.Equals(primary, currentHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var target = $"{context.Request.Scheme}://{primary}{context.Request.PathBase}{context.Request.Path}{context.Request.QueryString}";
        context.Response.Redirect(target, permanent: true);
        return true;
    }

    private static async Task<bool> TryResolveSlugSubdomainAsync(
        IDbConnection db, ITenantContext tenantContext, string host)
    {
        var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return false;
        }

        var slug = parts[0];
        if (slug is "www" or "api" or "admin")
        {
            return false;
        }

        var row = await db.QueryFirstOrDefaultAsync<DomainRow>(@"
            SELECT t.id AS TenantId, s.id AS StoreId, t.slug AS TenantSlug, s.slug AS StoreSlug
            FROM stores s
            INNER JOIN tenants t ON t.id = s.tenant_id
            WHERE lower(s.slug) = @Slug
              AND t.status = 'Active'
              AND s.status IN ('Published', 'Active', 'Draft')
            LIMIT 1",
            new { Slug = slug });

        if (row == null)
        {
            return false;
        }

        tenantContext.Set(row.TenantId, row.StoreId, host, row.TenantSlug, row.StoreSlug);
        return true;
    }

    private sealed class DomainRow
    {
        public Guid TenantId { get; set; }
        public Guid StoreId { get; set; }
        public string? TenantSlug { get; set; }
        public string? StoreSlug { get; set; }
        public bool IsPrimary { get; set; }
    }
}

