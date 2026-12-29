using System.Text.Json;

namespace ECommerce.Services.PaymentGateway;

public sealed class PaymentGatewayCredentials
{
    public string ProviderId { get; init; } = string.Empty;
    public string? SecretKey { get; init; }
    public string? PublishableKey { get; init; }
    public string? KeyId { get; init; }
    public string? WebhookSecret { get; init; }
    public Guid ConfigId { get; init; }
}

public sealed class GatewayCheckoutRequest
{
    public decimal Amount { get; init; }
    public string Currency { get; init; } = "INR";
    public string Description { get; init; } = "Order";
    public string ReferenceId { get; init; } = string.Empty;
    public string? CustomerEmail { get; init; }
    public string? SuccessUrl { get; init; }
    public string? CancelUrl { get; init; }
    public Dictionary<string, string>? Metadata { get; init; }
}

public sealed class GatewayCheckoutResult
{
    public string? CheckoutUrl { get; init; }
    public string? ProviderOrderId { get; init; }
    public string? ProviderPaymentId { get; init; }
    public string? ClientSecret { get; init; }
    public string? PublishableKey { get; init; }
}

public sealed class GatewayWebhookResult
{
    public bool Handled { get; init; }
    public string? EventType { get; init; }
    public string? ProviderPaymentId { get; init; }
    public string? ProviderOrderId { get; init; }
    public string? InvoiceId { get; init; }
    public bool Paid { get; init; }
    public string? RawPayload { get; init; }
}

public interface IPaymentGateway
{
    string ProviderId { get; }

    Task<GatewayCheckoutResult> CreateOneTimePaymentAsync(
        PaymentGatewayCredentials credentials,
        GatewayCheckoutRequest request,
        CancellationToken cancellationToken = default);

    Task<GatewayCheckoutResult> CreateSubscriptionCheckoutAsync(
        PaymentGatewayCredentials credentials,
        GatewayCheckoutRequest request,
        CancellationToken cancellationToken = default);

    Task<GatewayWebhookResult> VerifyWebhookAsync(
        PaymentGatewayCredentials credentials,
        string payload,
        IDictionary<string, string> headers,
        CancellationToken cancellationToken = default);

    Task CancelSubscriptionAsync(
        PaymentGatewayCredentials credentials,
        string providerSubscriptionId,
        CancellationToken cancellationToken = default);
}

public interface IPaymentGatewayFactory
{
    Task<(IPaymentGateway Gateway, PaymentGatewayCredentials Credentials)?> ResolveAsync(
        Guid? tenantId = null,
        string? preferredProviderId = null,
        CancellationToken cancellationToken = default);

    IPaymentGateway? GetProvider(string providerId);
}

public static class PaymentGatewayCredentialParser
{
    public static PaymentGatewayCredentials FromConfig(
        Guid configId,
        string providerId,
        string? publishableKey,
        string? credentialsJson)
    {
        string? secret = null;
        string? webhook = null;
        string? keyId = null;
        if (!string.IsNullOrWhiteSpace(credentialsJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(credentialsJson);
                var root = doc.RootElement;
                if (root.TryGetProperty("secretKey", out var sk)) secret = sk.GetString();
                if (root.TryGetProperty("webhookSecret", out var wh)) webhook = wh.GetString();
                if (root.TryGetProperty("keyId", out var kid)) keyId = kid.GetString();
            }
            catch
            {
                // treat as opaque secret for legacy rows
                secret = credentialsJson;
            }
        }

        return new PaymentGatewayCredentials
        {
            ConfigId = configId,
            ProviderId = providerId,
            SecretKey = secret,
            PublishableKey = publishableKey,
            KeyId = keyId ?? publishableKey,
            WebhookSecret = webhook
        };
    }

    public static string ToCredentialsJson(string? secretKey, string? webhookSecret, string? keyId)
    {
        var payload = new Dictionary<string, string?>
        {
            ["secretKey"] = secretKey,
            ["webhookSecret"] = webhookSecret,
            ["keyId"] = keyId
        };
        return JsonSerializer.Serialize(payload);
    }
}
