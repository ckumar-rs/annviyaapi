namespace ECommerce.Utils;

/// <summary>
/// Storefront visibility for products whose category or subcategory is disabled
/// in <c>store_categories</c>. Unregistered names stay visible.
/// </summary>
public static class CategoryVisibility
{
    public static string PublicClause(string alias = "products") => $@"
        AND NOT EXISTS (
            SELECT 1 FROM store_categories sc
            WHERE sc.tenant_id = {alias}.tenant_id
              AND sc.store_id = {alias}.store_id
              AND sc.parent_id IS NULL
              AND LOWER(BTRIM(sc.name)) = LOWER(BTRIM({alias}.category))
              AND sc.is_enabled = FALSE
        )
        AND (
            {alias}.subcategory IS NULL OR BTRIM({alias}.subcategory) = ''
            OR NOT EXISTS (
                SELECT 1
                FROM store_categories sc
                INNER JOIN store_categories pc ON pc.id = sc.parent_id
                WHERE sc.tenant_id = {alias}.tenant_id
                  AND sc.store_id = {alias}.store_id
                  AND LOWER(BTRIM(pc.name)) = LOWER(BTRIM({alias}.category))
                  AND LOWER(BTRIM(sc.name)) = LOWER(BTRIM({alias}.subcategory))
                  AND sc.is_enabled = FALSE
            )
        )";
}
