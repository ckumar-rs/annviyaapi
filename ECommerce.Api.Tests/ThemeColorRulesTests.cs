using ECommerce.Utils;
using Xunit;

namespace ECommerce.Api.Tests;

public class ThemeColorRulesTests
{
    [Theory]
    [InlineData("#0F766E", true)]
    [InlineData("#abc", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("red", false)]
    [InlineData("#GG0000", false)]
    public void IsSafeHex(string? color, bool expected)
    {
        Assert.Equal(expected, ThemeColorRules.IsSafeHex(color));
    }

    [Theory]
    [InlineData("ocean", true)]
    [InlineData("store-pilot", true)]
    [InlineData("Bad_Id", false)]
    [InlineData("a", false)]
    public void IsValidThemeId(string? id, bool expected)
    {
        Assert.Equal(expected, ThemeColorRules.IsValidThemeId(id));
    }
}
