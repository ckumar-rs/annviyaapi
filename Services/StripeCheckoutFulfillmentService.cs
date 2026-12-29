using System.Data;
using System.Text.Json;
using Dapper;
using ECommerce.Models;
using ECommerce.Utils;
using Microsoft.Extensions.Logging;
using Npgsql;
using Stripe.Checkout;

namespace ECommerce.Services;

public class StripeCheckoutFulfillmentService : IStripeCheckoutFulfillmentService
{
    private readonly IDbConnection _connection;
    private readonly ICartService _cartService;
    private readonly IOrderCodeService _orderCodeService;
    private readonly IAdminNotificationService _adminNotificationService;
    private readonly IStripeService _stripeService;
    private readonly ILogger<StripeCheckoutFulfillmentService> _logger;
    private readonly IExceptionLogService _exceptionLogService;
    private readonly IOrderLocationService _orderLocationService;
    private readonly ITenantContext _tenantContext;
    private readonly IReferralService _referrals;
    private readonly IPlatformBillingService _platformBilling;
    private readonly IGiftCardService _giftCards;
    private const int MaxQuantityPerProduct = 10;

    private Guid TenantId => TenantScope.TenantId(_tenantContext);
    private Guid StoreId => TenantScope.StoreId(_tenantContext);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public StripeCheckoutFulfillmentService(
        IDbConnection connection,
        ICartService cartService,
        IOrderCodeService orderCodeService,
        IAdminNotificationService adminNotificationService,
        IStripeService stripeService,
        ILogger<StripeCheckoutFulfillmentService> logger,
        IExceptionLogService exceptionLogService,
        IOrderLocationService orderLocationService,
        ITenantContext tenantContext,
        IReferralService referrals,
        IPlatformBillingService platformBilling,
        IGiftCardService giftCards)
    {
        _connection = connection;
        _cartService = cartService;
        _orderCodeService = orderCodeService;
        _adminNotificationService = adminNotificationService;
        _stripeService = stripeService;
        _logger = logger;
        _exceptionLogService = exceptionLogService;
        _orderLocationService = orderLocationService;
        _tenantContext = tenantContext;
        _referrals = referrals;
        _platformBilling = platformBilling;
        _giftCards = giftCards;
    }

    public async Task SavePendingCheckoutAsync(string paymentIntentId, StripeCheckoutPendingPayload payload)
    {
        if (_connection.State != ConnectionState.Open)
        {
            _connection.Open();
        }

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        await _connection.ExecuteAsync(
            @"INSERT INTO stripe_checkout_pending (payment_intent_id, payload_json)
              VALUES (@Pi, @Json)",
            new { Pi = paymentIntentId, Json = json });
    }

    public async Task SaveHostedCheckoutPendingAsync(string checkoutSessionId, StripeCheckoutPendingPayload payload)
    {
        if (_connection.State != ConnectionState.Open)
        {
            _connection.Open();
        }

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        await _connection.ExecuteAsync(
            @"INSERT INTO stripe_hosted_checkout_pending (session_id, payload_json)
              VALUES (@Sid, @Json)",
            new { Sid = checkoutSessionId, Json = json });
    }

    public async Task<bool> TryMigrateHostedStripeCheckoutPendingAsync(Session session)
    {
        if (string.IsNullOrEmpty(session.PaymentIntentId))
        {
            return false;
        }

        if (_connection.State != ConnectionState.Open)
        {
            _connection.Open();
        }

        var hostedJson = await _connection.QueryFirstOrDefaultAsync<string>(
            "SELECT payload_json FROM stripe_hosted_checkout_pending WHERE session_id = @Sid",
            new { Sid = session.Id });
        if (string.IsNullOrEmpty(hostedJson))
        {
            return false;
        }

        await _connection.ExecuteAsync(
            @"INSERT INTO stripe_checkout_pending (payment_intent_id, payload_json) VALUES (@Pi, @Json)
              ON CONFLICT (payment_intent_id) DO UPDATE SET payload_json = EXCLUDED.payload_json",
            new { Pi = session.PaymentIntentId, Json = hostedJson });

        await _connection.ExecuteAsync(
            "DELETE FROM stripe_hosted_checkout_pending WHERE session_id = @Sid",
            new { Sid = session.Id });
        return true;
    }

    public async Task<bool> TryMigrateHostedStripeCheckoutPendingByPaymentIntentAsync(string paymentIntentId)
    {
        var session = await _stripeService.FindCheckoutSessionByPaymentIntentAsync(paymentIntentId);
        if (session == null)
        {
            return false;
        }

        return await TryMigrateHostedStripeCheckoutPendingAsync(session);
    }

    public async Task<FulfillmentResult> TryFulfillPaymentIntentAsync(
        string paymentIntentId,
        long amountCents,
        string currency)
    {
        if (_connection.State != ConnectionState.Open)
        {
            _connection.Open();
        }

        var existingOrderId = await _connection.QueryFirstOrDefaultAsync<Guid?>(
            "SELECT id FROM orders WHERE stripe_payment_intent_id = @Pi AND tenant_id = @TenantId",
            new { Pi = paymentIntentId, TenantId });
        if (existingOrderId.HasValue)
        {
            return new FulfillmentResult(true, false, existingOrderId, FulfillmentFailureKind.None);
        }

        var pendingJson = await _connection.QueryFirstOrDefaultAsync<string>(
            "SELECT payload_json FROM stripe_checkout_pending WHERE payment_intent_id = @Pi",
            new { Pi = paymentIntentId });

        if (string.IsNullOrEmpty(pendingJson))
        {
            _logger.LogWarning("Stripe PI {Pi} succeeded but no pending checkout row found", paymentIntentId);
            return new FulfillmentResult(false, false, null, FulfillmentFailureKind.NoPendingCheckout);
        }

        var payload = JsonSerializer.Deserialize<StripeCheckoutPendingPayload>(pendingJson, JsonOptions);
        if (payload == null || payload.Items.Count == 0 || string.IsNullOrEmpty(payload.Kind))
        {
            return new FulfillmentResult(false, false, null, FulfillmentFailureKind.InvalidPayload);
        }

        var paidAmount = amountCents / 100m;
        var expectedPaid = StoreCurrencyFx.FromUsd(
            payload.TotalAmount,
            StoreCurrencyFx.RegionFromPaymentCode(payload.Currency));
        var tolerance = string.Equals(payload.Currency, "inr", StringComparison.OrdinalIgnoreCase) ? 0.51m : 0.02m;
        if (Math.Abs(expectedPaid - paidAmount) > tolerance)
        {
            _logger.LogError(
                "Stripe PI {Pi} amount mismatch: pending total {Expected} vs paid {Paid}",
                paymentIntentId, expectedPaid, paidAmount);
            return new FulfillmentResult(false, false, null, FulfillmentFailureKind.AmountMismatch);
        }

        try
        {
            return payload.Kind switch
            {
                StripeCheckoutPendingPayload.KindRegistered when payload.UserId.HasValue =>
                    await FulfillRegisteredAsync(paymentIntentId, payload, currency),
                StripeCheckoutPendingPayload.KindGuest =>
                    await FulfillGuestAsync(paymentIntentId, payload, currency),
                _ => new FulfillmentResult(false, false, null, FulfillmentFailureKind.InvalidPayload)
            };
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            var id = await _connection.QueryFirstOrDefaultAsync<Guid?>(
                "SELECT id FROM orders WHERE stripe_payment_intent_id = @Pi AND tenant_id = @TenantId",
                new { Pi = paymentIntentId, TenantId });
            return new FulfillmentResult(true, false, id, FulfillmentFailureKind.None);
        }
    }

    private async Task<FulfillmentResult> FulfillRegisteredAsync(
        string paymentIntentId,
        StripeCheckoutPendingPayload payload,
        string currency)
    {
        var userId = payload.UserId!.Value;
        var orderCode = await _orderCodeService.GenerateOrderCodeAsync();
        var orderId = Guid.NewGuid();

        using var transaction = _connection.BeginTransaction();
        try
        {
            await _connection.ExecuteAsync(@"
                INSERT INTO orders (id, order_code, user_id, total_amount, tax_amount, shipping_amount, discount_amount, gift_card_amount, status, coupon_id, stripe_payment_intent_id, shipping_address_id, tenant_id, store_id, created_at)
                VALUES (@Id, @OrderCode, @UserId, @TotalAmount, @TaxAmount, @ShippingAmount, @DiscountAmount, @GiftCardAmount, @Status, @CouponId, @StripePaymentIntentId, @ShippingAddressId, @TenantId, @StoreId, @CreatedAt)",
                new
                {
                    Id = orderId,
                    OrderCode = orderCode,
                    UserId = userId,
                    TotalAmount = payload.TotalAmount,
                    TaxAmount = payload.TaxAmount,
                    ShippingAmount = payload.ShippingAmount,
                    DiscountAmount = payload.DiscountAmount,
                    GiftCardAmount = payload.GiftCardAmount,
                    Status = OrderStatus.Paid.ToString(),
                    CouponId = payload.CouponId,
                    StripePaymentIntentId = paymentIntentId,
                    ShippingAddressId = payload.ShippingAddressId,
                    TenantId,
                    StoreId,
                    CreatedAt = DateTime.UtcNow
                }, transaction);

            if (payload.TotalAmount >= 1000m || payload.Items.Count >= 20)
            {
                await _adminNotificationService.NotifyHighVolumeOrderAsync(
                    orderCode,
                    payload.TotalAmount,
                    payload.Items.Count);
            }

            foreach (var line in payload.Items)
            {
                if (line.Quantity > MaxQuantityPerProduct)
                {
                    throw new CartValidationException(
                        $"Maximum quantity allowed per product is {MaxQuantityPerProduct}.");
                }

                await ProductInventory.SetReasonAsync(_connection, transaction, "order");
                var decremented = await ProductInventory.TryDecrementAsync(
                    _connection, transaction, line.ProductId, line.Quantity,
                    line.SelectedColor, line.SelectedSize, TenantId, StoreId);

                if (!decremented)
                {
                    throw new InsufficientStockException($"product {line.ProductId}", 0);
                }

                await _connection.ExecuteAsync(@"
                    INSERT INTO order_items (id, order_id, product_id, quantity, price, selected_color, selected_size, custom_number, writing_color, created_at)
                    VALUES (@Id, @OrderId, @ProductId, @Quantity, @Price, @SelectedColor, @SelectedSize, @CustomNumber, @WritingColor, @CreatedAt)",
                    new
                    {
                        Id = Guid.NewGuid(),
                        OrderId = orderId,
                        line.ProductId,
                        line.Quantity,
                        Price = line.UnitPrice,
                        line.SelectedColor,
                        line.SelectedSize,
                        line.CustomNumber,
                        line.WritingColor,
                        CreatedAt = DateTime.UtcNow
                    }, transaction);
            }

            await _connection.ExecuteAsync(@"
                INSERT INTO payments (id, order_id, stripe_payment_id, amount, status, currency, tenant_id, created_at)
                VALUES (@Id, @OrderId, @StripePaymentId, @Amount, @Status, @Currency, @TenantId, @CreatedAt)",
                new
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    StripePaymentId = paymentIntentId,
                    Amount = payload.TotalAmount,
                    Status = PaymentStatus.Completed.ToString(),
                    Currency = currency,
                    TenantId,
                    CreatedAt = DateTime.UtcNow
                }, transaction);

            await _orderLocationService.SaveCheckoutCoordinatesAsync(
                orderId,
                payload.CheckoutLatitude,
                payload.CheckoutLongitude,
                transaction);

            await _connection.ExecuteAsync(
                "DELETE FROM stripe_checkout_pending WHERE payment_intent_id = @Pi",
                new { Pi = paymentIntentId },
                transaction);

            transaction.Commit();
            _orderLocationService.ScheduleShippingGeocodeForOrder(orderId, payload.ShippingAddressId);
        }
        catch (InsufficientStockException ex)
        {
            transaction.Rollback();
            _logger.LogError(ex,
                "Stock/catalog failure fulfilling Stripe PI {Pi} for user {UserId} — payment succeeded; manual reconciliation may be required",
                paymentIntentId, userId);
            await _exceptionLogService.LogImportantAsync(
                ex,
                "StripeCheckoutFulfillmentService.FulfillRegistered",
                severity: "Critical",
                additionalData: new { paymentIntentId, userId, orderCode },
                forcePersist: true);
            await _adminNotificationService.NotifyFailedPaymentAsync(
                orderCode,
                paymentIntentId,
                payload.TotalAmount,
                ex.Message);
            return new FulfillmentResult(false, false, null, FulfillmentFailureKind.StockOrCatalogError);
        }
        catch (Exception ex)
        {
            transaction.Rollback();
            _logger.LogError(ex, "Failed to fulfill registered Stripe checkout for PI {Pi}", paymentIntentId);
            await _exceptionLogService.LogImportantAsync(
                ex,
                "StripeCheckoutFulfillmentService.FulfillRegistered",
                severity: "Critical",
                additionalData: new { paymentIntentId, userId });
            throw;
        }

        await _cartService.ClearCartAsync(userId);
        await TryRedeemGiftCardAsync(payload, orderId, userId);
        await NotifyAdminNewOrderRegisteredAsync(orderCode, orderId, userId, payload);
        try
        {
            await _referrals.TryRewardReferrerOnFirstOrderAsync(TenantId, userId, orderId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Referral reward failed for order {OrderId}", orderId);
        }

        try
        {
            await _platformBilling.AccruePlatformFeeAsync(TenantId, orderId, payload.TotalAmount, currency);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Platform fee accrual failed for order {OrderId}", orderId);
        }

        return new FulfillmentResult(true, true, orderId, FulfillmentFailureKind.None);
    }

    private async Task<FulfillmentResult> FulfillGuestAsync(
        string paymentIntentId,
        StripeCheckoutPendingPayload payload,
        string currency)
    {
        if (string.IsNullOrWhiteSpace(payload.GuestEmail))
        {
            return new FulfillmentResult(false, false, null, FulfillmentFailureKind.InvalidPayload);
        }

        var orderCode = await _orderCodeService.GenerateOrderCodeAsync();
        var orderId = Guid.NewGuid();
        Guid? shippingAddressId = null;

        using var transaction = _connection.BeginTransaction();
        try
        {
            // Persist guest shipping address whenever we have a usable payload
            // (align with guest COD — do not skip the addresses row).
            if (payload.GuestAddress != null
                && !string.IsNullOrWhiteSpace(payload.GuestAddress.Line1)
                && !string.IsNullOrWhiteSpace(payload.GuestAddress.City)
                && !string.IsNullOrWhiteSpace(payload.GuestAddress.Country))
            {
                shippingAddressId = Guid.NewGuid();
                await _connection.ExecuteAsync(@"
                    INSERT INTO addresses (id, user_id, tenant_id, address_line1, address_line2, city, state, postal_code, country, phone, is_default, created_at)
                    VALUES (@Id, NULL, @TenantId, @Line1, @Line2, @City, @State, @PostalCode, @Country, @Phone, FALSE, @CreatedAt)",
                    new
                    {
                        Id = shippingAddressId,
                        TenantId,
                        payload.GuestAddress.Line1,
                        Line2 = payload.GuestAddress.Line2,
                        payload.GuestAddress.City,
                        State = payload.GuestAddress.State ?? string.Empty,
                        PostalCode = payload.GuestAddress.PostalCode ?? string.Empty,
                        payload.GuestAddress.Country,
                        Phone = string.IsNullOrWhiteSpace(payload.GuestAddress.Phone)
                            ? null
                            : payload.GuestAddress.Phone.Trim(),
                        CreatedAt = DateTime.UtcNow
                    }, transaction);
            }

            await _connection.ExecuteAsync(@"
                INSERT INTO orders (id, order_code, user_id, guest_email, guest_name, total_amount, tax_amount, shipping_amount, discount_amount, gift_card_amount, status, coupon_id, stripe_payment_intent_id, shipping_address_id, tenant_id, store_id, created_at)
                VALUES (@Id, @OrderCode, NULL, @GuestEmail, @GuestName, @TotalAmount, @TaxAmount, @ShippingAmount, @DiscountAmount, @GiftCardAmount, @Status, @CouponId, @StripePaymentIntentId, @ShippingAddressId, @TenantId, @StoreId, @CreatedAt)",
                new
                {
                    Id = orderId,
                    OrderCode = orderCode,
                    GuestEmail = payload.GuestEmail.Trim(),
                    GuestName = string.IsNullOrWhiteSpace(payload.GuestName) ? null : payload.GuestName.Trim(),
                    TotalAmount = payload.TotalAmount,
                    TaxAmount = payload.TaxAmount,
                    ShippingAmount = payload.ShippingAmount,
                    DiscountAmount = payload.DiscountAmount,
                    GiftCardAmount = payload.GiftCardAmount,
                    Status = OrderStatus.Paid.ToString(),
                    CouponId = payload.CouponId,
                    StripePaymentIntentId = paymentIntentId,
                    ShippingAddressId = shippingAddressId,
                    TenantId,
                    StoreId,
                    CreatedAt = DateTime.UtcNow
                }, transaction);

            foreach (var line in payload.Items)
            {
                if (line.Quantity > MaxQuantityPerProduct)
                {
                    throw new CartValidationException(
                        $"Maximum quantity allowed per product is {MaxQuantityPerProduct}.");
                }

                await ProductInventory.SetReasonAsync(_connection, transaction, "order");
                var decremented = await ProductInventory.TryDecrementAsync(
                    _connection, transaction, line.ProductId, line.Quantity,
                    line.SelectedColor, line.SelectedSize, TenantId, StoreId);

                if (!decremented)
                {
                    throw new InsufficientStockException($"product {line.ProductId}", 0);
                }

                await _connection.ExecuteAsync(@"
                    INSERT INTO order_items (id, order_id, product_id, quantity, price, selected_color, selected_size, custom_number, writing_color, created_at)
                    VALUES (@Id, @OrderId, @ProductId, @Quantity, @Price, @SelectedColor, @SelectedSize, @CustomNumber, @WritingColor, @CreatedAt)",
                    new
                    {
                        Id = Guid.NewGuid(),
                        OrderId = orderId,
                        line.ProductId,
                        line.Quantity,
                        Price = line.UnitPrice,
                        line.SelectedColor,
                        line.SelectedSize,
                        line.CustomNumber,
                        line.WritingColor,
                        CreatedAt = DateTime.UtcNow
                    }, transaction);
            }

            await _connection.ExecuteAsync(@"
                INSERT INTO payments (id, order_id, stripe_payment_id, amount, status, currency, tenant_id, created_at)
                VALUES (@Id, @OrderId, @StripePaymentId, @Amount, @Status, @Currency, @TenantId, @CreatedAt)",
                new
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    StripePaymentId = paymentIntentId,
                    Amount = payload.TotalAmount,
                    Status = PaymentStatus.Completed.ToString(),
                    Currency = currency,
                    TenantId,
                    CreatedAt = DateTime.UtcNow
                }, transaction);

            await _orderLocationService.SaveCheckoutCoordinatesAsync(
                orderId,
                payload.CheckoutLatitude,
                payload.CheckoutLongitude,
                transaction);

            await _connection.ExecuteAsync(
                "DELETE FROM stripe_checkout_pending WHERE payment_intent_id = @Pi",
                new { Pi = paymentIntentId },
                transaction);

            transaction.Commit();
            _orderLocationService.ScheduleShippingGeocodeForOrder(orderId, shippingAddressId);
        }
        catch (InsufficientStockException ex)
        {
            transaction.Rollback();
            _logger.LogError(ex,
                "Stock failure fulfilling guest Stripe PI {Pi} — payment succeeded; manual reconciliation may be required",
                paymentIntentId);
            await _exceptionLogService.LogImportantAsync(
                ex,
                "StripeCheckoutFulfillmentService.FulfillGuest",
                severity: "Critical",
                additionalData: new { paymentIntentId, orderCode, guestEmail = payload.GuestEmail },
                forcePersist: true);
            await _adminNotificationService.NotifyFailedPaymentAsync(
                orderCode,
                paymentIntentId,
                payload.TotalAmount,
                ex.Message);
            return new FulfillmentResult(false, false, null, FulfillmentFailureKind.StockOrCatalogError);
        }
        catch (Exception ex)
        {
            transaction.Rollback();
            await _exceptionLogService.LogImportantAsync(
                ex,
                "StripeCheckoutFulfillmentService.FulfillGuest",
                severity: "Critical",
                additionalData: new { paymentIntentId, guestEmail = payload.GuestEmail });
            throw;
        }

        await TryRedeemGiftCardAsync(payload, orderId, actorUserId: null);
        await NotifyAdminNewOrderGuestAsync(orderCode, payload);
        try
        {
            await _platformBilling.AccruePlatformFeeAsync(TenantId, orderId, payload.TotalAmount, currency);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Platform fee accrual failed for guest order {OrderId}", orderId);
        }

        return new FulfillmentResult(true, true, orderId, FulfillmentFailureKind.None);
    }

    private async Task TryRedeemGiftCardAsync(
        StripeCheckoutPendingPayload payload,
        Guid orderId,
        Guid? actorUserId)
    {
        if (string.IsNullOrWhiteSpace(payload.GiftCardCode) || payload.GiftCardAmount <= 0)
        {
            return;
        }

        try
        {
            var redeem = await _giftCards.RedeemAsync(
                TenantId,
                payload.GiftCardCode!,
                payload.GiftCardAmount,
                orderId,
                actorUserId);
            if (redeem.GiftCardId == Guid.Empty) return;
            await _connection.ExecuteAsync(
                @"UPDATE orders SET gift_card_id = @GiftCardId, gift_card_amount = @Amount
                  WHERE id = @OrderId AND tenant_id = @TenantId",
                new
                {
                    GiftCardId = redeem.GiftCardId,
                    Amount = redeem.Applied,
                    OrderId = orderId,
                    TenantId
                });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Gift card redeem failed for order {OrderId}", orderId);
        }
    }

    private async Task NotifyAdminNewOrderRegisteredAsync(
        string orderCode,
        Guid orderId,
        Guid userId,
        StripeCheckoutPendingPayload payload)
    {
        var user = await _connection.QueryFirstOrDefaultAsync(
            "SELECT name, email FROM users WHERE id = @Id",
            new { Id = userId });

        string? shippingAddress = null;
        if (payload.ShippingAddressId.HasValue)
        {
            var addr = await _connection.QueryFirstOrDefaultAsync(
                @"SELECT address_line1, address_line2, city, state, postal_code, country
                  FROM addresses WHERE id = @Id",
                new { Id = payload.ShippingAddressId.Value });
            if (addr != null)
            {
                shippingAddress = ShippingAddressFormatter.Format(
                    (string?)addr.address_line1,
                    (string?)addr.address_line2,
                    (string?)addr.city,
                    (string?)addr.state,
                    (string?)addr.postal_code,
                    (string?)addr.country);
            }
        }

        await _adminNotificationService.NotifyNewOrderAsync(
            new AdminNewOrderAlert(
                orderCode,
                payload.TotalAmount,
                payload.Items.Count,
                OrderStatus.Paid.ToString(),
                (string?)user?.name,
                (string?)user?.email,
                shippingAddress,
                "Card (Stripe)",
                IsGuest: false));
    }

    private Task NotifyAdminNewOrderGuestAsync(string orderCode, StripeCheckoutPendingPayload payload)
    {
        string? shippingAddress = null;
        if (payload.GuestAddress != null)
        {
            shippingAddress = ShippingAddressFormatter.Format(
                payload.GuestAddress.Line1,
                payload.GuestAddress.Line2,
                payload.GuestAddress.City,
                payload.GuestAddress.State,
                payload.GuestAddress.PostalCode,
                payload.GuestAddress.Country);
        }

        return _adminNotificationService.NotifyNewOrderAsync(
            new AdminNewOrderAlert(
                orderCode,
                payload.TotalAmount,
                payload.Items.Count,
                OrderStatus.Paid.ToString(),
                payload.GuestName,
                payload.GuestEmail,
                shippingAddress,
                "Card (Stripe)",
                IsGuest: true));
    }
}
