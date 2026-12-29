namespace ECommerce.Utils;

/// <summary>
/// Catalog amounts stay in USD. Store currency (admin setting) is used for display and payment capture.
/// Rates match frontend/lib/currency.ts.
/// </summary>
public static class StoreCurrencyFx
{
    public const string DefaultRegion = "IND";

    public static string NormalizeRegion(string? region)
    {
        var value = (region ?? string.Empty).Trim().ToUpperInvariant();
        return value is "US" or "IND" or "EU" or "DXB" ? value : DefaultRegion;
    }

    public static string PaymentCode(string? region) => NormalizeRegion(region) switch
    {
        "IND" => "inr",
        "EU" => "eur",
        "DXB" => "aed",
        _ => "usd",
    };

    public static string RegionFromPaymentCode(string? currency)
    {
        var code = (currency ?? string.Empty).Trim().ToUpperInvariant();
        return code switch
        {
            "INR" => "IND",
            "EUR" => "EU",
            "AED" => "DXB",
            "USD" => "US",
            _ => DefaultRegion,
        };
    }

    public static decimal RateFromUsd(string? region) => NormalizeRegion(region) switch
    {
        "IND" => 83.5m,
        "EU" => 0.92m,
        "DXB" => 3.67m,
        _ => 1m,
    };

    public static decimal FromUsd(decimal amountUsd, string? region)
    {
        var converted = amountUsd * RateFromUsd(region);
        return NormalizeRegion(region) == "IND"
            ? Math.Round(converted, 0, MidpointRounding.AwayFromZero)
            : Math.Round(converted, 2, MidpointRounding.AwayFromZero);
    }

    public static string Format(decimal amountUsd, string? region)
    {
        var normalized = NormalizeRegion(region);
        var value = FromUsd(amountUsd, normalized);
        return normalized switch
        {
            "IND" => $"₹{value:0}",
            "EU" => $"€{value:0.00}",
            "DXB" => $"AED {value:0.00}",
            _ => $"${value:0.00}",
        };
    }
}
