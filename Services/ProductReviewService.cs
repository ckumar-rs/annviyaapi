using System.Data;
using Dapper;
using ECommerce.DTOs;

namespace ECommerce.Services;

public interface IProductReviewService
{
    Task<ProductReviewSummaryDto> ListForProductAsync(Guid tenantId, Guid productId, int limit = 20);
    Task<(bool Success, ProductReviewDto? Review, string? Error)> CreateAsync(
        Guid tenantId,
        Guid? storeId,
        Guid productId,
        Guid? userId,
        CreateProductReviewRequest request);
    Task<IReadOnlyList<AdminProductReviewDto>> ListAdminAsync(Guid tenantId, string? status = null, int limit = 100);
    Task<(bool Success, string? Error)> SetPublishedAsync(Guid tenantId, Guid reviewId, bool isPublished);
    Task<(bool Success, string? Error)> DeleteAsync(Guid tenantId, Guid reviewId);
}

public class ProductReviewService : IProductReviewService
{
    private readonly IDbConnection _db;
    private readonly IProductService _products;

    public ProductReviewService(IDbConnection db, IProductService products)
    {
        _db = db;
        _products = products;
    }

    public async Task<ProductReviewSummaryDto> ListForProductAsync(Guid tenantId, Guid productId, int limit = 20)
    {
        var rows = (await _db.QueryAsync<dynamic>(@"
            SELECT id AS Id, product_id AS ProductId, author_name AS AuthorName, rating AS Rating,
                   title AS Title, body AS Body, created_at AS CreatedAt,
                   COALESCE(is_verified_buyer, FALSE) AS IsVerifiedBuyer,
                   COALESCE(photo_urls, '{}') AS PhotoUrls
            FROM product_reviews
            WHERE tenant_id = @TenantId AND product_id = @ProductId AND is_published = TRUE
            ORDER BY created_at DESC
            LIMIT @Limit",
            new { TenantId = tenantId, ProductId = productId, Limit = Math.Clamp(limit, 1, 50) })).ToList();

        var mapped = rows.Select(MapReview).ToList();
        var avg = mapped.Count == 0 ? 0 : mapped.Average(r => r.Rating);
        return new ProductReviewSummaryDto
        {
            AverageRating = Math.Round(avg, 1),
            Count = mapped.Count,
            Reviews = mapped,
        };
    }

    public async Task<(bool Success, ProductReviewDto? Review, string? Error)> CreateAsync(
        Guid tenantId,
        Guid? storeId,
        Guid productId,
        Guid? userId,
        CreateProductReviewRequest request)
    {
        var name = (request.AuthorName ?? string.Empty).Trim();
        var body = (request.Body ?? string.Empty).Trim();
        var title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim();
        var photos = (request.PhotoUrls ?? new List<string>())
            .Select(u => (u ?? string.Empty).Trim())
            .Where(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToArray();

        if (name.Length < 2) return (false, null, "Name is required.");
        if (body.Length < 8) return (false, null, "Review must be at least 8 characters.");
        if (request.Rating < 1 || request.Rating > 5) return (false, null, "Rating must be 1–5.");

        var productExists = await _db.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM products WHERE id = @Id AND tenant_id = @TenantId AND is_active = TRUE)",
            new { Id = productId, TenantId = tenantId });
        if (!productExists) return (false, null, "Product not found.");

        var verified = false;
        if (userId.HasValue)
        {
            verified = await _db.ExecuteScalarAsync<bool>(@"
                SELECT EXISTS (
                    SELECT 1
                    FROM order_items oi
                    JOIN orders o ON o.id = oi.order_id
                    WHERE oi.product_id = @ProductId
                      AND o.user_id = @UserId
                      AND o.tenant_id = @TenantId
                      AND o.status IN ('Paid', 'Packed', 'Processing', 'Shipped', 'Delivered')
                )",
                new { ProductId = productId, UserId = userId.Value, TenantId = tenantId });
        }

        var id = Guid.NewGuid();
        await _db.ExecuteAsync(@"
            INSERT INTO product_reviews
                (id, tenant_id, store_id, product_id, user_id, author_name, rating, title, body,
                 is_published, is_verified_buyer, photo_urls, created_at)
            VALUES
                (@Id, @TenantId, @StoreId, @ProductId, @UserId, @AuthorName, @Rating, @Title, @Body,
                 FALSE, @Verified, @Photos, NOW())",
            new
            {
                Id = id,
                TenantId = tenantId,
                StoreId = storeId,
                ProductId = productId,
                UserId = userId,
                AuthorName = name.Length > 120 ? name[..120] : name,
                Rating = request.Rating,
                Title = title != null && title.Length > 160 ? title[..160] : title,
                Body = body.Length > 2000 ? body[..2000] : body,
                Verified = verified,
                Photos = photos,
            });

        return (true, new ProductReviewDto
        {
            Id = id,
            ProductId = productId,
            AuthorName = name,
            Rating = request.Rating,
            Title = title,
            Body = body,
            CreatedAt = DateTime.UtcNow,
            IsVerifiedBuyer = verified,
            PhotoUrls = photos.ToList(),
        }, null);
    }

    public async Task<IReadOnlyList<AdminProductReviewDto>> ListAdminAsync(
        Guid tenantId, string? status = null, int limit = 100)
    {
        var filter = (status ?? "all").Trim().ToLowerInvariant() switch
        {
            "pending" => "AND r.is_published = FALSE",
            "published" => "AND r.is_published = TRUE",
            _ => "",
        };

        var sql = $@"
            SELECT r.id AS Id, r.product_id AS ProductId, r.author_name AS AuthorName, r.rating AS Rating,
                   r.title AS Title, r.body AS Body, r.created_at AS CreatedAt, r.is_published AS IsPublished,
                   COALESCE(r.is_verified_buyer, FALSE) AS IsVerifiedBuyer,
                   COALESCE(r.photo_urls, '{{}}') AS PhotoUrls,
                   p.name AS ProductName
            FROM product_reviews r
            LEFT JOIN products p ON p.id = r.product_id
            WHERE r.tenant_id = @TenantId {filter}
            ORDER BY r.created_at DESC
            LIMIT @Limit";

        var rows = await _db.QueryAsync<dynamic>(sql, new { TenantId = tenantId, Limit = Math.Clamp(limit, 1, 200) });
        return rows.Select(r =>
        {
            var dto = MapReview(r);
            return new AdminProductReviewDto
            {
                Id = dto.Id,
                ProductId = dto.ProductId,
                AuthorName = dto.AuthorName,
                Rating = dto.Rating,
                Title = dto.Title,
                Body = dto.Body,
                CreatedAt = dto.CreatedAt,
                IsVerifiedBuyer = dto.IsVerifiedBuyer,
                PhotoUrls = dto.PhotoUrls,
                IsPublished = (bool)(r.IsPublished ?? false),
                ProductName = (string?)r.ProductName,
            };
        }).ToList();
    }

    public async Task<(bool Success, string? Error)> SetPublishedAsync(
        Guid tenantId, Guid reviewId, bool isPublished)
    {
        var productId = await _db.QueryFirstOrDefaultAsync<Guid?>(@"
            SELECT product_id FROM product_reviews WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = reviewId, TenantId = tenantId });
        var n = await _db.ExecuteAsync(@"
            UPDATE product_reviews
            SET is_published = @IsPublished
            WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = reviewId, TenantId = tenantId, IsPublished = isPublished });
        if (n > 0 && productId.HasValue)
        {
            await _products.InvalidateProductCacheAsync(productId.Value);
        }
        return n > 0 ? (true, null) : (false, "Review not found.");
    }

    public async Task<(bool Success, string? Error)> DeleteAsync(Guid tenantId, Guid reviewId)
    {
        var productId = await _db.QueryFirstOrDefaultAsync<Guid?>(@"
            SELECT product_id FROM product_reviews WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = reviewId, TenantId = tenantId });
        var n = await _db.ExecuteAsync(@"
            DELETE FROM product_reviews WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = reviewId, TenantId = tenantId });
        if (n > 0 && productId.HasValue)
        {
            await _products.InvalidateProductCacheAsync(productId.Value);
        }
        return n > 0 ? (true, null) : (false, "Review not found.");
    }

    private static ProductReviewDto MapReview(dynamic r)
    {
        var photos = new List<string>();
        try
        {
            if (r.PhotoUrls is string[] arr) photos = arr.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            else if (r.PhotoUrls is IEnumerable<object> objs)
                photos = objs.Select(o => o?.ToString() ?? "").Where(s => s.Length > 0).ToList();
        }
        catch { /* ignore */ }

        return new ProductReviewDto
        {
            Id = (Guid)r.Id,
            ProductId = (Guid)r.ProductId,
            AuthorName = (string)r.AuthorName,
            Rating = (int)r.Rating,
            Title = (string?)r.Title,
            Body = (string)r.Body,
            CreatedAt = (DateTime)r.CreatedAt,
            IsVerifiedBuyer = (bool)(r.IsVerifiedBuyer ?? false),
            PhotoUrls = photos,
        };
    }
}
