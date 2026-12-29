using System.Text.Json;
using System.Text.Json.Serialization;

namespace ECommerce.Models;

public class Product
{
    public const string CustomizationWristband = "wristband";

    public Guid Id { get; set; }
    /// <summary>Public storefront URL segment (e.g. streamer-towel).</summary>
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public decimal? SalePrice { get; set; }
    public List<string> Images { get; set; } = new();
    public int AvailableQuantity { get; set; }
    public string Category { get; set; } = string.Empty;
    /// <summary>Optional child category, e.g. Plates under Disposable Items.</summary>
    public string? Subcategory { get; set; }
    /// <summary>Optional merchant brand / maker shown on PLP facets and PDP.</summary>
    public string? Brand { get; set; }
    public string? Sku { get; set; }
    /// <summary>Scannable barcode (UPC/EAN/GTIN). Used at receive and returns.</summary>
    public string? Barcode { get; set; }
    /// <summary>Published review average (1–5); 0 when none.</summary>
    public double AverageRating { get; set; }
    /// <summary>Published review count.</summary>
    public int ReviewCount { get; set; }
    public List<string> Colors { get; set; } = new();
    public List<string> Sizes { get; set; } = new();
    /// <summary>Map of color name → image URL (e.g. Black → https://...).</summary>
    public Dictionary<string, string> ColorImages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Dapper maps color_images JSONB text (alias ImageMapJson). Not a prefix of ColorImages.</summary>
    [JsonIgnore]
    public string? ImageMapJson { get; set; }
    /// <summary>Legacy alias for writes / older cache payloads.</summary>
    [JsonIgnore]
    public string? ColorImagesJson
    {
        get => ImageMapJson;
        set => ImageMapJson = value;
    }
    /// <summary>Map of color name → hex (#RRGGBB) stored in DB JSON — storefront displays this only.</summary>
    public Dictionary<string, string> ColorHex { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Dapper maps color_hex JSONB text (alias HexMapJson). Not a prefix of ColorHex.</summary>
    [JsonIgnore]
    public string? HexMapJson { get; set; }
    /// <summary>Legacy alias for writes / older cache payloads.</summary>
    [JsonIgnore]
    public string? ColorHexJson
    {
        get => HexMapJson;
        set => HexMapJson = value;
    }
    /// <summary>null or "wristband".</summary>
    public string? CustomizationType { get; set; }
    /// <summary>Added to unit price when band color is not in NoSurchargeColors (wristbands).</summary>
    public decimal ColorSurcharge { get; set; }
    /// <summary>Band colors that do not incur ColorSurcharge (admin-configured).</summary>
    public List<string> NoSurchargeColors { get; set; } = new();
    /// <summary>Storefront copy for customization pricing, lead times, etc.</summary>
    public string? CustomizationPolicy { get; set; }
    /// <summary>CSS object-position for product image on PDP (e.g. center 88%).</summary>
    public string? ImageObjectPosition { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsNewArrival { get; set; }
    public bool IsBestSeller { get; set; }
    public bool IsFeatured { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Merchant cost per unit (admin only; stripped from public responses).</summary>
    public decimal? CostPrice { get; set; }
    /// <summary>Shipping weight in kilograms.</summary>
    public decimal? WeightKg { get; set; }
    public decimal? LengthCm { get; set; }
    public decimal? WidthCm { get; set; }
    public decimal? HeightCm { get; set; }
    /// <summary>Search-engine title override; storefront falls back to the product name.</summary>
    public string? SeoTitle { get; set; }
    /// <summary>Search-engine description override; storefront falls back to the product description.</summary>
    public string? SeoDescription { get; set; }
    /// <summary>When set in the future, the product stays hidden on the storefront until this time.</summary>
    public DateTime? PublishAt { get; set; }
    /// <summary>Per-combination price, stock and SKU. Empty when the product has no variants.</summary>
    public List<ProductVariant> Variants { get; set; } = new();
    /// <summary>Dapper maps variants JSONB text.</summary>
    [JsonIgnore]
    public string? VariantsJson { get; set; }

    public void HydrateColorImages()
    {
        HydrateVariants();
        // Only overwrite when JSON text is present — Redis cache omits [JsonIgnore] *Json fields
        // and would otherwise wipe maps that already deserialized from PascalCase dict props.
        var imagesJson = ImageMapJson ?? ColorImagesJson;
        if (!string.IsNullOrWhiteSpace(imagesJson))
        {
            ColorImages = DeserializeStringMap(imagesJson);
        }
        var hexJson = HexMapJson ?? ColorHexJson;
        if (!string.IsNullOrWhiteSpace(hexJson))
        {
            ColorHex = DeserializeStringMap(hexJson);
        }
    }

    private static Dictionary<string, string> DeserializeStringMap(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                         ?? new Dictionary<string, string>();
            return new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void HydrateVariants()
    {
        if (VariantsJson != null)
        {
            Variants = ProductVariantRules.Deserialize(VariantsJson);
        }
    }

    /// <summary>Remove merchant-only fields before returning a product to shoppers.</summary>
    public void StripAdminFields()
    {
        CostPrice = null;
    }

    public string ResolveImageForColor(string? color)
    {
        if (!string.IsNullOrWhiteSpace(color)
            && ColorImages.TryGetValue(color.Trim(), out var url)
            && !string.IsNullOrWhiteSpace(url))
        {
            return url;
        }

        return ImageUrl;
    }

    public static string? SerializeColorImages(Dictionary<string, string>? colorImages)
        => SerializeStringMap(colorImages);

    public static string? SerializeColorHex(Dictionary<string, string>? colorHex)
        => SerializeStringMap(colorHex);

    private static string SerializeStringMap(Dictionary<string, string>? map)
    {
        if (map == null || map.Count == 0)
        {
            return "{}";
        }

        return JsonSerializer.Serialize(map);
    }
    
    // Computed property for display price
    public decimal DisplayPrice => SalePrice ?? Price;
    
    // Computed property for discount percentage
    public decimal? DiscountPercentage => SalePrice.HasValue && SalePrice < Price
        ? Math.Round(((Price - SalePrice.Value) / Price) * 100, 0)
        : null;

    // Legacy property for backward compatibility
    public string ImageUrl
    {
        get => Images.FirstOrDefault() ?? string.Empty;
        set
        {
            if (!string.IsNullOrEmpty(value) && !Images.Contains(value))
            {
                Images = new List<string> { value };
            }
        }
    }

    // Legacy property for backward compatibility
    public int Stock
    {
        get => AvailableQuantity;
        set => AvailableQuantity = value;
    }
}
