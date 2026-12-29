using System.Globalization;
using System.Text.RegularExpressions;

namespace ECommerce.Utils;

/// <summary>Pure helpers for WhatsApp order chat parsing.</summary>
public static class WhatsAppOrderRules
{
    public const string PlaceholderEmailDomain = "whatsapp.tillwise.local";

    private static readonly HashSet<string> MenuCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "hi", "hello", "hey", "menu", "help", "start", "namaste",
    };

    public static string NormalizeCommand(string? text) =>
        (text ?? string.Empty).Trim();

    public static bool IsMenu(string? text) => MenuCommands.Contains(NormalizeCommand(text));

    public static bool IsCart(string? text) =>
        NormalizeCommand(text) is var t && (t.Equals("cart", StringComparison.OrdinalIgnoreCase)
            || t.Equals("bag", StringComparison.OrdinalIgnoreCase));

    public static bool IsCheckout(string? text) =>
        NormalizeCommand(text) is var t && (t.Equals("checkout", StringComparison.OrdinalIgnoreCase)
            || t.Equals("order", StringComparison.OrdinalIgnoreCase)
            || t.Equals("buy", StringComparison.OrdinalIgnoreCase));

    public static bool IsCancel(string? text) =>
        NormalizeCommand(text) is var t && (t.Equals("cancel", StringComparison.OrdinalIgnoreCase)
            || t.Equals("stop", StringComparison.OrdinalIgnoreCase)
            || t.Equals("reset", StringComparison.OrdinalIgnoreCase));

    public static bool IsSkip(string? text) =>
        NormalizeCommand(text) is var t && (t.Equals("skip", StringComparison.OrdinalIgnoreCase)
            || t.Equals("no", StringComparison.OrdinalIgnoreCase)
            || t.Equals("none", StringComparison.OrdinalIgnoreCase));

    public static bool IsConfirm(string? text) =>
        NormalizeCommand(text) is var t && (t.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || t.Equals("y", StringComparison.OrdinalIgnoreCase)
            || t.Equals("confirm", StringComparison.OrdinalIgnoreCase)
            || t.Equals("ok", StringComparison.OrdinalIgnoreCase)
            || t.Equals("haan", StringComparison.OrdinalIgnoreCase));

    public static bool TryParseTrack(string? text, out string orderCode)
    {
        orderCode = string.Empty;
        var value = NormalizeCommand(text);
        if (value.StartsWith("track", StringComparison.OrdinalIgnoreCase))
        {
            orderCode = value[5..].Trim().TrimStart('#', ' ');
            return true;
        }

        return false;
    }

    public static bool TryParseQuantity(string? text, out int quantity)
    {
        quantity = 0;
        var value = NormalizeCommand(text);
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        if (parsed < 1 || parsed > 50)
        {
            return false;
        }

        quantity = parsed;
        return true;
    }

    public static bool TryParseListIndex(string? text, int count, out int index)
    {
        index = -1;
        if (!int.TryParse(NormalizeCommand(text), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        if (parsed < 1 || parsed > count)
        {
            return false;
        }

        index = parsed - 1;
        return true;
    }

    /// <summary>Parse "line, city, state, postal" when the shopper sends a full address.</summary>
    public static bool TryParseFullAddress(
        string? text,
        out string line1,
        out string city,
        out string state,
        out string postal)
    {
        line1 = city = state = postal = string.Empty;
        var value = NormalizeCommand(text);
        if (string.IsNullOrWhiteSpace(value) || !value.Contains(','))
        {
            return false;
        }

        var parts = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4)
        {
            return false;
        }

        postal = parts[^1];
        state = parts[^2];
        city = parts[^3];
        line1 = string.Join(", ", parts[..^3]);
        return line1.Length > 0 && city.Length > 0 && state.Length > 0 && postal.Length > 0;
    }

    public static bool LooksLikeEmail(string? text)
    {
        var value = NormalizeCommand(text);
        return value.Contains('@') && value.Contains('.') && !value.Contains(' ');
    }

    public static string PlaceholderEmail(string phoneE164)
    {
        var digits = Regex.Replace(phoneE164 ?? string.Empty, @"\D", string.Empty);
        if (string.IsNullOrEmpty(digits))
        {
            digits = "unknown";
        }

        return $"wa.{digits}@{PlaceholderEmailDomain}";
    }

    public static string DigitsOnly(string? phone) =>
        Regex.Replace(phone ?? string.Empty, @"\D", string.Empty);

    public static string EnsurePlus(string? phone)
    {
        var value = (phone ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        return value.StartsWith('+') ? value : "+" + DigitsOnly(value);
    }

    public static string HelpText() =>
        "Reply with a product name or SKU to order.\n" +
        "CART — view bag\n" +
        "CHECKOUT — place a COD order\n" +
        "TRACK <order code> — status\n" +
        "CANCEL — start over\n" +
        "HELP — this menu";
}
