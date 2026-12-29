using ECommerce.Data;
using ECommerce.Models;
using ECommerce.Services.PaymentGateway;
using ECommerce.Utils;
using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;

namespace ECommerce.Services;

public class PaymentService : IPaymentService
{
    private readonly IDbConnection _connection;
    private readonly IStripeService _stripeService;
    private readonly ICartService _cartService;
    private readonly IOrderCodeService _orderCodeService;
    private readonly IAdminNotificationService _adminNotificationService;
    private readonly IEmailService _emailService;
    private readonly IStripeCheckoutFulfillmentService _stripeCheckoutFulfillment;
    private readonly IOrderLocationService _orderLocationService;
    private readonly ILogger<PaymentService> _logger;
    private readonly ITenantContext _tenantContext;
    private readonly IPaymentGatewayFactory _gatewayFactory;
    private readonly StripePaymentGateway _stripeGateway;
    private readonly RazorpayPaymentGateway _razorpayGateway;
    private readonly IReferralService _referrals;
    private readonly IGiftCardService _giftCards;
    private readonly IStoreSettingsService _storeSettings;

    private Guid TenantId => TenantScope.TenantId(_tenantContext);
    private Guid StoreId => TenantScope.StoreId(_tenantContext);

    public PaymentService(
        IDbConnection connection,
        IStripeService stripeService,
        ICartService cartService,
        IOrderCodeService orderCodeService,
        IAdminNotificationService adminNotificationService,
        IEmailService emailService,
        IStripeCheckoutFulfillmentService stripeCheckoutFulfillment,
        IOrderLocationService orderLocationService,
        ILogger<PaymentService> logger,
        ITenantContext tenantContext,
        IPaymentGatewayFactory gatewayFactory,
        StripePaymentGateway stripeGateway,
        RazorpayPaymentGateway razorpayGateway,
        IReferralService referrals,
        IGiftCardService giftCards,
        IStoreSettingsService storeSettings)
    {
        _connection = connection;
        _stripeService = stripeService;
        _cartService = cartService;
        _orderCodeService = orderCodeService;
        _adminNotificationService = adminNotificationService;
        _emailService = emailService;
        _referrals = referrals;
        _giftCards = giftCards;
        _stripeCheckoutFulfillment = stripeCheckoutFulfillment;
        _orderLocationService = orderLocationService;
        _logger = logger;
        _tenantContext = tenantContext;
        _gatewayFactory = gatewayFactory;
        _stripeGateway = stripeGateway;
        _razorpayGateway = razorpayGateway;
        _storeSettings = storeSettings;
    }

    private async Task<(string Region, string Currency)> ResolveStorePaymentAsync()
    {
        var cfg = await _storeSettings.GetCurrencySettingsAsync();
        var region = StoreCurrencyFx.NormalizeRegion(cfg.DefaultRegion);
        return (region, StoreCurrencyFx.PaymentCode(region));
    }

    public async Task<StripeCheckoutPendingPayload> BuildRegisteredCheckoutPayloadAsync(
        Guid userId,
        string? couponCode = null,
        Guid? shippingAddressId = null,
        string currency = "inr",
        string? giftCardCode = null)
    {
        var storePay = await ResolveStorePaymentAsync();
        currency = storePay.Currency;
        if (_connection.State != ConnectionState.Open)
        {
            _connection.Open();
        }

        var shippingCountry = await ResolveShippingCountryForUserAsync(userId, shippingAddressId);
        var cart = await _cartService.GetCartAsync(userId, couponCode, shippingCountry, giftCardCode);

        if (cart.Items.Count == 0)
        {
            throw new CartValidationException("Cart is empty");
        }

        if (shippingAddressId.HasValue && string.IsNullOrWhiteSpace(shippingCountry))
        {
            throw new CartValidationException("Shipping address not found.");
        }

        const int MAX_QUANTITY_PER_PRODUCT = 10;
        foreach (var cartItem in cart.Items)
        {
            if (cartItem.Quantity > MAX_QUANTITY_PER_PRODUCT)
            {
                throw new CartValidationException(
                    $"Maximum quantity allowed per product is {MAX_QUANTITY_PER_PRODUCT}. Product {cartItem.Product?.Name ?? cartItem.ProductId.ToString()} has quantity {cartItem.Quantity}.");
            }
        }

        return new StripeCheckoutPendingPayload
        {
            Kind = StripeCheckoutPendingPayload.KindRegistered,
            UserId = userId,
            TotalAmount = cart.Total,
            TaxAmount = cart.Tax,
            ShippingAmount = cart.Shipping,
            DiscountAmount = cart.Discount,
            GiftCardAmount = cart.GiftCardCredit,
            GiftCardCode = cart.AppliedGiftCardCode,
            Currency = string.IsNullOrWhiteSpace(currency) ? "inr" : currency.ToLowerInvariant(),
            CouponId = cart.AppliedCoupon?.Id,
            ShippingAddressId = shippingAddressId,
            Items = cart.Items.Select(ci => new PendingCheckoutLineItem
            {
                ProductId = ci.ProductId,
                Quantity = ci.Quantity,
                UnitPrice = ci.Product != null
                    ? ProductPricingRules.ResolveUnitPrice(ci.Product, ci.SelectedColor, ci.SelectedSize)
                    : 0,
                SelectedColor = ci.SelectedColor,
                SelectedSize = ci.SelectedSize,
                CustomNumber = ci.CustomNumber,
                WritingColor = ci.WritingColor
            }).ToList()
        };
    }

    public async Task<PaymentIntentWithOrderResult> CreatePaymentIntentWithOrderAsync(
        Guid userId,
        decimal amount,
        string currency,
        string? couponCode = null,
        Guid? shippingAddressId = null,
        decimal? checkoutLatitude = null,
        decimal? checkoutLongitude = null,
        string? giftCardCode = null)
    {
        var payload = await BuildRegisteredCheckoutPayloadAsync(
            userId, couponCode, shippingAddressId, currency, giftCardCode);
        payload.CheckoutLatitude = checkoutLatitude;
        payload.CheckoutLongitude = checkoutLongitude;

        if (Math.Abs(amount - payload.TotalAmount) > 0.01m)
        {
            throw new AmountMismatchException(payload.TotalAmount, amount);
        }

        var storePay = await ResolveStorePaymentAsync();
        var chargeAmount = StoreCurrencyFx.FromUsd(payload.TotalAmount, storePay.Region);
        payload.Currency = storePay.Currency;

        // PaymentIntent / order via configured gateway (tenant → platform → env fallback).
        var resolved = await _gatewayFactory.ResolveAsync(TenantId);
        if (resolved == null)
        {
            throw new InvalidOperationException(
                "No payment gateway configured. Set Razorpay or Stripe under Platform → Gateways.");
        }

        var (gateway, credentials) = resolved.Value;
        if (gateway.ProviderId == "razorpay")
        {
            var (orderId, keyId) = await _razorpayGateway.CreateStoreOrderAsync(
                credentials, chargeAmount, storePay.Currency, $"ord-{userId:N}"[..32]);
            await _stripeCheckoutFulfillment.SavePendingCheckoutAsync(orderId, payload);
            // ClientSecret carries Razorpay order id; frontend uses publishable key from billing/gateway.
            return new PaymentIntentWithOrderResult(
                $"razorpay:{keyId}:{orderId}",
                orderId,
                null);
        }

        var paymentIntent = await _stripeGateway.CreatePaymentIntentAsync(credentials, chargeAmount, storePay.Currency);
        await _stripeCheckoutFulfillment.SavePendingCheckoutAsync(paymentIntent.PaymentIntentId, payload);

        return new PaymentIntentWithOrderResult(
            paymentIntent.ClientSecret,
            paymentIntent.PaymentIntentId,
            null);
    }

    public async Task<(string SessionId, string Url)> CreateHostedCheckoutAsync(
        Guid userId,
        StripeCheckoutPendingPayload payload)
    {
        var resolved = await _gatewayFactory.ResolveAsync(TenantId);
        if (resolved == null)
        {
            throw new InvalidOperationException(
                "No payment gateway configured. Set Razorpay or Stripe under Platform → Gateways.");
        }

        var (gateway, credentials) = resolved.Value;
        var storePay = await ResolveStorePaymentAsync();
        var chargeAmount = StoreCurrencyFx.FromUsd(payload.TotalAmount, storePay.Region);
        payload.Currency = storePay.Currency;
        if (gateway.ProviderId == "razorpay")
        {
            var checkout = await _razorpayGateway.CreateOneTimePaymentAsync(
                credentials,
                new GatewayCheckoutRequest
                {
                    Amount = chargeAmount,
                    Currency = storePay.Currency,
                    Description = "Order total",
                    ReferenceId = $"store-{userId:N}"[..36],
                    Metadata = new Dictionary<string, string> { ["userId"] = userId.ToString() }
                });
            var orderId = checkout.ProviderOrderId ?? Guid.NewGuid().ToString("N");
            await _stripeCheckoutFulfillment.SaveHostedCheckoutPendingAsync(orderId, payload);
            return (orderId, checkout.CheckoutUrl ?? $"/cart?razorpay_order={orderId}");
        }

        var session = await _stripeGateway.CreateStoreCheckoutSessionAsync(
            credentials, chargeAmount, storePay.Currency, userId.ToString());
        await _stripeCheckoutFulfillment.SaveHostedCheckoutPendingAsync(session.ProviderOrderId!, payload);
        return (session.ProviderOrderId!, session.CheckoutUrl!);
    }

    public async Task<CodOrderResult> CreateCodOrderAsync(
        Guid userId,
        decimal amount,
        string currency,
        string? couponCode = null,
        Guid? shippingAddressId = null,
        decimal? checkoutLatitude = null,
        decimal? checkoutLongitude = null,
        string? giftCardCode = null)
    {
        var storePay = await ResolveStorePaymentAsync();
        currency = storePay.Currency;

        var codSetting = await _connection.QueryFirstOrDefaultAsync<string>(
            "SELECT value FROM store_settings WHERE key = 'cod_enabled' AND tenant_id = @TenantId",
            new { TenantId });
        var codEnabled = string.Equals(codSetting, "true", StringComparison.OrdinalIgnoreCase)
            || codSetting == "1";
        if (!codEnabled)
        {
            throw new InvalidOperationException("Cash on delivery is not enabled for this store.");
        }

        // Ensure connection is open
        if (_connection.State != ConnectionState.Open)
        {
            _connection.Open();
        }

        // Check if user is blocked from ordering
        var userCheck = await _connection.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT 
                order_blocked_until AS OrderBlockedUntil
              FROM users WHERE id = @UserId",
            new { UserId = userId });

        if (userCheck != null && userCheck.OrderBlockedUntil != null)
        {
            var blockedUntil = (DateTime)userCheck.OrderBlockedUntil;
            if (blockedUntil > DateTime.UtcNow)
            {
                throw new OrderBlockedException(blockedUntil);
            }
        }

        // Get user info before transaction
        var user = await _connection.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT 
                email AS Email,
                name AS Name
              FROM users WHERE id = @UserId",
            new { UserId = userId });

        var shippingCountry = await ResolveShippingCountryForUserAsync(userId, shippingAddressId);
        var cart = await _cartService.GetCartAsync(userId, couponCode, shippingCountry, giftCardCode);

        if (cart.Items.Count == 0)
        {
            throw new CartValidationException("Cart is empty");
        }

        if (shippingAddressId.HasValue && string.IsNullOrWhiteSpace(shippingCountry))
        {
            throw new CartValidationException("Shipping address not found.");
        }

        // Verify the amount matches cart total
        var expectedTotal = cart.Total;
        if (Math.Abs(amount - expectedTotal) > 0.01m)
        {
            throw new AmountMismatchException(expectedTotal, amount);
        }

        // Generate order code
        var orderCode = await _orderCodeService.GenerateOrderCodeAsync();

        // Create order
        var orderId = Guid.NewGuid();
        var order = new Order
        {
            Id = orderId,
            OrderCode = orderCode,
            UserId = userId,
            TotalAmount = cart.Total,
            Status = OrderStatus.Pending,
            CouponId = cart.AppliedCoupon?.Id,
            StripePaymentIntentId = null, // No Stripe for COD
            ShippingAddressId = shippingAddressId,
            CreatedAt = DateTime.UtcNow
        };

        using var transaction = _connection.BeginTransaction();
        try
        {
            // Insert order
            await _connection.ExecuteAsync(@"
                INSERT INTO orders (id, order_code, user_id, total_amount, tax_amount, shipping_amount, discount_amount, gift_card_amount, status, coupon_id, stripe_payment_intent_id, shipping_address_id, tenant_id, store_id, created_at)
                VALUES (@Id, @OrderCode, @UserId, @TotalAmount, @TaxAmount, @ShippingAmount, @DiscountAmount, @GiftCardAmount, @Status, @CouponId, @StripePaymentIntentId, @ShippingAddressId, @TenantId, @StoreId, @CreatedAt)",
                new
                {
                    order.Id,
                    OrderCode = order.OrderCode,
                    order.UserId,
                    TotalAmount = order.TotalAmount,
                    TaxAmount = cart.Tax,
                    ShippingAmount = cart.Shipping,
                    DiscountAmount = cart.Discount,
                    GiftCardAmount = cart.GiftCardCredit,
                    Status = order.Status.ToString(),
                    order.CouponId,
                    StripePaymentIntentId = (string?)null,
                    order.ShippingAddressId,
                    TenantId,
                    StoreId,
                    order.CreatedAt
                }, transaction);

            // Check for high volume order and notify admin
            if (order.TotalAmount >= 1000m || cart.Items.Count >= 20)
            {
                await _adminNotificationService.NotifyHighVolumeOrderAsync(
                    order.OrderCode,
                    order.TotalAmount,
                    cart.Items.Count);
            }

            // Insert order items
            const int MAX_QUANTITY_PER_PRODUCT = 10;
            foreach (var cartItem in cart.Items)
            {
                // Validate maximum quantity per product
                if (cartItem.Quantity > MAX_QUANTITY_PER_PRODUCT)
                {
                    throw new CartValidationException($"Maximum quantity allowed per product is {MAX_QUANTITY_PER_PRODUCT}. Product {cartItem.Product?.Name ?? cartItem.ProductId.ToString()} has quantity {cartItem.Quantity}.");
                }

                var orderItem = new OrderItem
                {
                    Id = Guid.NewGuid(),
                    OrderId = order.Id,
                    ProductId = cartItem.ProductId,
                    Quantity = cartItem.Quantity,
                    Price = cartItem.Product != null
                        ? ProductPricingRules.ResolveUnitPrice(cartItem.Product, cartItem.SelectedColor, cartItem.SelectedSize)
                        : 0,
                    SelectedColor = cartItem.SelectedColor,
                    SelectedSize = cartItem.SelectedSize,
                    CustomNumber = cartItem.CustomNumber,
                    WritingColor = cartItem.WritingColor
                };

                // Decrement stock atomically (same guard as Stripe fulfillment); variant-aware
                await ProductInventory.SetReasonAsync(_connection, transaction, "order");
                var stockOk = await ProductInventory.TryDecrementAsync(
                    _connection, transaction, cartItem.ProductId, cartItem.Quantity,
                    cartItem.SelectedColor, cartItem.SelectedSize, TenantId, StoreId);

                if (!stockOk)
                {
                    throw new InsufficientStockException(
                        cartItem.Product?.Name ?? cartItem.ProductId.ToString(),
                        cartItem.Product?.AvailableQuantity ?? 0);
                }

                await _connection.ExecuteAsync(@"
                    INSERT INTO order_items (id, order_id, product_id, quantity, price, selected_color, selected_size, custom_number, writing_color, created_at)
                    VALUES (@Id, @OrderId, @ProductId, @Quantity, @Price, @SelectedColor, @SelectedSize, @CustomNumber, @WritingColor, @CreatedAt)",
                    new
                    {
                        orderItem.Id,
                        OrderId = orderItem.OrderId,
                        ProductId = orderItem.ProductId,
                        orderItem.Quantity,
                        orderItem.Price,
                        orderItem.SelectedColor,
                        orderItem.SelectedSize,
                        orderItem.CustomNumber,
                        orderItem.WritingColor,
                        CreatedAt = DateTime.UtcNow
                    }, transaction);
            }

            // Create payment record for COD
            var payment = new Payment
            {
                Id = Guid.NewGuid(),
                OrderId = order.Id,
                StripePaymentId = $"COD-{orderCode}", // Unique identifier for COD
                Amount = order.TotalAmount,
                Status = PaymentStatus.Pending, // Will be marked as completed when order is delivered
                PaymentMethod = "COD",
                Currency = currency,
                CreatedAt = DateTime.UtcNow
            };

            await _connection.ExecuteAsync(@"
                INSERT INTO payments (id, order_id, stripe_payment_id, amount, status, payment_method, currency, tenant_id, created_at)
                VALUES (@Id, @OrderId, @StripePaymentId, @Amount, @Status, @PaymentMethod, @Currency, @TenantId, @CreatedAt)",
                new
                {
                    payment.Id,
                    OrderId = payment.OrderId,
                    StripePaymentId = payment.StripePaymentId,
                    payment.Amount,
                    Status = payment.Status.ToString(),
                    payment.PaymentMethod,
                    payment.Currency,
                    TenantId,
                    payment.CreatedAt
                }, transaction);

            await _orderLocationService.SaveCheckoutCoordinatesAsync(
                orderId,
                checkoutLatitude,
                checkoutLongitude,
                transaction);

            // Clear cart
            await _cartService.ClearCartAsync(userId);

            transaction.Commit();
            _orderLocationService.ScheduleShippingGeocodeForOrder(orderId, shippingAddressId);
        }
        catch
        {
            transaction.Rollback();
            throw;
        }

        if (!string.IsNullOrWhiteSpace(cart.AppliedGiftCardCode) && cart.GiftCardCredit > 0)
        {
            try
            {
                var redeem = await _giftCards.RedeemAsync(
                    TenantId, cart.AppliedGiftCardCode!, cart.GiftCardCredit, orderId, userId);
                if (redeem.GiftCardId != Guid.Empty)
                {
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
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Gift card redeem failed for COD order {OrderId}", orderId);
            }
        }

        // Send order confirmation email (outside transaction)
        try
        {
            if (user != null)
            {
                var orderItems = cart.Items.Select(item => new OrderItemInfo(
                    item.Product?.Name ?? "Product",
                    item.Quantity,
                    item.Product != null
                        ? ProductPricingRules.ResolveUnitPrice(item.Product, item.SelectedColor, item.SelectedSize)
                        : 0
                )).ToList();

                var shippingAddress = await LoadFormattedShippingAddressAsync(shippingAddressId);

                await _emailService.SendOrderConfirmationAsync(
                    user.Email,
                    orderCode,
                    order.TotalAmount,
                    orderItems,
                    new OrderConfirmationExtras(
                        CustomerName: (string?)user.Name,
                        ShippingAddress: shippingAddress,
                        PaymentMethod: "Cash on delivery"));

                await _adminNotificationService.NotifyNewOrderAsync(
                    new AdminNewOrderAlert(
                        orderCode,
                        order.TotalAmount,
                        cart.Items.Count,
                        OrderStatus.Pending.ToString(),
                        (string?)user.Name,
                        (string?)user.Email,
                        shippingAddress,
                        "Cash on delivery",
                        IsGuest: false));

                await _referrals.TryRewardReferrerOnFirstOrderAsync(TenantId, userId, orderId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send order confirmation email");
        }

        return new CodOrderResult(
            orderCode,
            orderId,
            "Order placed successfully. Payment will be collected on delivery.");
    }

    private async Task<string?> ResolveShippingCountryForUserAsync(Guid userId, Guid? shippingAddressId)
    {
        if (!shippingAddressId.HasValue)
        {
            return null;
        }

        return await _connection.QueryFirstOrDefaultAsync<string>(
            @"SELECT country FROM addresses WHERE id = @Id AND user_id = @UserId",
            new { Id = shippingAddressId.Value, UserId = userId });
    }

    private async Task<string?> LoadFormattedShippingAddressAsync(Guid? shippingAddressId)
    {
        if (!shippingAddressId.HasValue)
        {
            return null;
        }

        var row = await _connection.QueryFirstOrDefaultAsync(
            @"SELECT address_line1, address_line2, city, state, postal_code, country
              FROM addresses WHERE id = @Id",
            new { Id = shippingAddressId.Value });

        if (row == null)
        {
            return null;
        }

        return ShippingAddressFormatter.Format(
            (string?)row.address_line1,
            (string?)row.address_line2,
            (string?)row.city,
            (string?)row.state,
            (string?)row.postal_code,
            (string?)row.country);
    }
}

