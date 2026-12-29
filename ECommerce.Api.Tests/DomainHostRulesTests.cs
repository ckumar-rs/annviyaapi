using ECommerce.Utils;
using Xunit;

namespace ECommerce.Api.Tests;

public class DomainHostRulesTests
{
    [Theory]
    [InlineData("Shop.Example.COM.", "shop.example.com")]
    [InlineData("  localhost  ", "localhost")]
    public void Normalize_trims_and_lowercases(string input, string expected)
    {
        Assert.Equal(expected, DomainHostRules.Normalize(input));
    }

    [Theory]
    [InlineData("shop.example.com", true)]
    [InlineData("localhost", true)]
    [InlineData("fashion.localhost", true)]
    [InlineData("not a host", false)]
    [InlineData("-bad.com", false)]
    public void IsValid_checks_hostname_shape(string host, bool expected)
    {
        Assert.Equal(expected, DomainHostRules.IsValid(DomainHostRules.Normalize(host)));
    }

    [Fact]
    public void ChallengeHost_prefixes_storepilot()
    {
        Assert.Equal("_storepilot.shop.example.com", DomainHostRules.ChallengeHost("shop.example.com"));
    }
}
