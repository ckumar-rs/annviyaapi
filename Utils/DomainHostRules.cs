using System.Text.RegularExpressions;

namespace ECommerce.Utils;

public static class DomainHostRules
{
    private static readonly Regex HostRegex = new(
        @"^(?=.{1,253}$)(?!-)[a-z0-9-]+(\.[a-z0-9-]+)+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string Normalize(string? host) =>
        (host ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();

    public static bool IsValid(string host) =>
        host is "localhost" || HostRegex.IsMatch(host);

    public static bool IsPlatformLocalHost(string host) =>
        host is "localhost"
        || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    public static string ChallengeHost(string hostname) => $"_storepilot.{hostname}";
}
