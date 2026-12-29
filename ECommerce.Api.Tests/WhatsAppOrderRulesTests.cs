using ECommerce.Utils;
using Xunit;

namespace ECommerce.Api.Tests;

public class WhatsAppOrderRulesTests
{
    [Theory]
    [InlineData("hi")]
    [InlineData("HELP")]
    [InlineData(" menu ")]
    public void Menu_Commands_Are_Recognized(string text)
    {
        Assert.True(WhatsAppOrderRules.IsMenu(text));
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("50", 50)]
    public void Quantity_Accepts_Store_Bounds(string text, int expected)
    {
        Assert.True(WhatsAppOrderRules.TryParseQuantity(text, out var qty));
        Assert.Equal(expected, qty);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("51")]
    [InlineData("two")]
    public void Quantity_Rejects_Invalid_Values(string text)
    {
        Assert.False(WhatsAppOrderRules.TryParseQuantity(text, out _));
    }

    [Fact]
    public void Full_Address_Splits_Indian_Comma_Line()
    {
        Assert.True(WhatsAppOrderRules.TryParseFullAddress(
            "12 MG Road, Hyderabad, Telangana, 500001",
            out var line1,
            out var city,
            out var state,
            out var postal));
        Assert.Equal("12 MG Road", line1);
        Assert.Equal("Hyderabad", city);
        Assert.Equal("Telangana", state);
        Assert.Equal("500001", postal);
    }

    [Fact]
    public void Placeholder_Email_Uses_Phone_Digits()
    {
        var email = WhatsAppOrderRules.PlaceholderEmail("+91 98765 43210");
        Assert.Equal("wa.919876543210@whatsapp.tillwise.local", email);
    }

    [Fact]
    public void Track_Command_Reads_Order_Code()
    {
        Assert.True(WhatsAppOrderRules.TryParseTrack("TRACK TW-1001", out var code));
        Assert.Equal("TW-1001", code);
    }

    [Fact]
    public void List_Index_Is_One_Based()
    {
        Assert.True(WhatsAppOrderRules.TryParseListIndex("2", 5, out var index));
        Assert.Equal(1, index);
        Assert.False(WhatsAppOrderRules.TryParseListIndex("6", 5, out _));
    }
}
