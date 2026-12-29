using System.Text.Json;
using System.Text.Json.Serialization;

namespace ECommerce.Models;

/// <summary>
/// One purchasable combination of a product's options (e.g. Black / M) with its own
/// price, stock and SKU. Products without variants keep product-level price and stock.
/// </summary>
public class ProductVariant
{
    public string Id { get; set; } = string.Empty;
    public string? Color { get; set; }
    public string? Size { get; set; }
    public string? Sku { get; set; }
    public string? Barcode { get; set; }
    /// <summary>Regular price override; null inherits the product price.</summary>
    public decimal? Price { get; set; }
    /// <summary>Sale price override; null inherits the product sale price.</summary>
    public decimal? SalePrice { get; set; }
    public int Stock { get; set; }
    public bool IsActive { get; set; } = true;

    public string Label =>
        string.Join(" / ", new[] { Color, Size }.Where(v => !string.IsNullOrWhiteSpace(v)));
}

public static class ProductVariantRules
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static List<ProductVariant> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "[]")
        {
            return new List<ProductVariant>();
        }

        try
        {
            return JsonSerializer.Deserialize<List<ProductVariant>>(json, JsonOptions) ?? new List<ProductVariant>();
        }
        catch
        {
            return new List<ProductVariant>();
        }
    }

    public static string Serialize(IEnumerable<ProductVariant>? variants) =>
        JsonSerializer.Serialize(variants ?? Enumerable.Empty<ProductVariant>(), JsonOptions);

    public static bool HasVariants(Product product) => product.Variants.Count > 0;

    private static bool Same(string? a, string? b) =>
        string.Equals((a ?? string.Empty).Trim(), (b ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Active variant matching the shopper's color and size, or null.</summary>
    public static ProductVariant? Find(Product product, string? color, string? size)
    {
        if (product.Variants.Count == 0)
        {
            return null;
        }

        return product.Variants.FirstOrDefault(v => v.IsActive && Same(v.Color, color) && Same(v.Size, size));
    }

    /// <summary>Units a shopper can buy for this selection (variant stock when the product has variants).</summary>
    public static int AvailableFor(Product product, string? color, string? size)
    {
        if (!HasVariants(product))
        {
            return product.AvailableQuantity;
        }

        return Find(product, color, size)?.Stock ?? 0;
    }

    /// <summary>Regular and sale price for this selection, applying variant overrides.</summary>
    public static (decimal Price, decimal? SalePrice) EffectivePrices(Product product, string? color, string? size)
    {
        var variant = Find(product, color, size);
        if (variant == null)
        {
            return (product.Price, product.SalePrice);
        }

        var price = variant.Price ?? product.Price;
        var sale = variant.SalePrice ?? (variant.Price == null ? product.SalePrice : null);
        if (sale.HasValue && (sale.Value <= 0 || sale.Value >= price))
        {
            sale = null;
        }

        return (price, sale);
    }

    /// <summary>
    /// Validate and normalize an admin-submitted variant list. Returns an error message or null.
    /// </summary>
    public static string? Normalize(List<ProductVariant> variants)
    {
        if (variants.Count > 250)
        {
            return "A product can have at most 250 variants.";
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var barcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in variants)
        {
            v.Id = string.IsNullOrWhiteSpace(v.Id) ? Guid.NewGuid().ToString("N") : v.Id.Trim();
            v.Color = string.IsNullOrWhiteSpace(v.Color) ? null : v.Color.Trim();
            v.Size = string.IsNullOrWhiteSpace(v.Size) ? null : v.Size.Trim();
            v.Sku = string.IsNullOrWhiteSpace(v.Sku) ? null : v.Sku.Trim();
            v.Barcode = string.IsNullOrWhiteSpace(v.Barcode) ? null : v.Barcode.Trim();

            if (v.Color == null && v.Size == null)
            {
                return "Each variant needs a color or a size.";
            }

            if (!seen.Add($"{v.Color}|{v.Size}"))
            {
                return $"Duplicate variant: {v.Label}.";
            }

            if (v.Sku != null && !skus.Add(v.Sku))
            {
                return $"Duplicate variant SKU: {v.Sku}.";
            }

            if (v.Barcode != null && v.Barcode.Length > 64)
            {
                return $"Variant {v.Label}: barcode must be 64 characters or fewer.";
            }

            if (v.Barcode != null && !barcodes.Add(v.Barcode))
            {
                return $"Duplicate variant barcode: {v.Barcode}.";
            }

            if (v.Price is <= 0)
            {
                return $"Variant {v.Label}: price must be above 0.";
            }

            if (v.SalePrice.HasValue)
            {
                if (v.Price == null)
                {
                    return $"Variant {v.Label}: set a variant price before a variant sale price.";
                }

                if (v.SalePrice <= 0 || v.SalePrice >= v.Price)
                {
                    return $"Variant {v.Label}: sale price must be above 0 and below its price.";
                }
            }

            if (v.Stock < 0)
            {
                return $"Variant {v.Label}: stock cannot be negative.";
            }
        }

        return null;
    }

    /// <summary>Product-level colors, sizes and stock derived from its variants.</summary>
    public static (List<string> Colors, List<string> Sizes, int Stock) RollUp(List<ProductVariant> variants)
    {
        var active = variants.Where(v => v.IsActive).ToList();
        var colors = active.Where(v => v.Color != null).Select(v => v.Color!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sizes = active.Where(v => v.Size != null).Select(v => v.Size!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (colors, sizes, active.Sum(v => v.Stock));
    }
}
