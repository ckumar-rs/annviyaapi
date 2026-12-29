using ECommerce.Utils;
using Xunit;

namespace ECommerce.Api.Tests;

public class ChatOrderLinksTests
{
    [Fact]
    public void WhatsApp_Href_Uses_Digits_And_Greeting()
    {
        var href = ChatOrderLinks.WhatsAppHref("+91 99999 99999");
        Assert.Equal(
            "https://wa.me/919999999999?text=Hi%20Annviya%2C%20I%20want%20to%20order",
            href);
    }

    [Fact]
    public void Messenger_Href_Prefers_Page_Username()
    {
        Assert.Equal(
            "https://m.me/annviya.rice?text=Hi%20Annviya%2C%20I%20want%20to%20order",
            ChatOrderLinks.MessengerHref("@annviya.rice", "123456"));
    }

    [Fact]
    public void Instagram_Href_Uses_Username()
    {
        Assert.Equal("https://ig.me/m/annviya", ChatOrderLinks.InstagramHref("https://instagram.com/annviya"));
    }

    [Theory]
    [InlineData("instagram", "web-instagram-abc12345", true)]
    [InlineData("facebook", "web-messenger-abc12345", true)]
    [InlineData("instagram", "17841400000000000", false)]
    [InlineData("instagram", "web-messenger-abc12345", false)]
    public void Website_Social_Senders_Stay_On_Their_Channel(string channel, string from, bool expected)
    {
        Assert.Equal(expected, ChatOrderLinks.IsWebsiteSocialSender(channel, from));
    }
}
