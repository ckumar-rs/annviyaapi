using ECommerce.Models;
using ECommerce.Utils;
using System.Data;
using Dapper;
using System.Linq;

namespace ECommerce.Services;

public class ProductService : IProductService
{
    private const string PRODUCTS_CACHE_KEY = "products:all";
    private const string PRODUCTS_CACHE_VERSION_KEY = "products:version";
    private const string PRODUCT_CACHE_KEY_PREFIX = "product:";
    private const string ProductListScope = " AND tenant_id = @TenantId AND store_id = @StoreId";
    private const string ProductByIdScope = " AND tenant_id = @TenantId AND store_id = @StoreId";
    private static readonly TimeSpan CACHE_EXPIRY = TimeSpan.FromMinutes(15);

    // Explicit column mapping for proper Dapper mapping from snake_case to PascalCase.
    // Pass table alias when the FROM clause uses one (e.g. best-sellers: FROM products p).
    private static string ProductSelectColumns(string tableAlias = "products") => $@"
        {tableAlias}.id AS Id,
        {tableAlias}.slug AS Slug,
        {tableAlias}.name AS Name,
        {tableAlias}.description AS Description,
        {tableAlias}.price AS Price,
        {tableAlias}.sale_price AS SalePrice,
        {tableAlias}.images AS Images,
        {tableAlias}.available_quantity AS AvailableQuantity,
        {tableAlias}.category AS Category,
        {tableAlias}.subcategory AS Subcategory,
        {tableAlias}.brand AS Brand,
        {tableAlias}.sku AS Sku,
        {tableAlias}.barcode AS Barcode,
        {tableAlias}.colors AS Colors,
        {tableAlias}.sizes AS Sizes,
        COALESCE({tableAlias}.color_images::text, '{{}}') AS ImageMapJson,
        COALESCE({tableAlias}.color_hex::text, '{{}}') AS HexMapJson,
        {tableAlias}.customization_type AS CustomizationType,
        {tableAlias}.color_surcharge AS ColorSurcharge,
        {tableAlias}.no_surcharge_colors AS NoSurchargeColors,
        {tableAlias}.customization_policy AS CustomizationPolicy,
        {tableAlias}.image_object_position AS ImageObjectPosition,
        {tableAlias}.is_active AS IsActive,
        {tableAlias}.is_new_arrival AS IsNewArrival,
        {tableAlias}.is_best_seller AS IsBestSeller,
        {tableAlias}.is_featured AS IsFeatured,
        {tableAlias}.created_at AS CreatedAt,
        {tableAlias}.updated_at AS UpdatedAt,
        {tableAlias}.cost_price AS CostPrice,
        {tableAlias}.weight_kg AS WeightKg,
        {tableAlias}.length_cm AS LengthCm,
        {tableAlias}.width_cm AS WidthCm,
        {tableAlias}.height_cm AS HeightCm,
        {tableAlias}.seo_title AS SeoTitle,
        {tableAlias}.seo_description AS SeoDescription,
        {tableAlias}.publish_at AS PublishAt,
        COALESCE({tableAlias}.variants::text, '[]') AS VariantsJson,
        COALESCE((
            SELECT ROUND(AVG(r.rating)::numeric, 1)::float8
            FROM product_reviews r
            WHERE r.product_id = {tableAlias}.id
              AND r.tenant_id = {tableAlias}.tenant_id
              AND r.is_published = TRUE
        ), 0)::float8 AS AverageRating,
        COALESCE((
            SELECT COUNT(*)::int
            FROM product_reviews r
            WHERE r.product_id = {tableAlias}.id
              AND r.tenant_id = {tableAlias}.tenant_id
              AND r.is_published = TRUE
        ), 0) AS ReviewCount";

    private static void HydrateProducts(IEnumerable<Product> products)
    {
        foreach (var p in products)
        {
            p.HydrateColorImages();
        }
    }

    private async Task HydrateProductsWithColorMapsAsync(IReadOnlyCollection<Product> products)
    {
        await AttachColorMapsAsync(products);
        HydrateProducts(products);
    }

    private static Product? HydrateProduct(Product? product)
    {
        product?.HydrateColorImages();
        return product;
    }

    private sealed class VariantStockRow
    {
        public Guid Id { get; set; }
        public string VariantsJson { get; set; } = "[]";
    }

    private const int LowStockThreshold = 10;

    private static string BuildSortClause(string? sort) => sort?.Trim().ToLowerInvariant() switch
    {
        "oldest" => "created_at ASC",
        "name" => "LOWER(name) ASC, created_at DESC",
        "name_desc" => "LOWER(name) DESC, created_at DESC",
        "price_asc" => "COALESCE(sale_price, price) ASC, created_at DESC",
        "price_desc" => "COALESCE(sale_price, price) DESC, created_at DESC",
        "stock_asc" => "available_quantity ASC, created_at DESC",
        "stock_desc" => "available_quantity DESC, created_at DESC",
        "updated" => "updated_at DESC",
        _ => "created_at DESC",
    };

    private static string BuildActiveStatusClause(string? statusFilter, bool activeOnly)
    {
        if (activeOnly)
        {
            // Shoppers only see products whose scheduled publish time has arrived.
            return " AND is_active = TRUE AND (publish_at IS NULL OR publish_at <= NOW())";
        }

        return statusFilter?.Trim().ToLowerInvariant() switch
        {
            "inactive" => " AND is_active = FALSE",
            "active" => " AND is_active = TRUE",
            _ => string.Empty,
        };
    }

    private static string BuildCategoryVisibilityClause(bool activeOnly, string tableAlias = "products")
        => activeOnly ? CategoryVisibility.PublicClause(tableAlias) : string.Empty;

    private readonly IDbConnection _connection;
    private readonly IRedisService _redisService;
    private readonly ITenantContext _tenantContext;
    private readonly IEntitlementService _entitlements;
    private readonly IStockAlertService _stockAlerts;

    private Guid TenantId => TenantScope.TenantId(_tenantContext);
    private Guid StoreId => TenantScope.StoreId(_tenantContext);
    private string ProductCachePrefix => TenantScope.CachePrefix(_tenantContext);

    public ProductService(
        IDbConnection connection,
        IRedisService redisService,
        ITenantContext tenantContext,
        IEntitlementService entitlements,
        IStockAlertService stockAlerts)
    {
        _connection = connection;
        _redisService = redisService;
        _tenantContext = tenantContext;
        _entitlements = entitlements;
        _stockAlerts = stockAlerts;
    }

    public async Task<List<Product>> GetAllProductsAsync(
        string? category = null,
        string? search = null,
        decimal? minPrice = null,
        decimal? maxPrice = null,
        string? statusFilter = null,
        bool activeOnly = true,
        string? subcategory = null,
        bool hideDisabledCategories = true)
    {
        var visibility = hideDisabledCategories ? CategoryVisibility.PublicClause() : string.Empty;
        // Unfiltered catalog: cache-aside + single-flight (stampede-safe) with versioned key
        if (activeOnly
            && string.IsNullOrEmpty(category)
            && string.IsNullOrEmpty(subcategory)
            && string.IsNullOrEmpty(search)
            && !minPrice.HasValue
            && !maxPrice.HasValue)
        {
            var version = await GetProductsCacheVersionAsync();
            var cacheKey = $"{ProductCachePrefix}:{PRODUCTS_CACHE_KEY}:{version}";
            var cachedProducts = await _redisService.GetOrSetAsync(
                cacheKey,
                async () =>
                {
                    var list = (await _connection.QueryAsync<Product>(
                        $"SELECT {ProductSelectColumns()} FROM products WHERE 1=1{ProductListScope}{BuildActiveStatusClause(statusFilter, activeOnly)}{visibility} ORDER BY created_at DESC, id DESC",
                        new { TenantId, StoreId })).ToList();
                    await HydrateProductsWithColorMapsAsync(list);
                    return list;
                },
                CACHE_EXPIRY);
            HydrateProducts(cachedProducts);
            return cachedProducts;
        }

        // Build SQL query with filters - using explicit column mapping
        var sql = $"SELECT {ProductSelectColumns()} FROM products WHERE 1=1{ProductListScope}{BuildActiveStatusClause(statusFilter, activeOnly)}{visibility}";
        var parameters = new DynamicParameters();
        parameters.Add("TenantId", TenantId);
        parameters.Add("StoreId", StoreId);

        if (!string.IsNullOrEmpty(category))
        {
            // Case/space-insensitive so storefront tiles and ?category= URLs stay in sync.
            sql += " AND LOWER(BTRIM(category)) = LOWER(BTRIM(@Category))";
            parameters.Add("Category", category);
        }

        if (!string.IsNullOrEmpty(subcategory))
        {
            sql += " AND LOWER(BTRIM(subcategory)) = LOWER(BTRIM(@Subcategory))";
            parameters.Add("Subcategory", subcategory);
        }

        if (!string.IsNullOrEmpty(search))
        {
            sql += " AND (name ILIKE @Search OR description ILIKE @Search OR brand ILIKE @Search)";
            parameters.Add("Search", $"%{search}%");
        }

        if (minPrice.HasValue)
        {
            sql += " AND price >= @MinPrice";
            parameters.Add("MinPrice", minPrice.Value);
        }

        if (maxPrice.HasValue)
        {
            sql += " AND price <= @MaxPrice";
            parameters.Add("MaxPrice", maxPrice.Value);
        }

        sql += " ORDER BY created_at DESC, id DESC";
        var products = await _connection.QueryAsync<Product>(sql, parameters);
        var productList = products.ToList();
        await HydrateProductsWithColorMapsAsync(productList);

        return productList;
    }

    public async Task<(List<Product> Products, int TotalCount)> GetAllProductsPaginatedAsync(
        string? category = null,
        string? search = null,
        decimal? minPrice = null,
        decimal? maxPrice = null,
        int page = 1,
        int pageSize = 10,
        string? statusFilter = null,
        bool activeOnly = true,
        string? stockFilter = null,
        string? sort = null,
        bool onSaleOnly = false,
        string? subcategory = null,
        bool hideDisabledCategories = true)
    {
        var statusClause = BuildActiveStatusClause(statusFilter, activeOnly);
        var visibility = hideDisabledCategories ? CategoryVisibility.PublicClause() : string.Empty;
        var sql = $"SELECT {ProductSelectColumns()} FROM products WHERE 1=1{ProductListScope}{statusClause}{visibility}";
        var parameters = new DynamicParameters();
        parameters.Add("TenantId", TenantId);
        parameters.Add("StoreId", StoreId);

        if (!string.IsNullOrEmpty(category))
        {
            sql += " AND LOWER(BTRIM(category)) = LOWER(BTRIM(@Category))";
            parameters.Add("Category", category);
        }

        if (!string.IsNullOrEmpty(subcategory))
        {
            sql += " AND LOWER(BTRIM(subcategory)) = LOWER(BTRIM(@Subcategory))";
            parameters.Add("Subcategory", subcategory);
        }

        if (!string.IsNullOrEmpty(search))
        {
            sql += " AND (name ILIKE @Search OR description ILIKE @Search OR brand ILIKE @Search OR sku ILIKE @Search)";
            parameters.Add("Search", $"%{search}%");
        }

        sql += stockFilter?.Trim().ToLowerInvariant() switch
        {
            "in" => " AND available_quantity > 0",
            "low" => $" AND available_quantity BETWEEN 1 AND {LowStockThreshold}",
            "out" => " AND available_quantity <= 0",
            _ => string.Empty,
        };

        if (onSaleOnly)
        {
            sql += " AND sale_price IS NOT NULL AND sale_price > 0 AND sale_price < price";
        }

        if (minPrice.HasValue)
        {
            sql += " AND price >= @MinPrice";
            parameters.Add("MinPrice", minPrice.Value);
        }

        if (maxPrice.HasValue)
        {
            sql += " AND price <= @MaxPrice";
            parameters.Add("MaxPrice", maxPrice.Value);
        }

        // Get total count
        var countSql = sql.Replace($"SELECT {ProductSelectColumns()}", "SELECT COUNT(*)");
        var totalCount = await _connection.QueryFirstOrDefaultAsync<int>(countSql, parameters);

        // Add pagination
        var offset = (page - 1) * pageSize;
        sql += $" ORDER BY {BuildSortClause(sort)} LIMIT @PageSize OFFSET @Offset";
        parameters.Add("PageSize", pageSize);
        parameters.Add("Offset", offset);

        var products = (await _connection.QueryAsync<Product>(sql, parameters)).ToList();
        await HydrateProductsWithColorMapsAsync(products);
        return (products, totalCount);
    }

    public async Task<List<Product>> GetNewArrivalsAsync(int limit = 50)
    {
        var sql = $@"SELECT {ProductSelectColumns()} 
                     FROM products 
                     WHERE is_active = TRUE AND (publish_at IS NULL OR publish_at <= NOW()){ProductListScope}{CategoryVisibility.PublicClause()}
                     ORDER BY is_new_arrival DESC, created_at DESC 
                     LIMIT @Limit";
        
        var products = (await _connection.QueryAsync<Product>(sql, new { Limit = limit, TenantId, StoreId })).ToList();
        await HydrateProductsWithColorMapsAsync(products);
        return products;
    }

    public async Task<List<Product>> GetBestSellersAsync(int limit = 50)
    {
        // First, check if there are any non-cancelled orders
        var hasOrders = await _connection.QueryFirstOrDefaultAsync<int>(
            "SELECT COUNT(*) FROM orders WHERE status != 'Cancelled' AND tenant_id = @TenantId",
            new { TenantId });
        
        if (hasOrders == 0)
        {
            // No orders yet, return newest products
            return await GetNewArrivalsAsync(limit);
        }
        
        // Get best sellers based on total quantity sold (excluding cancelled orders).
        // Alias "p" must match ProductSelectColumns so review aggregates correlate correctly.
        var sql = $@"SELECT 
                        {ProductSelectColumns("p")}
                     FROM products p
                     LEFT JOIN (
                         SELECT 
                             oi.product_id,
                             SUM(oi.quantity) AS total_sold
                         FROM order_items oi
                         INNER JOIN orders o ON oi.order_id = o.id
                         WHERE o.status != 'Cancelled' AND o.tenant_id = @TenantId
                         GROUP BY oi.product_id
                     ) sales ON p.id = sales.product_id
                     WHERE p.is_active = TRUE
                       AND (p.publish_at IS NULL OR p.publish_at <= NOW())
                       AND p.tenant_id = @TenantId
                       AND p.store_id = @StoreId
                       {CategoryVisibility.PublicClause("p")}
                     ORDER BY p.is_best_seller DESC, COALESCE(sales.total_sold, 0) DESC, p.created_at DESC
                     LIMIT @Limit";
        
        var products = (await _connection.QueryAsync<Product>(sql, new { Limit = limit, TenantId, StoreId })).ToList();
        await HydrateProductsWithColorMapsAsync(products);
        return products;
    }

    public async Task<Product?> GetProductByIdAsync(Guid id, bool includeInactive = false)
    {
        if (!includeInactive)
        {
            var version = await GetProductsCacheVersionAsync();
            var cacheKey = $"{ProductCachePrefix}:{PRODUCT_CACHE_KEY_PREFIX}{id}:{version}";
            var cachedProduct = await _redisService.GetAsync<Product>(cacheKey);
            if (cachedProduct != null)
            {
                return HydrateProduct(cachedProduct);
            }
        }

        var activeClause = includeInactive ? string.Empty : BuildActiveStatusClause(null, activeOnly: true);
        var visibility = BuildCategoryVisibilityClause(!includeInactive);
        var product = await _connection.QueryFirstOrDefaultAsync<Product>(
            $"SELECT {ProductSelectColumns()} FROM products WHERE id = @Id{ProductByIdScope}{activeClause}{visibility}",
            new { Id = id, TenantId, StoreId });

        if (product != null)
        {
            await AttachColorMapsAsync(product);
            HydrateProduct(product);
            if (!includeInactive)
            {
                var version = await GetProductsCacheVersionAsync();
                var cacheKey = $"{ProductCachePrefix}:{PRODUCT_CACHE_KEY_PREFIX}{id}:{version}";
                await _redisService.SetAsync(cacheKey, product, CACHE_EXPIRY);
            }
        }

        return product;
    }

    /// <summary>
    /// Load color_images / color_hex JSON text explicitly. Mapping jsonb::text onto Product
    /// string props in the main SELECT is unreliable next to Dictionary{string,string} props.
    /// </summary>
    private async Task AttachColorMapsAsync(Product product)
        => await AttachColorMapsAsync(new[] { product });

    private async Task AttachColorMapsAsync(IReadOnlyCollection<Product> products)
    {
        if (products.Count == 0) return;

        var rows = await _connection.QueryAsync<(Guid Id, string? ImageMapJson, string? HexMapJson)>(
            @"SELECT id,
                     COALESCE(color_images::text, '{}'),
                     COALESCE(color_hex::text, '{}')
              FROM products
              WHERE id = ANY(@Ids) AND tenant_id = @TenantId AND store_id = @StoreId",
            new { Ids = products.Select(p => p.Id).ToArray(), TenantId, StoreId });

        var byId = rows.ToDictionary(r => r.Id);
        foreach (var product in products)
        {
            if (!byId.TryGetValue(product.Id, out var maps)) continue;
            if (!string.IsNullOrWhiteSpace(maps.ImageMapJson))
            {
                product.ImageMapJson = maps.ImageMapJson;
            }
            if (!string.IsNullOrWhiteSpace(maps.HexMapJson))
            {
                product.HexMapJson = maps.HexMapJson;
            }
        }
    }

    public async Task<Product?> GetProductBySlugAsync(string slug, bool includeInactive = false)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return null;
        }

        var normalized = slug.Trim().ToLowerInvariant();
        var activeClause = includeInactive ? string.Empty : BuildActiveStatusClause(null, activeOnly: true);
        var visibility = BuildCategoryVisibilityClause(!includeInactive);
        var product = await _connection.QueryFirstOrDefaultAsync<Product>(
            $"SELECT {ProductSelectColumns()} FROM products WHERE lower(slug) = @Slug{ProductByIdScope}{activeClause}{visibility}",
            new { Slug = normalized, TenantId, StoreId });

        if (product != null)
        {
            await AttachColorMapsAsync(product);
        }
        return HydrateProduct(product);
    }

    public async Task BackfillMissingSlugsAsync()
    {
        var rows = (await _connection.QueryAsync<(Guid Id, string Name)>(
            $"SELECT id, name FROM products WHERE (slug IS NULL OR trim(slug) = ''){ProductListScope}",
            new { TenantId, StoreId })).ToList();

        if (rows.Count == 0)
        {
            return;
        }

        foreach (var row in rows)
        {
            var slug = await AllocateUniqueSlugAsync(row.Name, row.Id);
            await _connection.ExecuteAsync(
                $"UPDATE products SET slug = @Slug, updated_at = @UpdatedAt WHERE id = @Id{ProductByIdScope}",
                new { Slug = slug, Id = row.Id, UpdatedAt = DateTime.UtcNow, TenantId, StoreId });
        }

        await InvalidateProductCacheAsync();
    }

    private async Task<string> AllocateUniqueSlugAsync(string name, Guid productId)
    {
        var baseSlug = ProductSlugRules.Slugify(name);
        var candidate = baseSlug;
        var suffix = 2;

        while (true)
        {
            var existingId = await _connection.QueryFirstOrDefaultAsync<Guid?>(
                $"SELECT id FROM products WHERE lower(slug) = @Slug{ProductListScope} LIMIT 1",
                new { Slug = candidate, TenantId, StoreId });

            if (existingId == null || existingId == productId)
            {
                return candidate;
            }

            candidate = $"{baseSlug}-{suffix}";
            suffix++;
        }
    }

    public async Task<Product> CreateProductAsync(
        string name,
        string description,
        decimal price,
        List<string> images,
        string category,
        int availableQuantity,
        string? sku = null,
        List<string>? colors = null,
        List<string>? sizes = null,
        Dictionary<string, string>? colorImages = null,
        Dictionary<string, string>? colorHex = null,
        string? customizationType = null,
        decimal colorSurcharge = 0,
        List<string>? noSurchargeColors = null,
        string? customizationPolicy = null,
        string? imageObjectPosition = null,
        string? brand = null,
        bool isNewArrival = false,
        bool isBestSeller = false,
        bool isFeatured = false,
        bool isActive = true,
        ProductCatalogDetails? details = null)
    {
        var currentCount = await _connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM products WHERE tenant_id = @TenantId AND store_id = @StoreId",
            new { TenantId, StoreId });
        await _entitlements.EnsureWithinLimitAsync(TenantId, "max_products", currentCount);

        var productId = Guid.NewGuid();
        var slug = await AllocateUniqueSlugAsync(name, productId);
        var colorImagesJson = Product.SerializeColorImages(colorImages);
        var colorHexJson = Product.SerializeColorHex(colorHex);
        var normalizedBrand = string.IsNullOrWhiteSpace(brand) ? null : brand.Trim();
        var product = new Product
        {
            Id = productId,
            Slug = slug,
            Name = name,
            Description = description,
            Price = price,
            Images = images ?? new List<string>(),
            Category = category,
            Brand = normalizedBrand,
            AvailableQuantity = availableQuantity,
            Sku = sku,
            Colors = colors ?? new List<string>(),
            Sizes = sizes ?? new List<string>(),
            ColorImagesJson = colorImagesJson,
            ColorHexJson = colorHexJson,
            CustomizationType = string.IsNullOrWhiteSpace(customizationType) ? null : customizationType.Trim().ToLowerInvariant(),
            ColorSurcharge = colorSurcharge,
            NoSurchargeColors = noSurchargeColors ?? new List<string>(),
            CustomizationPolicy = string.IsNullOrWhiteSpace(customizationPolicy) ? null : customizationPolicy.Trim(),
            ImageObjectPosition = string.IsNullOrWhiteSpace(imageObjectPosition) ? null : imageObjectPosition.Trim(),
            IsActive = isActive,
            IsNewArrival = isNewArrival,
            IsBestSeller = isBestSeller,
            IsFeatured = isFeatured,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        product.HydrateColorImages();

        await _connection.ExecuteAsync(@"
            INSERT INTO products (id, slug, name, description, price, sale_price, images, category, brand, available_quantity, sku, colors, sizes, color_images, color_hex, customization_type, color_surcharge, no_surcharge_colors, customization_policy, image_object_position, is_active, is_new_arrival, is_best_seller, is_featured, tenant_id, store_id, created_at, updated_at)
            VALUES (@Id, @Slug, @Name, @Description, @Price, @SalePrice, @Images, @Category, @Brand, @AvailableQuantity, @Sku, @Colors, @Sizes, CAST(@ColorImagesJson AS jsonb), CAST(@ColorHexJson AS jsonb), @CustomizationType, @ColorSurcharge, @NoSurchargeColors, @CustomizationPolicy, @ImageObjectPosition, @IsActive, @IsNewArrival, @IsBestSeller, @IsFeatured, @TenantId, @StoreId, @CreatedAt, @UpdatedAt)",
            new
            {
                TenantId,
                StoreId,
                product.Id,
                product.Slug,
                product.Name,
                product.Description,
                product.Price,
                SalePrice = (decimal?)null,
                Images = product.Images.ToArray(),
                product.Category,
                product.Brand,
                product.AvailableQuantity,
                product.Sku,
                Colors = product.Colors.ToArray(),
                Sizes = product.Sizes.ToArray(),
                ColorImagesJson = colorImagesJson,
                ColorHexJson = colorHexJson,
                product.CustomizationType,
                product.ColorSurcharge,
                NoSurchargeColors = product.NoSurchargeColors.ToArray(),
                product.CustomizationPolicy,
                product.ImageObjectPosition,
                product.IsActive,
                product.IsNewArrival,
                product.IsBestSeller,
                product.IsFeatured,
                product.CreatedAt,
                product.UpdatedAt
            });

        // Invalidate cache
        await InvalidateProductCacheAsync();

        if (details != null)
        {
            await ProductInventory.SetReasonAsync(_connection, null, "admin_edit");
            try
            {
                await ApplyCatalogDetailsAsync(product.Id, details);
            }
            finally
            {
                await ProductInventory.ClearReasonAsync(_connection);
            }

            product = await GetProductByIdAsync(product.Id, includeInactive: true) ?? product;
        }

        return product;
    }

    public async Task<Product?> UpdateProductAsync(
        Guid id,
        string? name = null,
        string? description = null,
        decimal? price = null,
        List<string>? images = null,
        string? category = null,
        int? availableQuantity = null,
        string? sku = null,
        bool? isActive = null,
        List<string>? colors = null,
        List<string>? sizes = null,
        Dictionary<string, string>? colorImages = null,
        Dictionary<string, string>? colorHex = null,
        string? customizationType = null,
        decimal? colorSurcharge = null,
        List<string>? noSurchargeColors = null,
        string? customizationPolicy = null,
        string? imageObjectPosition = null,
        string? brand = null,
        bool? isNewArrival = null,
        bool? isBestSeller = null,
        bool? isFeatured = null,
        ProductCatalogDetails? details = null)
    {
        var existingProduct = await _connection.QueryFirstOrDefaultAsync<Product>(
            $"SELECT {ProductSelectColumns()} FROM products WHERE id = @Id{ProductByIdScope}",
            new { Id = id, TenantId, StoreId });
        if (existingProduct == null)
        {
            return null;
        }
        HydrateProduct(existingProduct);

        var updateFields = new List<string>();
        var parameters = new DynamicParameters();
        parameters.Add("Id", id);
        parameters.Add("UpdatedAt", DateTime.UtcNow);

        if (string.IsNullOrWhiteSpace(existingProduct.Slug))
        {
            var slug = await AllocateUniqueSlugAsync(existingProduct.Name, id);
            updateFields.Add("slug = @Slug");
            parameters.Add("Slug", slug);
        }

        if (name != null)
        {
            updateFields.Add("name = @Name");
            parameters.Add("Name", name);
        }

        if (description != null)
        {
            updateFields.Add("description = @Description");
            parameters.Add("Description", description);
        }

        if (price.HasValue)
        {
            updateFields.Add("price = @Price");
            parameters.Add("Price", price.Value);
        }

        if (images != null)
        {
            updateFields.Add("images = @Images");
            parameters.Add("Images", images.ToArray());
        }

        if (category != null)
        {
            updateFields.Add("category = @Category");
            parameters.Add("Category", category);
        }

        if (brand != null)
        {
            updateFields.Add("brand = @Brand");
            parameters.Add("Brand", string.IsNullOrWhiteSpace(brand) ? null : brand.Trim());
        }

        if (availableQuantity.HasValue)
        {
            updateFields.Add("available_quantity = @AvailableQuantity");
            parameters.Add("AvailableQuantity", availableQuantity.Value);
        }

        if (sku != null)
        {
            updateFields.Add("sku = @Sku");
            parameters.Add("Sku", string.IsNullOrWhiteSpace(sku) ? null : sku.Trim());
        }

        if (isActive.HasValue)
        {
            updateFields.Add("is_active = @IsActive");
            parameters.Add("IsActive", isActive.Value);
        }

        if (colors != null)
        {
            updateFields.Add("colors = @Colors");
            parameters.Add("Colors", colors.ToArray());
        }

        if (sizes != null)
        {
            updateFields.Add("sizes = @Sizes");
            parameters.Add("Sizes", sizes.ToArray());
        }

        if (colorImages != null)
        {
            updateFields.Add("color_images = CAST(@ColorImagesJson AS jsonb)");
            parameters.Add("ColorImagesJson", Product.SerializeColorImages(colorImages));
        }

        if (colorHex != null)
        {
            updateFields.Add("color_hex = CAST(@ColorHexJson AS jsonb)");
            parameters.Add("ColorHexJson", Product.SerializeColorHex(colorHex));
        }

        if (customizationType != null)
        {
            updateFields.Add("customization_type = @CustomizationType");
            parameters.Add(
                "CustomizationType",
                string.IsNullOrWhiteSpace(customizationType) ? null : customizationType.Trim().ToLowerInvariant());
        }

        if (colorSurcharge.HasValue)
        {
            updateFields.Add("color_surcharge = @ColorSurcharge");
            parameters.Add("ColorSurcharge", colorSurcharge.Value);
        }

        if (noSurchargeColors != null)
        {
            updateFields.Add("no_surcharge_colors = @NoSurchargeColors");
            parameters.Add("NoSurchargeColors", noSurchargeColors.ToArray());
        }

        if (customizationPolicy != null)
        {
            updateFields.Add("customization_policy = @CustomizationPolicy");
            parameters.Add(
                "CustomizationPolicy",
                string.IsNullOrWhiteSpace(customizationPolicy) ? null : customizationPolicy.Trim());
        }

        if (imageObjectPosition != null)
        {
            updateFields.Add("image_object_position = @ImageObjectPosition");
            parameters.Add(
                "ImageObjectPosition",
                string.IsNullOrWhiteSpace(imageObjectPosition) ? null : imageObjectPosition.Trim());
        }

        if (isNewArrival.HasValue)
        {
            updateFields.Add("is_new_arrival = @IsNewArrival");
            parameters.Add("IsNewArrival", isNewArrival.Value);
        }

        if (isBestSeller.HasValue)
        {
            updateFields.Add("is_best_seller = @IsBestSeller");
            parameters.Add("IsBestSeller", isBestSeller.Value);
        }

        if (isFeatured.HasValue)
        {
            updateFields.Add("is_featured = @IsFeatured");
            parameters.Add("IsFeatured", isFeatured.Value);
        }

        updateFields.Add("updated_at = @UpdatedAt");

        parameters.Add("TenantId", TenantId);
        parameters.Add("StoreId", StoreId);
        var sql = $"UPDATE products SET {string.Join(", ", updateFields)} WHERE id = @Id{ProductByIdScope}";
        await ProductInventory.SetReasonAsync(_connection, null, "admin_edit");
        try
        {
            await _connection.ExecuteAsync(sql, parameters);

            if (details != null)
            {
                await ApplyCatalogDetailsAsync(id, details);
            }
        }
        finally
        {
            await ProductInventory.ClearReasonAsync(_connection);
        }

        var updatedProduct = await _connection.QueryFirstOrDefaultAsync<Product>(
            $"SELECT {ProductSelectColumns()} FROM products WHERE id = @Id{ProductByIdScope}",
            new { Id = id, TenantId, StoreId });
        HydrateProduct(updatedProduct);

        // Invalidate cache
        await InvalidateProductCacheAsync(id);

        if (availableQuantity.HasValue
            && existingProduct.AvailableQuantity <= 0
            && availableQuantity.Value > 0
            && updatedProduct != null)
        {
            try
            {
                await _stockAlerts.NotifyRestockAsync(
                    TenantId,
                    updatedProduct.Id,
                    updatedProduct.Name,
                    updatedProduct.Slug);
            }
            catch
            {
                // Restock email failures should not block product updates
            }
        }

        return updatedProduct;
    }

    public async Task<bool> DeleteProductAsync(Guid id)
    {
        if (!await ProductExistsAsync(id))
        {
            return false;
        }

        // Soft delete by setting is_active to false
        await _connection.ExecuteAsync(
            $"UPDATE products SET is_active = FALSE, updated_at = CURRENT_TIMESTAMP WHERE id = @Id{ProductByIdScope}",
            new { Id = id, TenantId, StoreId });

        // Invalidate cache
        await InvalidateProductCacheAsync(id);

        return true;
    }

    public async Task<bool> ProductExistsAsync(Guid id)
    {
        var product = await _connection.QueryFirstOrDefaultAsync<Product>(
            $"SELECT id FROM products WHERE id = @Id{ProductByIdScope}",
            new { Id = id, TenantId, StoreId });
        return product != null;
    }

    public async Task<int> BulkUpdatePricesAsync(
        List<Guid> productIds,
        decimal? price = null,
        decimal? salePrice = null,
        string? adjustmentType = null,
        decimal? adjustmentValue = null)
    {
        if (productIds == null || productIds.Count == 0)
        {
            return 0;
        }

        var updateFields = new List<string>();
        var parameters = new DynamicParameters();
        parameters.Add("UpdatedAt", DateTime.UtcNow);
        parameters.Add("ProductIds", productIds.ToArray());
        parameters.Add("TenantId", TenantId);
        parameters.Add("StoreId", StoreId);

        // Handle direct price setting
        if (price.HasValue)
        {
            updateFields.Add("price = @Price");
            parameters.Add("Price", price.Value);
        }

        // Handle sale price
        if (salePrice.HasValue)
        {
            updateFields.Add("sale_price = @SalePrice");
            parameters.Add("SalePrice", salePrice.Value);
        }
        else if (salePrice == null && updateFields.Any(f => f.Contains("sale_price")))
        {
            // Clear sale price
            updateFields.Add("sale_price = NULL");
        }

        // Handle percentage or fixed amount adjustments
        if (!string.IsNullOrEmpty(adjustmentType) && adjustmentValue.HasValue)
        {
            if (adjustmentType.ToLower() == "percentage")
            {
                if (price.HasValue)
                {
                    // Adjust the set price
                    updateFields.Remove("price = @Price");
                    updateFields.Add("price = @Price * (1 + @AdjustmentValue / 100)");
                    parameters.Add("AdjustmentValue", adjustmentValue.Value);
                }
                else
                {
                    // Adjust existing prices
                    updateFields.Add("price = price * (1 + @AdjustmentValue / 100)");
                    parameters.Add("AdjustmentValue", adjustmentValue.Value);
                }
            }
            else if (adjustmentType.ToLower() == "fixed")
            {
                if (price.HasValue)
                {
                    updateFields.Remove("price = @Price");
                    updateFields.Add("price = @Price + @AdjustmentValue");
                    parameters.Add("AdjustmentValue", adjustmentValue.Value);
                }
                else
                {
                    updateFields.Add("price = price + @AdjustmentValue");
                    parameters.Add("AdjustmentValue", adjustmentValue.Value);
                }
            }
        }

        if (updateFields.Count == 0)
        {
            return 0;
        }

        updateFields.Add("updated_at = @UpdatedAt");

        // Build SQL with IN clause for multiple product IDs
        var sql = $@"
            UPDATE products 
            SET {string.Join(", ", updateFields)} 
            WHERE id = ANY(@ProductIds){ProductListScope}";

        var rowsAffected = await _connection.ExecuteAsync(sql, parameters);

        // Invalidate cache for all affected products
        await InvalidateProductCacheAsync();

        return rowsAffected;
    }

    private async Task ApplyCatalogDetailsAsync(Guid id, ProductCatalogDetails d)
    {
        var fields = new List<string>();
        var p = new DynamicParameters();
        p.Add("Id", id);
        p.Add("TenantId", TenantId);
        p.Add("StoreId", StoreId);

        void Number(string column, string param, decimal? value)
        {
            if (!value.HasValue) return;
            fields.Add($"{column} = @{param}");
            p.Add(param, value.Value > 0 ? value.Value : (decimal?)null);
        }

        void Text(string column, string param, string? value, int max)
        {
            if (value == null) return;
            var trimmed = value.Trim();
            fields.Add($"{column} = @{param}");
            p.Add(param, trimmed.Length == 0 ? null : trimmed.Length > max ? trimmed[..max] : trimmed);
        }

        Number("cost_price", "CostPrice", d.CostPrice);
        Number("weight_kg", "WeightKg", d.WeightKg);
        Number("length_cm", "LengthCm", d.LengthCm);
        Number("width_cm", "WidthCm", d.WidthCm);
        Number("height_cm", "HeightCm", d.HeightCm);
        Text("seo_title", "SeoTitle", d.SeoTitle, 160);
        Text("seo_description", "SeoDescription", d.SeoDescription, 320);
        Text("subcategory", "Subcategory", d.Subcategory, 100);
        if (d.Barcode != null)
        {
            var barcode = d.Barcode.Trim();
            if (barcode.Length > 64)
            {
                throw new InvalidOperationException("Barcode must be 64 characters or fewer.");
            }

            if (barcode.Length > 0)
            {
                var taken = await _connection.QueryFirstOrDefaultAsync<Guid?>(
                    $"SELECT id FROM products WHERE lower(barcode) = @Barcode AND id <> @Id{ProductListScope} LIMIT 1",
                    new { Barcode = barcode.ToLowerInvariant(), Id = id, TenantId, StoreId });
                if (taken != null)
                {
                    throw new InvalidOperationException($"The barcode \"{barcode}\" is already used by another product.");
                }
            }

            fields.Add("barcode = @Barcode");
            p.Add("Barcode", barcode.Length == 0 ? null : barcode);
        }

        if (d.ClearPublishAt)
        {
            fields.Add("publish_at = NULL");
        }
        else if (d.PublishAt.HasValue)
        {
            fields.Add("publish_at = @PublishAt");
            p.Add("PublishAt", d.PublishAt.Value.ToUniversalTime());
        }

        if (!string.IsNullOrWhiteSpace(d.Slug))
        {
            var slug = ProductSlugRules.Slugify(d.Slug);
            var taken = await _connection.QueryFirstOrDefaultAsync<Guid?>(
                $"SELECT id FROM products WHERE lower(slug) = @Slug AND id <> @Id{ProductListScope} LIMIT 1",
                new { Slug = slug, Id = id, TenantId, StoreId });
            if (taken != null)
            {
                throw new InvalidOperationException($"The URL slug \"{slug}\" is already used by another product.");
            }

            fields.Add("slug = @Slug");
            p.Add("Slug", slug);
        }

        if (d.Variants != null)
        {
            var error = ProductVariantRules.Normalize(d.Variants);
            if (error != null)
            {
                throw new InvalidOperationException(error);
            }

            fields.Add("variants = CAST(@VariantsJson AS jsonb)");
            p.Add("VariantsJson", ProductVariantRules.Serialize(d.Variants));

            if (d.Variants.Count > 0)
            {
                // Variant products derive colors, sizes and total stock from their variants.
                var (colors, sizes, stock) = ProductVariantRules.RollUp(d.Variants);
                fields.Add("colors = @VariantColors");
                fields.Add("sizes = @VariantSizes");
                fields.Add("available_quantity = @VariantStock");
                p.Add("VariantColors", colors.ToArray());
                p.Add("VariantSizes", sizes.ToArray());
                p.Add("VariantStock", stock);
            }
        }

        if (fields.Count == 0)
        {
            return;
        }

        fields.Add("updated_at = @DetailsUpdatedAt");
        p.Add("DetailsUpdatedAt", DateTime.UtcNow);
        await _connection.ExecuteAsync(
            $"UPDATE products SET {string.Join(", ", fields)} WHERE id = @Id{ProductByIdScope}",
            p);
    }

    public async Task<List<ProductStockEvent>> GetStockHistoryAsync(Guid productId, int limit = 50)
    {
        var rows = await _connection.QueryAsync<ProductStockEvent>(
            @"SELECT id AS Id,
                     previous_quantity AS PreviousQuantity,
                     new_quantity AS NewQuantity,
                     delta AS Delta,
                     reason AS Reason,
                     created_at AS CreatedAt
              FROM product_stock_events
              WHERE product_id = @ProductId AND tenant_id = @TenantId
              ORDER BY created_at DESC, id DESC
              LIMIT @Limit",
            new { ProductId = productId, TenantId, Limit = Math.Clamp(limit, 1, 200) });
        return rows.ToList();
    }

    public async Task<ProductCatalogSummary> GetCatalogSummaryAsync()
    {
        var row = await _connection.QueryFirstAsync(
            $@"SELECT
                   COUNT(*)::int AS total,
                   COUNT(*) FILTER (WHERE is_active)::int AS active,
                   COUNT(*) FILTER (WHERE available_quantity > 0)::int AS in_stock,
                   COUNT(*) FILTER (WHERE available_quantity BETWEEN 1 AND {LowStockThreshold})::int AS low_stock,
                   COUNT(*) FILTER (WHERE available_quantity <= 0)::int AS out_of_stock,
                   COUNT(*) FILTER (WHERE sale_price IS NOT NULL AND sale_price > 0 AND sale_price < price)::int AS on_sale,
                   COUNT(DISTINCT LOWER(BTRIM(category)))::int AS categories
               FROM products WHERE 1=1{ProductListScope}",
            new { TenantId, StoreId });

        var categoryNames = (await _connection.QueryAsync<string>(
            $@"SELECT MIN(BTRIM(category)) FROM products
               WHERE category IS NOT NULL AND BTRIM(category) <> ''{ProductListScope}
               GROUP BY LOWER(BTRIM(category))
               ORDER BY 1",
            new { TenantId, StoreId })).ToList();

        int total = row.total, active = row.active;
        return new ProductCatalogSummary(
            total,
            active,
            total - active,
            row.in_stock,
            row.low_stock,
            row.out_of_stock,
            row.on_sale,
            row.categories,
            LowStockThreshold,
            categoryNames);
    }

    public async Task<int> BulkUpdateProductsAsync(
        List<Guid> productIds,
        bool? isActive = null,
        string? category = null,
        bool? isFeatured = null,
        bool? isNewArrival = null,
        bool? isBestSeller = null,
        int? setStock = null,
        int? adjustStock = null)
    {
        if (productIds == null || productIds.Count == 0)
        {
            return 0;
        }

        var updateFields = new List<string>();
        var parameters = new DynamicParameters();
        parameters.Add("ProductIds", productIds.ToArray());
        parameters.Add("TenantId", TenantId);
        parameters.Add("StoreId", StoreId);
        parameters.Add("UpdatedAt", DateTime.UtcNow);

        if (isActive.HasValue)
        {
            updateFields.Add("is_active = @IsActive");
            parameters.Add("IsActive", isActive.Value);
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            updateFields.Add("category = @Category");
            parameters.Add("Category", category.Trim());
        }

        if (isFeatured.HasValue)
        {
            updateFields.Add("is_featured = @IsFeatured");
            parameters.Add("IsFeatured", isFeatured.Value);
        }

        if (isNewArrival.HasValue)
        {
            updateFields.Add("is_new_arrival = @IsNewArrival");
            parameters.Add("IsNewArrival", isNewArrival.Value);
        }

        if (isBestSeller.HasValue)
        {
            updateFields.Add("is_best_seller = @IsBestSeller");
            parameters.Add("IsBestSeller", isBestSeller.Value);
        }

        if (setStock.HasValue)
        {
            updateFields.Add("available_quantity = @SetStock");
            parameters.Add("SetStock", Math.Max(0, setStock.Value));
        }
        else if (adjustStock.HasValue && adjustStock.Value != 0)
        {
            updateFields.Add("available_quantity = GREATEST(0, available_quantity + @AdjustStock)");
            parameters.Add("AdjustStock", adjustStock.Value);
        }

        if (updateFields.Count == 0)
        {
            return 0;
        }

        updateFields.Add("updated_at = @UpdatedAt");
        await ProductInventory.SetReasonAsync(_connection, null, "bulk_edit");
        int rowsAffected;
        try
        {
            rowsAffected = await _connection.ExecuteAsync(
                $"UPDATE products SET {string.Join(", ", updateFields)} WHERE id = ANY(@ProductIds){ProductListScope}",
                parameters);

            if (setStock.HasValue || (adjustStock.HasValue && adjustStock.Value != 0))
            {
                await ApplyBulkStockToVariantsAsync(productIds, setStock, adjustStock);
            }
        }
        finally
        {
            await ProductInventory.ClearReasonAsync(_connection);
        }

        await InvalidateProductCacheAsync();
        return rowsAffected;
    }

    /// <summary>
    /// Bulk stock edits on variant products: "set" gives every variant the quantity,
    /// "adjust" moves every variant by the amount (never below zero); totals are re-summed.
    /// </summary>
    private async Task ApplyBulkStockToVariantsAsync(List<Guid> productIds, int? setStock, int? adjustStock)
    {
        var rows = (await _connection.QueryAsync<VariantStockRow>(
            $"SELECT id AS Id, COALESCE(variants::text, '[]') AS VariantsJson FROM products WHERE id = ANY(@ProductIds) AND variants <> '[]'::jsonb{ProductListScope}",
            new { ProductIds = productIds.ToArray(), TenantId, StoreId })).ToList();

        foreach (var row in rows)
        {
            var variants = ProductVariantRules.Deserialize(row.VariantsJson);
            if (variants.Count == 0) continue;

            foreach (var v in variants)
            {
                v.Stock = setStock.HasValue
                    ? Math.Max(0, setStock.Value)
                    : Math.Max(0, v.Stock + (adjustStock ?? 0));
            }

            var (_, _, total) = ProductVariantRules.RollUp(variants);
            await _connection.ExecuteAsync(
                $"UPDATE products SET variants = CAST(@VariantsJson AS jsonb), available_quantity = @Total, updated_at = CURRENT_TIMESTAMP WHERE id = @Id{ProductByIdScope}",
                new { VariantsJson = ProductVariantRules.Serialize(variants), Total = total, Id = row.Id, TenantId, StoreId });
        }
    }

    public async Task UpdateSalePriceAsync(Guid productId, decimal? salePrice)
    {
        var parameters = new DynamicParameters();
        parameters.Add("Id", productId);
        parameters.Add("UpdatedAt", DateTime.UtcNow);
        parameters.Add("TenantId", TenantId);
        parameters.Add("StoreId", StoreId);

        if (salePrice.HasValue)
        {
            parameters.Add("SalePrice", salePrice.Value);
            await _connection.ExecuteAsync(@"
                UPDATE products 
                SET sale_price = @SalePrice, updated_at = @UpdatedAt 
                WHERE id = @Id AND tenant_id = @TenantId AND store_id = @StoreId AND (@SalePrice IS NULL OR @SalePrice < price)",
                parameters);
        }
        else
        {
            await _connection.ExecuteAsync(@"
                UPDATE products 
                SET sale_price = NULL, updated_at = @UpdatedAt 
                WHERE id = @Id AND tenant_id = @TenantId AND store_id = @StoreId",
                parameters);
        }

        // Invalidate cache
        await InvalidateProductCacheAsync(productId);
    }

    public async Task InvalidateProductCacheAsync(Guid? productId = null)
    {
        await BumpProductsCacheVersionAsync();
    }

    private async Task<string> GetProductsCacheVersionAsync()
    {
        var versionKey = $"{ProductCachePrefix}:{PRODUCTS_CACHE_VERSION_KEY}";
        var version = await _redisService.GetAsync(versionKey);
        if (!string.IsNullOrWhiteSpace(version))
        {
            return version;
        }

        version = Guid.NewGuid().ToString("N");
        await _redisService.SetAsync(versionKey, version);
        return version;
    }

    private async Task BumpProductsCacheVersionAsync()
    {
        var version = Guid.NewGuid().ToString("N");
        await _redisService.SetAsync($"{ProductCachePrefix}:{PRODUCTS_CACHE_VERSION_KEY}", version);
    }
}
