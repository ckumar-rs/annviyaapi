using ECommerce.Utils;
using Xunit;

namespace ECommerce.Api.Tests;

public class ChatOrderChannelsTests
{
    [Theory]
    [InlineData("facebook", "messenger")]
    [InlineData("FB", "messenger")]
    [InlineData("instagram", "instagram")]
    [InlineData("ig", "instagram")]
    [InlineData(null, "whatsapp")]
    public void Channel_Names_Are_Normalized(string? input, string expected)
    {
        Assert.Equal(expected, ChatOrderChannels.Normalize(input));
    }

    [Fact]
    public void Social_Channels_Need_A_Collected_Phone()
    {
        Assert.True(ChatOrderChannels.IsSocial("messenger"));
        Assert.True(ChatOrderChannels.IsSocial("instagram"));
        Assert.False(ChatOrderChannels.IsSocial("whatsapp"));
    }

    [Fact]
    public void Placeholder_Email_Uses_Channel_Prefix()
    {
        Assert.Equal("fb.123@messenger.tillwise.local", ChatOrderChannels.PlaceholderEmail("messenger", "123"));
        Assert.Equal("ig.456@instagram.tillwise.local", ChatOrderChannels.PlaceholderEmail("instagram", "456"));
    }
}
