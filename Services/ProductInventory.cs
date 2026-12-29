using System.Data;
using Dapper;
using ECommerce.Models;

namespace ECommerce.Services;

/// <summary>
/// Stock changes for orders. Products without variants use an atomic product-level update;
/// products with variants adjust the matching variant's stock and keep the product total in sync.
/// Callers set app.stock_reason first so the stock history trigger records why stock moved.
/// </summary>
public static class ProductInventory
{
    private const string Scope = " AND tenant_id = @TenantId AND store_id = @StoreId";

    /// <summary>Transaction-scoped when a transaction is given; otherwise session-scoped (pair with ClearReasonAsync).</summary>
    public static Task SetReasonAsync(IDbConnection connection, IDbTransaction? transaction, string reason) =>
        connection.ExecuteAsync(
            "SELECT set_config('app.stock_reason', @Reason, @Local)",
            new { Reason = reason, Local = transaction != null },
            transaction);

    public static Task ClearReasonAsync(IDbConnection connection) =>
        connection.ExecuteAsync("SELECT set_config('app.stock_reason', '', false)");

    private sealed class StockRow
    {
        public string? VariantsJson { get; set; }
        public int AvailableQuantity { get; set; }
    }

    /// <summary>Returns true when stock was decremented; false when stock is insufficient or the selection is unavailable.</summary>
    public static async Task<bool> TryDecrementAsync(
        IDbConnection connection,
        IDbTransaction? transaction,
        Guid productId,
        int quantity,
        string? color,
        string? size,
        Guid tenantId,
        Guid storeId)
    {
        var row = await connection.QueryFirstOrDefaultAsync<StockRow>(
            $"SELECT COALESCE(variants::text, '[]') AS VariantsJson, available_quantity AS AvailableQuantity FROM products WHERE id = @ProductId AND is_active = TRUE{Scope} FOR UPDATE",
            new { ProductId = productId, TenantId = tenantId, StoreId = storeId },
            transaction);

        if (row == null)
        {
            return false;
        }

        var variants = ProductVariantRules.Deserialize(row.VariantsJson);
        if (variants.Count == 0)
        {
            var rows = await connection.ExecuteAsync(
                $"UPDATE products SET available_quantity = available_quantity - @Quantity, updated_at = CURRENT_TIMESTAMP WHERE id = @ProductId AND is_active = TRUE AND available_quantity >= @Quantity{Scope}",
                new { Quantity = quantity, ProductId = productId, TenantId = tenantId, StoreId = storeId },
                transaction);
            return rows == 1;
        }

        var variant = variants.FirstOrDefault(v =>
            v.IsActive
            && string.Equals((v.Color ?? string.Empty).Trim(), (color ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals((v.Size ?? string.Empty).Trim(), (size ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));

        if (variant == null || variant.Stock < quantity)
        {
            return false;
        }

        variant.Stock -= quantity;
        await SaveVariantsAsync(connection, transaction, productId, variants, tenantId, storeId);
        return true;
    }

    /// <summary>Put units back (order cancelled). Falls back to product-level stock when the variant no longer exists.</summary>
    public static async Task RestockAsync(
        IDbConnection connection,
        IDbTransaction? transaction,
        Guid productId,
        int quantity,
        string? color,
        string? size,
        Guid tenantId,
        Guid storeId)
    {
        var row = await connection.QueryFirstOrDefaultAsync<StockRow>(
            $"SELECT COALESCE(variants::text, '[]') AS VariantsJson, available_quantity AS AvailableQuantity FROM products WHERE id = @ProductId{Scope} FOR UPDATE",
            new { ProductId = productId, TenantId = tenantId, StoreId = storeId },
            transaction);

        if (row == null)
        {
            return;
        }

        var variants = ProductVariantRules.Deserialize(row.VariantsJson);
        var variant = variants.FirstOrDefault(v =>
            string.Equals((v.Color ?? string.Empty).Trim(), (color ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals((v.Size ?? string.Empty).Trim(), (size ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));

        if (variants.Count == 0 || variant == null)
        {
            await connection.ExecuteAsync(
                $"UPDATE products SET available_quantity = available_quantity + @Quantity, updated_at = CURRENT_TIMESTAMP WHERE id = @ProductId{Scope}",
                new { Quantity = quantity, ProductId = productId, TenantId = tenantId, StoreId = storeId },
                transaction);
            return;
        }

        variant.Stock += quantity;
        await SaveVariantsAsync(connection, transaction, productId, variants, tenantId, storeId);
    }

    private static Task SaveVariantsAsync(
        IDbConnection connection,
        IDbTransaction? transaction,
        Guid productId,
        List<ProductVariant> variants,
        Guid tenantId,
        Guid storeId)
    {
        var (_, _, stock) = ProductVariantRules.RollUp(variants);
        return connection.ExecuteAsync(
            $"UPDATE products SET variants = CAST(@VariantsJson AS jsonb), available_quantity = @Stock, updated_at = CURRENT_TIMESTAMP WHERE id = @ProductId{Scope}",
            new
            {
                VariantsJson = ProductVariantRules.Serialize(variants),
                Stock = stock,
                ProductId = productId,
                TenantId = tenantId,
                StoreId = storeId,
            },
            transaction);
    }
}
