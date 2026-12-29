using System.Data;
using Dapper;
using ECommerce.DTOs;

namespace ECommerce.Services;

public interface IBundleService
{
    Task<IReadOnlyList<ProductBundleResponse>> ListAsync(Guid tenantId, bool activeOnly = false);
    Task<ProductBundleResponse?> GetAsync(Guid tenantId, Guid id);
    Task<(bool Success, ProductBundleResponse? Bundle, string? Error)> UpsertAsync(
        Guid tenantId, Guid storeId, UpsertProductBundleRequest request, Guid actorUserId);
    Task<(bool Success, string? Error)> DeleteAsync(Guid tenantId, Guid id, Guid actorUserId);
}

public class BundleService : IBundleService
{
    private readonly IDbConnection _db;
    private readonly IEntitlementService _entitlements;
    private readonly IAuditLogService _audit;

    public BundleService(IDbConnection db, IEntitlementService entitlements, IAuditLogService audit)
    {
        _db = db;
        _entitlements = entitlements;
        _audit = audit;
    }

    public async Task<IReadOnlyList<ProductBundleResponse>> ListAsync(Guid tenantId, bool activeOnly = false)
    {
        if (activeOnly && !await _entitlements.HasAsync(tenantId, "product_bundles"))
        {
            return Array.Empty<ProductBundleResponse>();
        }

        var bundles = (await _db.QueryAsync<ProductBundleResponse>(@"
            SELECT id AS Id, name AS Name, description AS Description,
                   discount_percent AS DiscountPercent, is_active AS IsActive
            FROM product_bundles
            WHERE tenant_id = @TenantId AND (@ActiveOnly = FALSE OR is_active = TRUE)
            ORDER BY name",
            new { TenantId = tenantId, ActiveOnly = activeOnly })).ToList();

        foreach (var b in bundles)
        {
            await HydrateItemsAsync(b);
        }

        return bundles;
    }

    public async Task<ProductBundleResponse?> GetAsync(Guid tenantId, Guid id)
    {
        var bundle = await _db.QuerySingleOrDefaultAsync<ProductBundleResponse>(@"
            SELECT id AS Id, name AS Name, description AS Description,
                   discount_percent AS DiscountPercent, is_active AS IsActive
            FROM product_bundles WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = id, TenantId = tenantId });
        if (bundle == null) return null;
        await HydrateItemsAsync(bundle);
        return bundle;
    }

    public async Task<(bool Success, ProductBundleResponse? Bundle, string? Error)> UpsertAsync(
        Guid tenantId, Guid storeId, UpsertProductBundleRequest request, Guid actorUserId)
    {
        try
        {
            await _entitlements.EnsureAllowedAsync(tenantId, "product_bundles");
        }
        catch (EntitlementDeniedException ex)
        {
            return (false, null, ex.Message);
        }

        if (request.Items == null || request.Items.Count < 2)
        {
            return (false, null, "A bundle needs at least two products.");
        }

        var id = request.Id ?? Guid.NewGuid();
        await _db.ExecuteAsync(@"
            INSERT INTO product_bundles
                (id, tenant_id, store_id, name, description, discount_percent, is_active, created_at, updated_at)
            VALUES
                (@Id, @TenantId, @StoreId, @Name, @Description, @DiscountPercent, @IsActive, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT (id) DO UPDATE SET
                name = EXCLUDED.name,
                description = EXCLUDED.description,
                discount_percent = EXCLUDED.discount_percent,
                is_active = EXCLUDED.is_active,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                Id = id,
                TenantId = tenantId,
                StoreId = storeId,
                Name = request.Name.Trim(),
                request.Description,
                request.DiscountPercent,
                request.IsActive
            });

        await _db.ExecuteAsync("DELETE FROM product_bundle_items WHERE bundle_id = @Id", new { Id = id });
        foreach (var item in request.Items)
        {
            await _db.ExecuteAsync(@"
                INSERT INTO product_bundle_items (bundle_id, product_id, quantity)
                VALUES (@BundleId, @ProductId, @Quantity)
                ON CONFLICT (bundle_id, product_id) DO UPDATE SET quantity = EXCLUDED.quantity",
                new { BundleId = id, item.ProductId, item.Quantity });
        }

        _audit.LogPlatformAction(actorUserId, "UpsertBundle", "Bundle", id.ToString());
        return (true, await GetAsync(tenantId, id), null);
    }

    public async Task<(bool Success, string? Error)> DeleteAsync(Guid tenantId, Guid id, Guid actorUserId)
    {
        var n = await _db.ExecuteAsync(
            "DELETE FROM product_bundles WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = id, TenantId = tenantId });
        if (n == 0) return (false, "Bundle not found.");
        _audit.LogPlatformAction(actorUserId, "DeleteBundle", "Bundle", id.ToString());
        return (true, null);
    }

    private async Task HydrateItemsAsync(ProductBundleResponse bundle)
    {
        bundle.Items = (await _db.QueryAsync<ProductBundleItemResponse>(@"
            SELECT bi.product_id AS ProductId, bi.quantity AS Quantity,
                   p.name AS Name, p.price AS UnitPrice, p.slug AS Slug,
                   COALESCE(p.images[1], '') AS ImageUrl
            FROM product_bundle_items bi
            JOIN products p ON p.id = bi.product_id
            WHERE bi.bundle_id = @Id
            ORDER BY p.name",
            new { bundle.Id })).ToList();

        bundle.ListTotal = bundle.Items.Sum(i => i.UnitPrice * i.Quantity);
        bundle.BundleTotal = Math.Round(bundle.ListTotal * (1 - bundle.DiscountPercent / 100m), 2);
    }
}
