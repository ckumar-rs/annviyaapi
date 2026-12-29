using System.Data;
using Dapper;
using Microsoft.Extensions.Configuration;

namespace ECommerce.Services.PaymentGateway;

public class PaymentGatewayFactory : IPaymentGatewayFactory
{
    private readonly IDbConnection _db;
    private readonly IConfiguration _configuration;
    private readonly StripePaymentGateway _stripe;
    private readonly RazorpayPaymentGateway _razorpay;

    public PaymentGatewayFactory(
        IDbConnection db,
        IConfiguration configuration,
        StripePaymentGateway stripe,
        RazorpayPaymentGateway razorpay)
    {
        _db = db;
        _configuration = configuration;
        _stripe = stripe;
        _razorpay = razorpay;
    }

    public IPaymentGateway? GetProvider(string providerId) =>
        providerId?.Trim().ToLowerInvariant() switch
        {
            "stripe" => _stripe,
            "razorpay" => _razorpay,
            _ => null
        };

    public async Task<(IPaymentGateway Gateway, PaymentGatewayCredentials Credentials)?> ResolveAsync(
        Guid? tenantId = null,
        string? preferredProviderId = null,
        CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        var preferred = preferredProviderId?.Trim().ToLowerInvariant();

        if (tenantId.HasValue)
        {
            var tenantRow = await _db.QuerySingleOrDefaultAsync<GatewayConfigRow>(@"
                SELECT id AS Id, provider_id AS ProviderId, publishable_key AS PublishableKey,
                       credentials_json AS CredentialsJson
                FROM payment_gateway_configs
                WHERE scope = 'tenant' AND tenant_id = @TenantId AND is_active = TRUE
                  AND (@Preferred IS NULL OR provider_id = @Preferred)
                ORDER BY is_default DESC, updated_at DESC NULLS LAST, created_at DESC
                LIMIT 1",
                new { TenantId = tenantId.Value, Preferred = preferred });

            if (tenantRow != null)
            {
                return Build(tenantRow);
            }
        }

        var platformRow = await _db.QuerySingleOrDefaultAsync<GatewayConfigRow>(@"
            SELECT id AS Id, provider_id AS ProviderId, publishable_key AS PublishableKey,
                   credentials_json AS CredentialsJson
            FROM payment_gateway_configs
            WHERE scope = 'platform' AND is_active = TRUE
              AND (@Preferred IS NULL OR provider_id = @Preferred)
            ORDER BY is_default DESC, updated_at DESC NULLS LAST, created_at DESC
            LIMIT 1",
            new { Preferred = preferred });

        if (platformRow != null)
        {
            return Build(platformRow);
        }

        // Env bootstrap fallback (Stripe)
        var stripeSecret = _configuration["Stripe:SecretKey"];
        if (!string.IsNullOrWhiteSpace(stripeSecret) && (preferred is null or "stripe"))
        {
            var creds = new PaymentGatewayCredentials
            {
                ConfigId = Guid.Empty,
                ProviderId = "stripe",
                SecretKey = stripeSecret,
                PublishableKey = _configuration["Stripe:PublishableKey"],
                WebhookSecret = _configuration["Stripe:WebhookSecret"]
            };
            return (_stripe, creds);
        }

        // Env bootstrap fallback (Razorpay)
        var rzKey = _configuration["Razorpay:KeyId"];
        var rzSecret = _configuration["Razorpay:KeySecret"];
        if (!string.IsNullOrWhiteSpace(rzKey) && !string.IsNullOrWhiteSpace(rzSecret)
            && (preferred is null or "razorpay"))
        {
            var creds = new PaymentGatewayCredentials
            {
                ConfigId = Guid.Empty,
                ProviderId = "razorpay",
                KeyId = rzKey,
                PublishableKey = rzKey,
                SecretKey = rzSecret,
                WebhookSecret = _configuration["Razorpay:WebhookSecret"]
            };
            return (_razorpay, creds);
        }

        return null;
    }

    private (IPaymentGateway, PaymentGatewayCredentials)? Build(GatewayConfigRow row)
    {
        var gateway = GetProvider(row.ProviderId);
        if (gateway == null) return null;
        var creds = PaymentGatewayCredentialParser.FromConfig(
            row.Id, row.ProviderId, row.PublishableKey, row.CredentialsJson);
        return (gateway, creds);
    }

    private sealed class GatewayConfigRow
    {
        public Guid Id { get; set; }
        public string ProviderId { get; set; } = string.Empty;
        public string? PublishableKey { get; set; }
        public string? CredentialsJson { get; set; }
    }
}
