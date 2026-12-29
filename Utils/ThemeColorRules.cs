using System.Text.RegularExpressions;

namespace ECommerce.Utils;

public static class ThemeColorRules
{
    private static readonly Regex Hex = new(
        "^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{3})$",
        RegexOptions.Compiled);

    public static bool IsSafeHex(string? color) =>
        string.IsNullOrWhiteSpace(color) || Hex.IsMatch(color.Trim());

    public static bool IsValidThemeId(string? id) =>
        !string.IsNullOrWhiteSpace(id)
        && id.Length is >= 2 and <= 64
        && Regex.IsMatch(id.Trim(), "^[a-z0-9]+(?:-[a-z0-9]+)*$");
}
