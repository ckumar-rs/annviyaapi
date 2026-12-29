using ECommerce.Models;

namespace ECommerce.DTOs;

public record CreateProductRequest(
    string Name,
    string Description,
    decimal Price,
    decimal? SalePrice,
    string ImageUrl,
    string Category,
    int Stock,
    List<string>? Images = null,
    List<string>? Colors = null,
    List<string>? Sizes = null,
    Dictionary<string, string>? ColorImages = null,
    Dictionary<string, string>? ColorHex = null,
    string? CustomizationType = null,
    decimal ColorSurcharge = 0,
    List<string>? NoSurchargeColors = null,
    string? CustomizationPolicy = null,
    string? ImageObjectPosition = null,
    string? Brand = null,
    bool IsNewArrival = false,
    bool IsBestSeller = false,
    bool IsFeatured = false,
    bool IsActive = true,
    string? Sku = null,
    string? Barcode = null,
    decimal? CostPrice = null,
    decimal? WeightKg = null,
    decimal? LengthCm = null,
    decimal? WidthCm = null,
    decimal? HeightCm = null,
    string? SeoTitle = null,
    string? SeoDescription = null,
    DateTime? PublishAt = null,
    List<ProductVariant>? Variants = null,
    string? Subcategory = null);

public record UpdateProductRequest(
    string? Name,
    string? Description,
    decimal? Price,
    decimal? SalePrice,
    string? ImageUrl,
    string? Category,
    int? Stock,
    List<string>? Images = null,
    List<string>? Colors = null,
    List<string>? Sizes = null,
    Dictionary<string, string>? ColorImages = null,
    Dictionary<string, string>? ColorHex = null,
    string? CustomizationType = null,
    decimal? ColorSurcharge = null,
    List<string>? NoSurchargeColors = null,
    string? CustomizationPolicy = null,
    string? ImageObjectPosition = null,
    string? Brand = null,
    bool ClearSalePrice = false,
    bool? IsNewArrival = null,
    bool? IsBestSeller = null,
    bool? IsFeatured = null,
    bool? IsActive = null,
    string? Sku = null,
    string? Barcode = null,
    decimal? CostPrice = null,
    decimal? WeightKg = null,
    decimal? LengthCm = null,
    decimal? WidthCm = null,
    decimal? HeightCm = null,
    string? SeoTitle = null,
    string? SeoDescription = null,
    string? Slug = null,
    DateTime? PublishAt = null,
    bool ClearPublishAt = false,
    List<ProductVariant>? Variants = null,
    string? Subcategory = null);

public record BulkProductUpdateRequest(
    List<Guid> ProductIds,
    bool? IsActive = null,
    string? Category = null,
    bool? IsFeatured = null,
    bool? IsNewArrival = null,
    bool? IsBestSeller = null,
    int? SetStock = null,
    int? AdjustStock = null);

public record BulkPriceUpdateRequest(
    List<Guid> ProductIds,
    decimal? Price = null,
    decimal? SalePrice = null,
    string? AdjustmentType = null, // "percentage" or "fixed"
    decimal? AdjustmentValue = null);

public record UpdatePriceRequest(
    decimal? Price = null,
    decimal? SalePrice = null,
    bool ClearSalePrice = false);

public record ProductsResponse
{
    public List<Product> Products { get; init; } = new();
    public int TotalCount { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalPages { get; init; }
}
