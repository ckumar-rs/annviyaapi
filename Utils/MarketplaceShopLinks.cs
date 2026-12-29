namespace ECommerce.Utils;

/// <summary>Public shop destinations for Amazon, Flipkart, Zepto, and Meesho.</summary>
public static class MarketplaceShopLinks
{
    public const string SearchQuery = "Annviya";

    public static readonly MarketplaceShopDefault Amazon = new(
        "amazon",
        "Amazon",
        "https://www.amazon.in/s?k=Annviya",
        new[] { "amazon.in", "amazon.com", "amzn.in", "amzn.to" });

    public static readonly MarketplaceShopDefault Flipkart = new(
        "flipkart",
        "Flipkart",
        "https://www.flipkart.com/search?q=Annviya",
        new[] { "flipkart.com" });

    public static readonly MarketplaceShopDefault Zepto = new(
        "zepto",
        "Zepto",
        "https://www.zeptonow.com/search?query=Annviya",
        new[] { "zeptonow.com", "zepto.com" });

    public static readonly MarketplaceShopDefault Meesho = new(
        "meesho",
        "Meesho",
        "https://www.meesho.com/search?q=Annviya",
        new[] { "meesho.com" });

    public static IReadOnlyList<MarketplaceShopDefault> All { get; } =
        new[] { Amazon, Flipkart, Zepto, Meesho };

    public static string Resolve(MarketplaceShopDefault marketplace, string? storedUrl)
    {
        return TryNormalize(marketplace, storedUrl, out var href) ? href : marketplace.DefaultHref;
    }

    public static bool TryNormalize(MarketplaceShopDefault marketplace, string? raw, out string href)
    {
        href = string.Empty;
        var value = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var host = uri.Host.Trim().TrimEnd('.').ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        if (!marketplace.Hosts.Any(allowed => host == allowed || host.EndsWith("." + allowed, StringComparison.Ordinal)))
        {
            return false;
        }

        href = uri.ToString();
        return true;
    }
}

public sealed record MarketplaceShopDefault(
    string Id,
    string Label,
    string DefaultHref,
    IReadOnlyList<string> Hosts);
