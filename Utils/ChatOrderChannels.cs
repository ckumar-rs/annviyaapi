namespace ECommerce.Utils;

/// <summary>Chat channels that can place the same COD order as WhatsApp.</summary>
public static class ChatOrderChannels
{
    public const string WhatsApp = "whatsapp";
    public const string Messenger = "messenger";
    public const string Instagram = "instagram";

    public static string Normalize(string? channel)
    {
        var value = (channel ?? string.Empty).Trim().ToLowerInvariant();
        return value switch
        {
            "facebook" or "fb" or "messenger" => Messenger,
            "instagram" or "ig" => Instagram,
            _ => WhatsApp,
        };
    }

    public static bool IsSocial(string? channel)
    {
        var value = Normalize(channel);
        return value is Messenger or Instagram;
    }

    public static string FromMetaObject(string? metaObject)
    {
        var value = (metaObject ?? string.Empty).Trim().ToLowerInvariant();
        return value == "instagram" ? Instagram : Messenger;
    }

    public static string CustomerLabel(string? channel) =>
        Normalize(channel) switch
        {
            Messenger => "Messenger customer",
            Instagram => "Instagram customer",
            _ => "WhatsApp customer",
        };

    public static string PlaceholderEmail(string? channel, string senderId)
    {
        var digits = WhatsAppOrderRules.DigitsOnly(senderId);
        if (string.IsNullOrEmpty(digits))
        {
            digits = "unknown";
        }

        return Normalize(channel) switch
        {
            Messenger => $"fb.{digits}@messenger.tillwise.local",
            Instagram => $"ig.{digits}@instagram.tillwise.local",
            _ => WhatsAppOrderRules.PlaceholderEmail(senderId),
        };
    }
}
