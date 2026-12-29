using System.Data;
using Dapper;
using ECommerce.DTOs;

namespace ECommerce.Services;

public interface IUpsellService
{
    Task<IReadOnlyList<ProductUpsellResponse>> ListAdminAsync(Guid tenantId);
    Task<IReadOnlyList<ProductUpsellResponse>> ListForProductAsync(Guid tenantId, Guid productId, int limit = 4);
    Task<IReadOnlyList<ProductUpsellResponse>> ListForCartAsync(Guid tenantId, IEnumerable<Guid> productIds, int limit = 3);
    Task<(bool Success, ProductUpsellResponse? Upsell, string? Error)> UpsertAsync(
        Guid tenantId, Guid storeId, UpsertProductUpsellRequest request, Guid actorUserId);
    Task<(bool Success, string? Error)> DeleteAsync(Guid tenantId, Guid id, Guid actorUserId);
}

public class UpsellService : IUpsellService
{
    private readonly IDbConnection _db;
    private readonly IEntitlementService _entitlements;
    private readonly IAuditLogService _audit;

    public UpsellService(IDbConnection db, IEntitlementService entitlements, IAuditLogService audit)
    {
        _db = db;
        _entitlements = entitlements;
        _audit = audit;
    }

    public async Task<IReadOnlyList<ProductUpsellResponse>> ListAdminAsync(Guid tenantId) =>
        (await _db.QueryAsync<ProductUpsellResponse>(@"
            SELECT u.id AS Id, u.source_product_id AS SourceProductId, u.target_product_id AS TargetProductId,
                   u.headline AS Headline, u.sort_order AS SortOrder, u.is_active AS IsActive,
                   p.name AS TargetName, p.price AS TargetPrice, p.slug AS TargetSlug,
                   COALESCE(p.images[1], '') AS TargetImageUrl
            FROM product_upsells u
            JOIN products p ON p.id = u.target_product_id
            WHERE u.tenant_id = @TenantId
            ORDER BY u.sort_order, u.created_at DESC",
            new { TenantId = tenantId })).ToList();

    public async Task<IReadOnlyList<ProductUpsellResponse>> ListForProductAsync(
        Guid tenantId, Guid productId, int limit = 4)
    {
        if (!await _entitlements.HasAsync(tenantId, "product_upsells"))
        {
            return Array.Empty<ProductUpsellResponse>();
        }

        return (await _db.QueryAsync<ProductUpsellResponse>(@"
            SELECT u.id AS Id, u.source_product_id AS SourceProductId, u.target_product_id AS TargetProductId,
                   u.headline AS Headline, u.sort_order AS SortOrder, u.is_active AS IsActive,
                   p.name AS TargetName, p.price AS TargetPrice, p.slug AS TargetSlug,
                   COALESCE(p.images[1], '') AS TargetImageUrl
            FROM product_upsells u
            JOIN products p ON p.id = u.target_product_id AND p.is_active = TRUE
            WHERE u.tenant_id = @TenantId AND u.source_product_id = @ProductId AND u.is_active = TRUE
            ORDER BY u.sort_order, u.created_at
            LIMIT @Limit",
            new { TenantId = tenantId, ProductId = productId, Limit = limit })).ToList();
    }

    public async Task<IReadOnlyList<ProductUpsellResponse>> ListForCartAsync(
        Guid tenantId, IEnumerable<Guid> productIds, int limit = 3)
    {
        if (!await _entitlements.HasAsync(tenantId, "product_upsells"))
        {
            return Array.Empty<ProductUpsellResponse>();
        }

        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0) return Array.Empty<ProductUpsellResponse>();

        return (await _db.QueryAsync<ProductUpsellResponse>(@"
            SELECT DISTINCT ON (u.target_product_id)
                   u.id AS Id, u.source_product_id AS SourceProductId, u.target_product_id AS TargetProductId,
                   u.headline AS Headline, u.sort_order AS SortOrder, u.is_active AS IsActive,
                   p.name AS TargetName, p.price AS TargetPrice, p.slug AS TargetSlug,
                   COALESCE(p.images[1], '') AS TargetImageUrl
            FROM product_upsells u
            JOIN products p ON p.id = u.target_product_id AND p.is_active = TRUE
            WHERE u.tenant_id = @TenantId
              AND u.is_active = TRUE
              AND u.source_product_id = ANY(@Ids)
              AND u.target_product_id <> ALL(@Ids)
            ORDER BY u.target_product_id, u.sort_order
            LIMIT @Limit",
            new { TenantId = tenantId, Ids = ids, Limit = limit })).ToList();
    }

    public async Task<(bool Success, ProductUpsellResponse? Upsell, string? Error)> UpsertAsync(
        Guid tenantId, Guid storeId, UpsertProductUpsellRequest request, Guid actorUserId)
    {
        try
        {
            await _entitlements.EnsureAllowedAsync(tenantId, "product_upsells");
        }
        catch (EntitlementDeniedException ex)
        {
            return (false, null, ex.Message);
        }

        if (request.SourceProductId == request.TargetProductId)
        {
            return (false, null, "Source and target products must differ.");
        }

        var id = request.Id ?? Guid.NewGuid();
        await _db.ExecuteAsync(@"
            INSERT INTO product_upsells
                (id, tenant_id, store_id, source_product_id, target_product_id, headline, sort_order, is_active, created_at, updated_at)
            VALUES
                (@Id, @TenantId, @StoreId, @SourceProductId, @TargetProductId, @Headline, @SortOrder, @IsActive, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT (tenant_id, source_product_id, target_product_id) DO UPDATE SET
                headline = EXCLUDED.headline,
                sort_order = EXCLUDED.sort_order,
                is_active = EXCLUDED.is_active,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                Id = id,
                TenantId = tenantId,
                StoreId = storeId,
                request.SourceProductId,
                request.TargetProductId,
                Headline = string.IsNullOrWhiteSpace(request.Headline) ? null : request.Headline.Trim(),
                request.SortOrder,
                request.IsActive
            });

        _audit.LogPlatformAction(actorUserId, "UpsertUpsell", "Upsell", id.ToString());
        var row = (await ListAdminAsync(tenantId)).FirstOrDefault(u =>
            u.SourceProductId == request.SourceProductId && u.TargetProductId == request.TargetProductId);
        return (true, row, null);
    }

    public async Task<(bool Success, string? Error)> DeleteAsync(Guid tenantId, Guid id, Guid actorUserId)
    {
        var n = await _db.ExecuteAsync(
            "DELETE FROM product_upsells WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = id, TenantId = tenantId });
        if (n == 0) return (false, "Upsell not found.");
        _audit.LogPlatformAction(actorUserId, "DeleteUpsell", "Upsell", id.ToString());
        return (true, null);
    }
}
