using ECommerce.Models;

namespace ECommerce.Services;

public interface IProductService
{
    Task<List<Product>> GetAllProductsAsync(
        string? category = null,
        string? search = null,
        decimal? minPrice = null,
        decimal? maxPrice = null,
        string? statusFilter = null,
        bool activeOnly = true,
        string? subcategory = null,
        bool hideDisabledCategories = true);
    
    Task<(List<Product> Products, int TotalCount)> GetAllProductsPaginatedAsync(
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
        bool hideDisabledCategories = true);

    Task<ProductCatalogSummary> GetCatalogSummaryAsync();

    Task<int> BulkUpdateProductsAsync(
        List<Guid> productIds,
        bool? isActive = null,
        string? category = null,
        bool? isFeatured = null,
        bool? isNewArrival = null,
        bool? isBestSeller = null,
        int? setStock = null,
        int? adjustStock = null);
    
    Task<List<Product>> GetNewArrivalsAsync(int limit = 50);
    
    Task<List<Product>> GetBestSellersAsync(int limit = 50);
    
    Task<Product?> GetProductByIdAsync(Guid id, bool includeInactive = false);

    Task<Product?> GetProductBySlugAsync(string slug, bool includeInactive = false);

    Task BackfillMissingSlugsAsync();
    
    Task<Product> CreateProductAsync(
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
        ProductCatalogDetails? details = null);
    
    Task<Product?> UpdateProductAsync(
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
        ProductCatalogDetails? details = null);

    Task<List<ProductStockEvent>> GetStockHistoryAsync(Guid productId, int limit = 50);
    
    Task<bool> DeleteProductAsync(Guid id);
    
    Task<bool> ProductExistsAsync(Guid id);
    
    Task InvalidateProductCacheAsync(Guid? productId = null);
    
    Task<int> BulkUpdatePricesAsync(
        List<Guid> productIds,
        decimal? price = null,
        decimal? salePrice = null,
        string? adjustmentType = null,
        decimal? adjustmentValue = null);
    
    Task UpdateSalePriceAsync(Guid productId, decimal? salePrice);
}

/// <summary>
/// Optional catalog fields edited from the product admin. Null properties are left unchanged;
/// empty strings / zero-or-less numbers clear the stored value.
/// </summary>
public class ProductCatalogDetails
{
    public decimal? CostPrice { get; set; }
    public decimal? WeightKg { get; set; }
    public decimal? LengthCm { get; set; }
    public decimal? WidthCm { get; set; }
    public decimal? HeightCm { get; set; }
    public string? SeoTitle { get; set; }
    public string? SeoDescription { get; set; }
    /// <summary>New URL slug; blank keeps the current slug.</summary>
    public string? Slug { get; set; }
    public DateTime? PublishAt { get; set; }
    public bool ClearPublishAt { get; set; }
    /// <summary>Full replacement variant list; empty list removes variants.</summary>
    public List<ECommerce.Models.ProductVariant>? Variants { get; set; }
    /// <summary>Product barcode; empty string clears it.</summary>
    public string? Barcode { get; set; }
    /// <summary>Optional subcategory; empty string clears it.</summary>
    public string? Subcategory { get; set; }
}

public class ProductStockEvent
{
    public long Id { get; set; }
    public int PreviousQuantity { get; set; }
    public int NewQuantity { get; set; }
    public int Delta { get; set; }
    public string Reason { get; set; } = "system";
    public DateTime CreatedAt { get; set; }
}

public record ProductCatalogSummary(
    int Total,
    int Active,
    int Inactive,
    int InStock,
    int LowStock,
    int OutOfStock,
    int OnSale,
    int Categories,
    int LowStockThreshold,
    List<string> CategoryNames);
