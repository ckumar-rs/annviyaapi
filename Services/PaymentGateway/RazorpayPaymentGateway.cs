using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace ECommerce.Services.PaymentGateway;

public class RazorpayPaymentGateway : IPaymentGateway
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;

    public RazorpayPaymentGateway(IHttpClientFactory httpClientFactory, IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
    }

    public string ProviderId => "razorpay";

    public async Task<GatewayCheckoutResult> CreateOneTimePaymentAsync(
        PaymentGatewayCredentials credentials,
        GatewayCheckoutRequest request,
        CancellationToken cancellationToken = default)
    {
        var keyId = credentials.KeyId ?? credentials.PublishableKey;
        var keySecret = credentials.SecretKey;
        if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(keySecret))
        {
            throw new InvalidOperationException(
                "Razorpay key_id and key_secret are required. Configure them under Platform → Gateways.");
        }

        var currency = (request.Currency ?? "INR").ToUpperInvariant();
        var amountPaise = (long)Math.Round(request.Amount * 100m, MidpointRounding.AwayFromZero);
        var receipt = request.ReferenceId.Length <= 40
            ? request.ReferenceId
            : request.ReferenceId[..40];

        var body = new Dictionary<string, object?>
        {
            ["amount"] = amountPaise,
            ["currency"] = currency,
            ["receipt"] = receipt,
            ["notes"] = request.Metadata ?? new Dictionary<string, string>
            {
                ["invoiceId"] = request.ReferenceId
            }
        };

        using var client = _httpClientFactory.CreateClient("razorpay");
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "https://api.razorpay.com/v1/orders")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{keyId}:{keySecret}"));
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);

        using var response = await client.SendAsync(httpRequest, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Razorpay order failed: {json}");
        }

        using var doc = JsonDocument.Parse(json);
        var orderId = doc.RootElement.GetProperty("id").GetString();
        var frontend = (_configuration["FrontendUrl"] ?? "").TrimEnd('/');
        var checkoutUrl = $"{frontend}/admin/billing?razorpay_order={orderId}&invoice={Uri.EscapeDataString(request.ReferenceId)}";

        return new GatewayCheckoutResult
        {
            ProviderOrderId = orderId,
            CheckoutUrl = checkoutUrl,
            PublishableKey = keyId,
            ClientSecret = null
        };
    }

    public Task<GatewayCheckoutResult> CreateSubscriptionCheckoutAsync(
        PaymentGatewayCredentials credentials,
        GatewayCheckoutRequest request,
        CancellationToken cancellationToken = default) =>
        CreateOneTimePaymentAsync(credentials, request, cancellationToken);

    public Task<GatewayWebhookResult> VerifyWebhookAsync(
        PaymentGatewayCredentials credentials,
        string payload,
        IDictionary<string, string> headers,
        CancellationToken cancellationToken = default)
    {
        var secret = credentials.WebhookSecret;
        if (!string.IsNullOrWhiteSpace(secret))
        {
            headers.TryGetValue("X-Razorpay-Signature", out var signature);
            if (string.IsNullOrWhiteSpace(signature))
            {
                headers.TryGetValue("x-razorpay-signature", out signature);
            }

            if (string.IsNullOrWhiteSpace(signature) || !VerifyHmac(payload, secret, signature))
            {
                return Task.FromResult(new GatewayWebhookResult { Handled = false, RawPayload = payload });
            }
        }

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var eventType = root.TryGetProperty("event", out var ev) ? ev.GetString() : null;
            string? paymentId = null;
            string? orderId = null;
            string? invoiceId = null;
            var paid = false;

            if (root.TryGetProperty("payload", out var payloadEl)
                && payloadEl.TryGetProperty("payment", out var paymentWrap)
                && paymentWrap.TryGetProperty("entity", out var payment))
            {
                paymentId = payment.TryGetProperty("id", out var pid) ? pid.GetString() : null;
                orderId = payment.TryGetProperty("order_id", out var oid) ? oid.GetString() : null;
                if (payment.TryGetProperty("notes", out var notes) && notes.ValueKind == JsonValueKind.Object
                    && notes.TryGetProperty("invoiceId", out var inv))
                {
                    invoiceId = inv.GetString();
                }

                var status = payment.TryGetProperty("status", out var st) ? st.GetString() : null;
                paid = string.Equals(status, "captured", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(eventType, "payment.captured", StringComparison.OrdinalIgnoreCase);
            }

            return Task.FromResult(new GatewayWebhookResult
            {
                Handled = true,
                EventType = eventType,
                ProviderPaymentId = paymentId,
                ProviderOrderId = orderId,
                InvoiceId = invoiceId,
                Paid = paid,
                RawPayload = payload
            });
        }
        catch
        {
            return Task.FromResult(new GatewayWebhookResult { Handled = false, RawPayload = payload });
        }
    }

    public Task CancelSubscriptionAsync(
        PaymentGatewayCredentials credentials,
        string providerSubscriptionId,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public async Task<(string OrderId, string KeyId)> CreateStoreOrderAsync(
        PaymentGatewayCredentials credentials,
        decimal amount,
        string currency,
        string receipt,
        CancellationToken cancellationToken = default)
    {
        var result = await CreateOneTimePaymentAsync(
            credentials,
            new GatewayCheckoutRequest
            {
                Amount = amount,
                Currency = currency,
                ReferenceId = receipt,
                Description = "Order total",
                Metadata = new Dictionary<string, string> { ["receipt"] = receipt }
            },
            cancellationToken);
        return (result.ProviderOrderId ?? "", credentials.KeyId ?? credentials.PublishableKey ?? "");
    }

    public bool VerifyCheckoutSignature(
        PaymentGatewayCredentials credentials,
        string orderId,
        string paymentId,
        string signature)
    {
        var secret = credentials.SecretKey;
        if (string.IsNullOrWhiteSpace(secret) ||
            string.IsNullOrWhiteSpace(orderId) ||
            string.IsNullOrWhiteSpace(paymentId) ||
            string.IsNullOrWhiteSpace(signature))
        {
            return false;
        }

        return VerifyHmac($"{orderId}|{paymentId}", secret, signature);
    }

    public async Task<(bool Captured, long AmountPaise, string Currency)?> GetPaymentAsync(
        PaymentGatewayCredentials credentials,
        string paymentId,
        CancellationToken cancellationToken = default)
    {
        var keyId = credentials.KeyId ?? credentials.PublishableKey;
        var keySecret = credentials.SecretKey;
        if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(keySecret) ||
            string.IsNullOrWhiteSpace(paymentId))
        {
            return null;
        }

        using var client = _httpClientFactory.CreateClient("razorpay");
        using var httpRequest = new HttpRequestMessage(HttpMethod.Get, $"https://api.razorpay.com/v1/payments/{paymentId}");
        var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{keyId}:{keySecret}"));
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);

        using var response = await client.SendAsync(httpRequest, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var status = root.TryGetProperty("status", out var st) ? st.GetString() : null;
        var amount = root.TryGetProperty("amount", out var am) ? am.GetInt64() : 0L;
        var currency = root.TryGetProperty("currency", out var cur) ? cur.GetString() ?? "INR" : "INR";
        var captured = string.Equals(status, "captured", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "authorized", StringComparison.OrdinalIgnoreCase);
        return (captured, amount, currency);
    }

    private static bool VerifyHmac(string payload, string secret, string signature)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        var computed = Convert.ToHexString(hash).ToLowerInvariant();
        return string.Equals(computed, signature.Trim().ToLowerInvariant(), StringComparison.Ordinal);
    }
}
