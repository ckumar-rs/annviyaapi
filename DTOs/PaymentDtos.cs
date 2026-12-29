namespace ECommerce.DTOs;

public record CreatePaymentIntentRequest(
    decimal Amount,
    string Currency,
    string? CouponCode,
    Guid? ShippingAddressId,
    decimal? CheckoutLatitude = null,
    decimal? CheckoutLongitude = null,
    string? GiftCardCode = null);
public record PaymentIntentResponse(string ClientSecret, string PaymentIntentId, Guid? OrderId);
public record ConfirmStripeCheckoutRequest(string PaymentIntentId);
public record ConfirmStripeCheckoutResponse(Guid OrderId, string OrderCode);
public record ConfirmRazorpayCheckoutRequest(
    string RazorpayOrderId,
    string RazorpayPaymentId,
    string RazorpaySignature);
public record ConfirmRazorpayCheckoutResponse(Guid OrderId, string OrderCode);
public record CreateCodOrderRequest(
    decimal Amount,
    string Currency,
    string? CouponCode,
    Guid? ShippingAddressId,
    decimal? CheckoutLatitude = null,
    decimal? CheckoutLongitude = null,
    string? GiftCardCode = null);
public record CodOrderResponse(string OrderCode, Guid OrderId, string Message);

/// <summary>Hosted Checkout uses server cart totals only (no client line items).</summary>
public record CreateCheckoutSessionRequest(
    string? CouponCode,
    Guid? ShippingAddressId,
    string? Currency,
    decimal? CheckoutLatitude = null,
    decimal? CheckoutLongitude = null,
    string? GiftCardCode = null);

public record CheckoutSessionResponse(string SessionId, string Url);

public record ResolveCheckoutSessionResponse(
    string? PaymentIntentId,
    Guid? OrderId,
    string? OrderCode,
    bool SessionComplete);
