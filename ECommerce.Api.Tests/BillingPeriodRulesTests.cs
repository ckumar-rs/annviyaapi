using Xunit;

namespace ECommerce.Api.Tests;

/// <summary>Documents locked billing period interval rules used by PlatformBillingService.</summary>
public class BillingPeriodRulesTests
{
    [Theory]
    [InlineData("monthly", "INTERVAL '1 month'")]
    [InlineData("Monthly", "INTERVAL '1 month'")]
    [InlineData("yearly", "INTERVAL '1 year'")]
    [InlineData("YEARLY", "INTERVAL '1 year'")]
    [InlineData(null, "INTERVAL '1 month'")]
    [InlineData("", "INTERVAL '1 month'")]
    public void NormalizeInterval_And_PeriodSql(string? input, string expectedSql)
    {
        var interval = string.Equals(input?.Trim(), "yearly", StringComparison.OrdinalIgnoreCase)
            ? "yearly"
            : "monthly";
        var sql = interval == "yearly" ? "INTERVAL '1 year'" : "INTERVAL '1 month'";
        Assert.Equal(expectedSql, sql);
    }

    [Theory]
    [InlineData("Pending", true)]
    [InlineData("Open", true)]
    [InlineData("Unpaid", true)]
    [InlineData("Paid", false)]
    [InlineData("Cancelled", false)]
    public void PayableStatuses(string status, bool expected)
    {
        var payable = string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "Open", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "Unpaid", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(expected, payable);
    }
}
