using ECommerce.Utils;
using Xunit;

namespace ECommerce.Api.Tests;

public class MarketplaceShopLinksTests
{
    [Fact]
    public void Empty_Url_Uses_Brand_Search()
    {
        Assert.Equal(
            "https://www.amazon.in/s?k=Annviya",
            MarketplaceShopLinks.Resolve(MarketplaceShopLinks.Amazon, null));
    }

    [Fact]
    public void Official_Amazon_Store_Url_Is_Accepted()
    {
        Assert.True(MarketplaceShopLinks.TryNormalize(
            MarketplaceShopLinks.Amazon,
            "https://www.amazon.in/stores/Annviya/page/ABC",
            out var href));
        Assert.Contains("amazon.in", href);
    }

    [Theory]
    [InlineData("https://evil.example/amazon")]
    [InlineData("http://www.amazon.in/s?k=Annviya")]
    [InlineData("https://www.flipkart.com/search?q=Annviya")]
    public void Amazon_Rejects_Foreign_Or_Insecure_Urls(string url)
    {
        Assert.False(MarketplaceShopLinks.TryNormalize(MarketplaceShopLinks.Amazon, url, out _));
    }
}
