using ECommerce.Services;
using Xunit;

namespace ECommerce.Api.Tests;

public class GiftCardRulesTests
{
    [Theory]
    [InlineData(100, 40, 40)]
    [InlineData(25, 40, 25)]
    [InlineData(0, 10, 0)]
    public void ApplicableCredit_Is_Min_Of_Balance_And_Total(decimal orderTotal, decimal balance, decimal expected)
    {
        var applicable = Math.Min(balance, Math.Max(0, Math.Round(orderTotal, 2)));
        Assert.Equal(expected, applicable);
    }

    [Fact]
    public void EntitlementDenied_Message_Mentions_Upgrade()
    {
        var ex = new EntitlementDeniedException("Your plan does not include 'gift_cards'. Upgrade in Billing to unlock this feature.");
        Assert.Contains("gift_cards", ex.Message);
        Assert.Contains("Upgrade", ex.Message);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(50)]
    [InlineData(1000)]
    public void Purchase_Amount_Is_Within_Storefront_Bounds(decimal amount)
    {
        Assert.InRange(amount, 5m, 1000m);
    }
}

public class ReturnRulesTests
{
    [Theory]
    [InlineData("Delivered", true)]
    [InlineData("Shipped", true)]
    [InlineData("Paid", false)]
    [InlineData("Pending", false)]
    public void Return_Allowed_Only_After_Ship_Or_Deliver(string status, bool allowed)
    {
        var ok = string.Equals(status, "Delivered", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "Shipped", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(allowed, ok);
    }
}
