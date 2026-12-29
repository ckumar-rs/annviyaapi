using System.Text.RegularExpressions;

namespace ECommerce.Utils;

/// <summary>Public click-to-chat URLs for WhatsApp, Messenger, and Instagram.</summary>
public static class ChatOrderLinks
{
    public const string Greeting = "Hi Annviya, I want to order";

    private static readonly Regex HandlePattern = new(
        "^[A-Za-z0-9._-]{2,64}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WebsiteSocialSender = new(
        "^web-(messenger|instagram)-[A-Za-z0-9-]{8,40}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string? WhatsAppHref(string? phone)
    {
        var digits = WhatsAppOrderRules.DigitsOnly(phone);
        if (digits.Length < 10)
        {
            return null;
        }

        return $"https://wa.me/{digits}?text={Uri.EscapeDataString(Greeting)}";
    }

    public static string? MessengerHref(string? pageUsername, string? pageId)
    {
        var handle = NormalizeHandle(pageUsername) ?? NormalizeHandle(pageId);
        if (handle is null)
        {
            return null;
        }

        return $"https://m.me/{handle}?text={Uri.EscapeDataString(Greeting)}";
    }

    public static string? InstagramHref(string? username)
    {
        var handle = NormalizeHandle(username);
        return handle is null ? null : $"https://ig.me/m/{handle}";
    }

    public static string? NormalizeHandle(string? value)
    {
        var handle = (value ?? string.Empty).Trim().TrimStart('@');
        if (handle.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || handle.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(handle, UriKind.Absolute, out var uri))
            {
                return null;
            }

            handle = uri.AbsolutePath.Trim('/').Split('/').LastOrDefault() ?? string.Empty;
        }

        return HandlePattern.IsMatch(handle) ? handle : null;
    }

    public static bool IsWebsiteSocialSender(string? channel, string? from)
    {
        var sender = (from ?? string.Empty).Trim();
        if (!WebsiteSocialSender.IsMatch(sender))
        {
            return false;
        }

        var expected = ChatOrderChannels.Normalize(channel);
        return sender.StartsWith($"web-{expected}-", StringComparison.Ordinal);
    }
}
