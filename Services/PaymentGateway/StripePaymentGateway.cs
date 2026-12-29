using Microsoft.Extensions.Configuration;
using Stripe;
using Stripe.Checkout;

namespace ECommerce.Services.PaymentGateway;

public class StripePaymentGateway : IPaymentGateway
{
    private readonly IConfiguration _configuration;

    public StripePaymentGateway(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public string ProviderId => "stripe";

    public async Task<GatewayCheckoutResult> CreateOneTimePaymentAsync(
        PaymentGatewayCredentials credentials,
        GatewayCheckoutRequest request,
        CancellationToken cancellationToken = default)
    {
        ApplyApiKey(credentials);
        var currency = (request.Currency ?? "inr").ToLowerInvariant();
        var options = new SessionCreateOptions
        {
            Mode = "payment",
            SuccessUrl = request.SuccessUrl ?? $"{_configuration["FrontendUrl"]}/admin/billing?paid=1",
            CancelUrl = request.CancelUrl ?? $"{_configuration["FrontendUrl"]}/admin/billing?cancelled=1",
            ClientReferenceId = request.ReferenceId,
            LineItems = new List<SessionLineItemOptions>
            {
                new()
                {
                    Quantity = 1,
                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = currency,
                        UnitAmount = ToMinorUnits(request.Amount, currency),
                        ProductData = new SessionLineItemPriceDataProductDataOptions
                        {
                            Name = request.Description
                        }
                    }
                }
            },
            Metadata = request.Metadata ?? new Dictionary<string, string>()
        };

        if (!string.IsNullOrWhiteSpace(request.CustomerEmail))
        {
            options.CustomerEmail = request.CustomerEmail;
        }

        var session = await new SessionService().CreateAsync(options, cancellationToken: cancellationToken);
        return new GatewayCheckoutResult
        {
            CheckoutUrl = session.Url,
            ProviderOrderId = session.Id,
            ProviderPaymentId = session.PaymentIntentId,
            PublishableKey = credentials.PublishableKey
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
        var secret = credentials.WebhookSecret
            ?? _configuration["Stripe:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            return Task.FromResult(new GatewayWebhookResult { Handled = false, RawPayload = payload });
        }

        headers.TryGetValue("Stripe-Signature", out var signature);
        if (string.IsNullOrWhiteSpace(signature) && headers.TryGetValue("stripe-signature", out var sig2))
        {
            signature = sig2;
        }

        Event stripeEvent;
        try
        {
            stripeEvent = EventUtility.ConstructEvent(payload, signature, secret);
        }
        catch
        {
            return Task.FromResult(new GatewayWebhookResult { Handled = false, RawPayload = payload });
        }

        string? invoiceId = null;
        string? paymentId = null;
        string? orderId = null;
        var paid = false;

        if (stripeEvent.Data.Object is Session session)
        {
            orderId = session.Id;
            paymentId = session.PaymentIntentId;
            session.Metadata?.TryGetValue("invoiceId", out invoiceId);
            invoiceId ??= session.ClientReferenceId;
            paid = session.PaymentStatus == "paid" || stripeEvent.Type == Events.CheckoutSessionCompleted;
        }
        else if (stripeEvent.Data.Object is PaymentIntent pi)
        {
            paymentId = pi.Id;
            pi.Metadata?.TryGetValue("invoiceId", out invoiceId);
            paid = pi.Status == "succeeded";
        }

        return Task.FromResult(new GatewayWebhookResult
        {
            Handled = true,
            EventType = stripeEvent.Type,
            ProviderPaymentId = paymentId,
            ProviderOrderId = orderId,
            InvoiceId = invoiceId,
            Paid = paid,
            RawPayload = payload
        });
    }

    public async Task CancelSubscriptionAsync(
        PaymentGatewayCredentials credentials,
        string providerSubscriptionId,
        CancellationToken cancellationToken = default)
    {
        ApplyApiKey(credentials);
        if (string.IsNullOrWhiteSpace(providerSubscriptionId)) return;
        try
        {
            await new SubscriptionService().CancelAsync(providerSubscriptionId, cancellationToken: cancellationToken);
        }
        catch (StripeException)
        {
            // ignore missing subscription
        }
    }

    /// <summary>Store checkout PaymentIntent using resolved credentials (or env fallback already in credentials).</summary>
    public async Task<(string ClientSecret, string PaymentIntentId)> CreatePaymentIntentAsync(
        PaymentGatewayCredentials credentials,
        decimal amount,
        string currency,
        CancellationToken cancellationToken = default)
    {
        ApplyApiKey(credentials);
        var currencyNorm = string.IsNullOrEmpty(currency) ? "inr" : currency.ToLowerInvariant();
        var options = new PaymentIntentCreateOptions
        {
            Amount = ToMinorUnits(amount, currencyNorm),
            Currency = currencyNorm,
            PaymentMethodTypes = new List<string> { "card" }
        };
        var pi = await new PaymentIntentService().CreateAsync(options, cancellationToken: cancellationToken);
        return (pi.ClientSecret, pi.Id);
    }

    public async Task<GatewayCheckoutResult> CreateStoreCheckoutSessionAsync(
        PaymentGatewayCredentials credentials,
        decimal totalAmount,
        string currency,
        string userId,
        CancellationToken cancellationToken = default)
    {
        ApplyApiKey(credentials);
        var currencyNorm = string.IsNullOrEmpty(currency) ? "inr" : currency.ToLowerInvariant();
        var options = new SessionCreateOptions
        {
            PaymentMethodTypes = new List<string> { "card" },
            LineItems = new List<SessionLineItemOptions>
            {
                new()
                {
                    Quantity = 1,
                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = currencyNorm,
                        UnitAmount = ToMinorUnits(totalAmount, currencyNorm),
                        ProductData = new SessionLineItemPriceDataProductDataOptions { Name = "Order total" }
                    }
                }
            },
            Mode = "payment",
            SuccessUrl = $"{_configuration["FrontendUrl"]}/order-success?session_id={{CHECKOUT_SESSION_ID}}",
            CancelUrl = $"{_configuration["FrontendUrl"]}/cart",
            ClientReferenceId = userId
        };
        var session = await new SessionService().CreateAsync(options, cancellationToken: cancellationToken);
        return new GatewayCheckoutResult
        {
            CheckoutUrl = session.Url,
            ProviderOrderId = session.Id,
            PublishableKey = credentials.PublishableKey
        };
    }

    private static void ApplyApiKey(PaymentGatewayCredentials credentials)
    {
        var key = (credentials.SecretKey ?? string.Empty).Trim().Trim('"').Trim('\'');
        if (string.IsNullOrWhiteSpace(key) || !key.StartsWith("sk_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Stripe secret key is missing or invalid. Configure it under Platform → Gateways.");
        }

        StripeConfiguration.ApiKey = key;
    }

    private static long ToMinorUnits(decimal amount, string currency)
    {
        // zero-decimal currencies are rare for our use; treat all as 2-decimal
        _ = currency;
        return (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);
    }
}
