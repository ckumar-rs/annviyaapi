using System.Data;
using Dapper;
using ECommerce.Models;
using ECommerce.Utils;

namespace ECommerce.Services;

public class CategoryService : ICategoryService
{
    private readonly IDbConnection _connection;
    private readonly ITenantContext _tenantContext;
    private readonly IProductService _productService;

    private Guid TenantId => TenantScope.TenantId(_tenantContext);
    private Guid StoreId => TenantScope.StoreId(_tenantContext);

    public CategoryService(
        IDbConnection connection,
        ITenantContext tenantContext,
        IProductService productService)
    {
        _connection = connection;
        _tenantContext = tenantContext;
        _productService = productService;
    }

    public async Task EnsureFromCatalogAsync()
    {
        await _connection.ExecuteAsync(@"
            INSERT INTO store_categories (tenant_id, store_id, parent_id, name, is_enabled, sort_order)
            SELECT p.tenant_id, p.store_id, NULL, MIN(BTRIM(p.category)), TRUE, 0
            FROM products p
            WHERE p.tenant_id = @TenantId
              AND p.store_id = @StoreId
              AND p.category IS NOT NULL
              AND BTRIM(p.category) <> ''
              AND NOT EXISTS (
                  SELECT 1 FROM store_categories c
                  WHERE c.tenant_id = p.tenant_id
                    AND c.store_id = p.store_id
                    AND c.parent_id IS NULL
                    AND LOWER(BTRIM(c.name)) = LOWER(BTRIM(p.category))
              )
            GROUP BY p.tenant_id, p.store_id, LOWER(BTRIM(p.category))",
            new { TenantId, StoreId });

        await _connection.ExecuteAsync(@"
            INSERT INTO store_categories (tenant_id, store_id, parent_id, name, is_enabled, sort_order)
            SELECT p.tenant_id, p.store_id, parent.id, MIN(BTRIM(p.subcategory)), TRUE, 0
            FROM products p
            INNER JOIN store_categories parent
              ON parent.tenant_id = p.tenant_id
             AND parent.store_id = p.store_id
             AND parent.parent_id IS NULL
             AND LOWER(BTRIM(parent.name)) = LOWER(BTRIM(p.category))
            WHERE p.tenant_id = @TenantId
              AND p.store_id = @StoreId
              AND p.subcategory IS NOT NULL
              AND BTRIM(p.subcategory) <> ''
              AND NOT EXISTS (
                  SELECT 1 FROM store_categories c
                  WHERE c.tenant_id = p.tenant_id
                    AND c.store_id = p.store_id
                    AND c.parent_id = parent.id
                    AND LOWER(BTRIM(c.name)) = LOWER(BTRIM(p.subcategory))
              )
            GROUP BY p.tenant_id, p.store_id, parent.id, LOWER(BTRIM(p.subcategory))",
            new { TenantId, StoreId });
    }

    public async Task<List<StoreCategory>> ListAsync(bool enabledOnly)
    {
        await EnsureFromCatalogAsync();

        var rows = (await _connection.QueryAsync<StoreCategory>(@"
            SELECT
                c.id AS Id,
                c.parent_id AS ParentId,
                c.name AS Name,
                c.is_enabled AS IsEnabled,
                c.sort_order AS SortOrder,
                c.created_at AS CreatedAt,
                c.updated_at AS UpdatedAt,
                CASE
                    WHEN c.parent_id IS NULL THEN (
                        SELECT COUNT(*)::int FROM products p
                        WHERE p.tenant_id = c.tenant_id
                          AND p.store_id = c.store_id
                          AND LOWER(BTRIM(p.category)) = LOWER(BTRIM(c.name))
                    )
                    ELSE (
                        SELECT COUNT(*)::int FROM products p
                        INNER JOIN store_categories parent ON parent.id = c.parent_id
                        WHERE p.tenant_id = c.tenant_id
                          AND p.store_id = c.store_id
                          AND LOWER(BTRIM(p.category)) = LOWER(BTRIM(parent.name))
                          AND LOWER(BTRIM(p.subcategory)) = LOWER(BTRIM(c.name))
                    )
                END AS ProductCount
            FROM store_categories c
            WHERE c.tenant_id = @TenantId AND c.store_id = @StoreId
            ORDER BY c.parent_id NULLS FIRST, c.sort_order, c.name",
            new { TenantId, StoreId })).ToList();

        var parents = rows.Where(r => r.ParentId == null).ToList();
        var children = rows.Where(r => r.ParentId != null).ToLookup(r => r.ParentId!.Value);

        foreach (var parent in parents)
        {
            parent.Children = children[parent.Id]
                .Where(child => !enabledOnly || child.IsEnabled)
                .OrderBy(child => child.SortOrder)
                .ThenBy(child => child.Name)
                .ToList();
        }

        IEnumerable<StoreCategory> visible = parents;
        if (enabledOnly)
        {
            visible = parents.Where(p => p.IsEnabled);
        }

        return visible
            .OrderBy(p => p.SortOrder)
            .ThenBy(p => p.Name)
            .ToList();
    }

    public async Task<StoreCategory?> GetByIdAsync(Guid id)
    {
        return await _connection.QueryFirstOrDefaultAsync<StoreCategory>(@"
            SELECT id AS Id, parent_id AS ParentId, name AS Name, is_enabled AS IsEnabled,
                   sort_order AS SortOrder, created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM store_categories
            WHERE id = @Id AND tenant_id = @TenantId AND store_id = @StoreId",
            new { Id = id, TenantId, StoreId });
    }

    public async Task<StoreCategory> CreateAsync(string name, Guid? parentId, bool isEnabled = true)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new InvalidOperationException("Category name is required.");
        }

        if (parentId.HasValue)
        {
            var parent = await GetByIdAsync(parentId.Value);
            if (parent == null || parent.ParentId != null)
            {
                throw new InvalidOperationException("Subcategories must belong to a top-level category.");
            }
        }

        var id = Guid.NewGuid();
        await _connection.ExecuteAsync(@"
            INSERT INTO store_categories (id, tenant_id, store_id, parent_id, name, is_enabled, sort_order)
            VALUES (@Id, @TenantId, @StoreId, @ParentId, @Name, @IsEnabled, 0)",
            new { Id = id, TenantId, StoreId, ParentId = parentId, Name = trimmed, IsEnabled = isEnabled });

        await _productService.InvalidateProductCacheAsync();
        return (await GetByIdAsync(id))!;
    }

    public async Task<StoreCategory?> UpdateAsync(Guid id, bool? isEnabled = null, string? name = null, int? sortOrder = null)
    {
        var existing = await GetByIdAsync(id);
        if (existing == null)
        {
            return null;
        }

        var fields = new List<string>();
        var p = new DynamicParameters();
        p.Add("Id", id);
        p.Add("TenantId", TenantId);
        p.Add("StoreId", StoreId);
        p.Add("UpdatedAt", DateTime.UtcNow);

        if (isEnabled.HasValue)
        {
            fields.Add("is_enabled = @IsEnabled");
            p.Add("IsEnabled", isEnabled.Value);
        }

        if (name != null)
        {
            var trimmed = name.Trim();
            if (trimmed.Length == 0)
            {
                throw new InvalidOperationException("Category name is required.");
            }

            fields.Add("name = @Name");
            p.Add("Name", trimmed);

            if (existing.ParentId == null)
            {
                await _connection.ExecuteAsync(@"
                    UPDATE products
                    SET category = @Name, updated_at = @UpdatedAt
                    WHERE tenant_id = @TenantId AND store_id = @StoreId
                      AND LOWER(BTRIM(category)) = LOWER(BTRIM(@OldName))",
                    new { Name = trimmed, UpdatedAt = DateTime.UtcNow, TenantId, StoreId, OldName = existing.Name });
            }
            else
            {
                await _connection.ExecuteAsync(@"
                    UPDATE products p
                    SET subcategory = @Name, updated_at = @UpdatedAt
                    FROM store_categories parent
                    WHERE parent.id = @ParentId
                      AND p.tenant_id = @TenantId AND p.store_id = @StoreId
                      AND LOWER(BTRIM(p.category)) = LOWER(BTRIM(parent.name))
                      AND LOWER(BTRIM(p.subcategory)) = LOWER(BTRIM(@OldName))",
                    new
                    {
                        Name = trimmed,
                        UpdatedAt = DateTime.UtcNow,
                        TenantId,
                        StoreId,
                        ParentId = existing.ParentId,
                        OldName = existing.Name
                    });
            }
        }

        if (sortOrder.HasValue)
        {
            fields.Add("sort_order = @SortOrder");
            p.Add("SortOrder", sortOrder.Value);
        }

        if (fields.Count > 0)
        {
            fields.Add("updated_at = @UpdatedAt");
            await _connection.ExecuteAsync(
                $"UPDATE store_categories SET {string.Join(", ", fields)} WHERE id = @Id AND tenant_id = @TenantId AND store_id = @StoreId",
                p);
        }

        await _productService.InvalidateProductCacheAsync();
        return await GetByIdAsync(id);
    }
}
