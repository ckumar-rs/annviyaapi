using System.Data;
using Dapper;
using ECommerce.DTOs;

namespace ECommerce.Services;

public interface IStockAlertService
{
    Task<(bool Success, string? Error)> SubscribeAsync(
        Guid tenantId, Guid? storeId, Guid productId, string email);
    Task NotifyRestockAsync(Guid tenantId, Guid productId, string productName, string? productSlug);
}

public class StockAlertService : IStockAlertService
{
    private readonly IDbConnection _db;
    private readonly IEmailService _email;
    private readonly ILogger<StockAlertService> _logger;

    public StockAlertService(IDbConnection db, IEmailService email, ILogger<StockAlertService> logger)
    {
        _db = db;
        _email = email;
        _logger = logger;
    }

    public async Task<(bool Success, string? Error)> SubscribeAsync(
        Guid tenantId, Guid? storeId, Guid productId, string email)
    {
        var trimmed = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (trimmed.Length < 5 || !trimmed.Contains('@'))
            return (false, "Enter a valid email.");

        var product = await _db.QueryFirstOrDefaultAsync<(Guid Id, int Qty)>(@"
            SELECT id AS Id, available_quantity AS Qty
            FROM products
            WHERE id = @Id AND tenant_id = @TenantId AND is_active = TRUE",
            new { Id = productId, TenantId = tenantId });
        if (product.Id == Guid.Empty)
            return (false, "Product not found.");
        if (product.Qty > 0)
            return (false, "This product is already in stock.");

        await _db.ExecuteAsync(@"
            INSERT INTO stock_alerts (id, tenant_id, store_id, product_id, email, created_at)
            VALUES (@Id, @TenantId, @StoreId, @ProductId, @Email, NOW())
            ON CONFLICT (tenant_id, product_id, lower(email))
            DO UPDATE SET notified_at = NULL",
            new
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                StoreId = storeId,
                ProductId = productId,
                Email = trimmed,
            });

        return (true, null);
    }

    public async Task NotifyRestockAsync(
        Guid tenantId, Guid productId, string productName, string? productSlug)
    {
        var pending = (await _db.QueryAsync<(Guid Id, string Email)>(@"
            SELECT id AS Id, email AS Email
            FROM stock_alerts
            WHERE tenant_id = @TenantId AND product_id = @ProductId AND notified_at IS NULL",
            new { TenantId = tenantId, ProductId = productId })).ToList();

        if (pending.Count == 0) return;

        var path = string.IsNullOrWhiteSpace(productSlug) ? productId.ToString() : productSlug.Trim();
        var subject = $"Back in stock: {productName}";
        foreach (var row in pending)
        {
            try
            {
                var body =
                    $"Good news — {productName} is back in stock.\n\n" +
                    $"Open the product page to grab it before it sells out again.\n" +
                    $"/products/{path}\n";
                var html =
                    $"<p>Good news — <strong>{System.Net.WebUtility.HtmlEncode(productName)}</strong> is back in stock.</p>" +
                    $"<p><a href=\"/products/{System.Net.WebUtility.HtmlEncode(path)}\">View product</a></p>";
                await _email.SendEmailAsync(row.Email, subject, body, html);
                await _db.ExecuteAsync(
                    "UPDATE stock_alerts SET notified_at = NOW() WHERE id = @Id",
                    new { row.Id });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed stock alert email to {Email} for {ProductId}", row.Email, productId);
            }
        }
    }
}
