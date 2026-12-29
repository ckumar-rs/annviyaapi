using ECommerce.DTOs;
using ECommerce.Models;
using ECommerce.Utils;
using System.Data;
using Dapper;

namespace ECommerce.Services;

public class GuestService : IGuestService
{
    private readonly IDbConnection _connection;
    private readonly IStripeService _stripeService;
    private readonly IOrderCodeService _orderCodeService;
    private readonly ICouponService _couponService;
    private readonly ICartService _cartService;
    private readonly IProductService _productService;
    private readonly IStripeCheckoutFulfillmentService _stripeCheckoutFulfillment;
    private readonly IOrderLocationService _orderLocationService;
    private readonly IStoreSettingsService _storeSettings;
    private readonly ITenantContext _tenantContext;

    private const int MaxQuantityPerProduct = 50;
    private Guid TenantId => TenantScope.TenantId(_tenantContext);
    private Guid StoreId => TenantScope.StoreId(_tenantContext);

    public GuestService(
        IDbConnection connection,
        IStripeService stripeService,
        IOrderCodeService orderCodeService,
        ICouponService couponService,
        ICartService cartService,
        IProductService productService,
        IStripeCheckoutFulfillmentService stripeCheckoutFulfillment,
        IOrderLocationService orderLocationService,
        IStoreSettingsService storeSettings,
        ITenantContext tenantContext)
    {
        _connection = connection;
        _stripeService = stripeService;
        _orderCodeService = orderCodeService;
        _couponService = couponService;
        _cartService = cartService;
        _productService = productService;
        _stripeCheckoutFulfillment = stripeCheckoutFulfillment;
        _orderLocationService = orderLocationService;
        _storeSettings = storeSettings;
        _tenantContext = tenantContext;
    }

    public async Task<GuestCheckoutPreviewResponse> PreviewGuestCheckoutAsync(
        List<GuestOrderItemRequest> items,
        string? couponCode,
        string? shippingCountry)
    {
        var guestItems = items
            .Select(i => new GuestOrderItem(
                i.ProductId, i.Name, i.Price, i.Quantity,
                i.SelectedColor, i.SelectedSize, i.CustomNumber, i.WritingColor))
            .ToList();
        var (subtotal, tax, shipping, total, couponId, _) = await ComputeGuestTotalsAsync(
            guestItems,
            couponCode,
            shippingCountry,
            validate: true);
        return new GuestCheckoutPreviewResponse(subtotal, tax, shipping, total, couponId.HasValue);
    }

    /// <summary>Server-side prices from catalog; validates stock/customization when validate is true.</summary>
    private async Task<(decimal Subtotal, decimal Tax, decimal Shipping, decimal Total, Guid? CouponId, List<PendingCheckoutLineItem> Lines)> ComputeGuestTotalsAsync(
        List<GuestOrderItem> items,
        string? couponCode,
        string? shippingCountry,
        bool validate)
    {
        if (items == null || items.Count == 0)
        {
            throw new CartValidationException("Cart is empty.");
        }

        decimal subtotal = 0;
        var lines = new List<PendingCheckoutLineItem>();

        foreach (var item in items)
        {
            var product = await _productService.GetProductByIdAsync(item.ProductId);
            if (product == null || !product.IsActive)
            {
                throw new ProductNotFoundException(item.ProductId.ToString());
            }

            if (validate)
            {
                if (ProductVariantRules.HasVariants(product) && ProductVariantRules.Find(product, item.SelectedColor, item.SelectedSize) == null)
                {
                    throw new CartValidationException($"That combination is not available for {product.Name}.");
                }

                var availableForSelection = ProductVariantRules.AvailableFor(product, item.SelectedColor, item.SelectedSize);
                if (availableForSelection < item.Quantity)
                {
                    throw new InsufficientStockException(product.Name, availableForSelection);
                }

                var normalizedNumber = ProductCustomizationRules.NormalizeNumber(item.CustomNumber);
                var normalizedWriting = ProductCustomizationRules.NormalizeWritingColor(product, item.WritingColor);
                ProductCustomizationRules.ValidateForCart(
                    product,
                    item.SelectedColor,
                    normalizedNumber,
                    normalizedWriting);

                if (!string.IsNullOrEmpty(item.SelectedColor) && product.Colors.Count > 0
                    && !product.Colors.Any(c => c.Equals(item.SelectedColor, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new CartValidationException($"Color '{item.SelectedColor}' is not available for this product.");
                }

                if (!string.IsNullOrWhiteSpace(item.SelectedSize) && product.Sizes.Count > 0
                    && !product.Sizes.Any(s => s.Equals(item.SelectedSize.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    throw new CartValidationException($"Size '{item.SelectedSize}' is not available for this product.");
                }
            }

            var unitPrice = ProductPricingRules.ResolveUnitPrice(product, item.SelectedColor, item.SelectedSize);
            subtotal += unitPrice * item.Quantity;
            lines.Add(new PendingCheckoutLineItem
            {
                ProductId = item.ProductId,
                Quantity = item.Quantity,
                UnitPrice = unitPrice,
                SelectedColor = item.SelectedColor,
                SelectedSize = item.SelectedSize?.Trim(),
                CustomNumber = ProductCustomizationRules.NormalizeNumber(item.CustomNumber),
                WritingColor = ProductCustomizationRules.NormalizeWritingColor(product, item.WritingColor)
            });
        }

        decimal tax = await _cartService.CalculateTaxAsync(subtotal);
        decimal shipping = 0m;
        if (!string.IsNullOrWhiteSpace(shippingCountry))
        {
            shipping = await _cartService.CalculateShippingAsync(shippingCountry);
        }

        decimal discountedSubtotal = subtotal;
        Guid? couponId = null;

        if (!string.IsNullOrEmpty(couponCode))
        {
            try
            {
                discountedSubtotal = await _couponService.ApplyCouponAsync(couponCode, subtotal);
                couponId = await _connection.QueryFirstOrDefaultAsync<Guid?>(
                    "SELECT id FROM coupons WHERE UPPER(code) = UPPER(@Code) AND is_active = TRUE AND tenant_id = @TenantId",
                    new { Code = couponCode, TenantId });
            }
            catch
            {
                // Coupon invalid, keep original subtotal
            }
        }

        var total = discountedSubtotal + tax + shipping;
        return (subtotal, tax, shipping, total, couponId, lines);
    }

    public async Task<GuestOrderResult> CreateGuestOrderAsync(
        string email,
        string name,
        List<GuestOrderItem> items,
        decimal totalAmount,
        string currency,
        string? couponCode,
        GuestAddress shippingAddress,
        decimal? checkoutLatitude = null,
        decimal? checkoutLongitude = null,
        string? paymentMethod = null)
    {
        var (_, _, _, total, couponId, lines) = await ComputeGuestTotalsAsync(
            items,
            couponCode,
            shippingAddress.Country,
            validate: true);

        if (Math.Abs(totalAmount - total) > 0.01m)
        {
            throw new AmountMismatchException(total, totalAmount);
        }

        var method = (paymentMethod ?? "card").Trim().ToLowerInvariant();
        if (method is "cod" or "cash_on_delivery")
        {
            var storefront = await _storeSettings.GetStorefrontSettingsAsync();
            if (!storefront.CodEnabled)
            {
                throw new InvalidOperationException("Cash on delivery is not enabled for this store.");
            }

            var codCurrencyCfg = await _storeSettings.GetCurrencySettingsAsync();
            currency = StoreCurrencyFx.PaymentCode(codCurrencyCfg.DefaultRegion);
            return await CreateGuestCodOrderAsync(
                email,
                name,
                total,
                currency,
                couponId,
                lines,
                shippingAddress,
                checkoutLatitude,
                checkoutLongitude);
        }

        var currencyCfg = await _storeSettings.GetCurrencySettingsAsync();
        var region = StoreCurrencyFx.NormalizeRegion(currencyCfg.DefaultRegion);
        currency = StoreCurrencyFx.PaymentCode(region);
        var chargeAmount = StoreCurrencyFx.FromUsd(total, region);
        var paymentIntent = await _stripeService.CreatePaymentIntentAsync(chargeAmount, currency);

        var payload = new StripeCheckoutPendingPayload
        {
            Kind = StripeCheckoutPendingPayload.KindGuest,
            GuestEmail = email.Trim(),
            GuestName = name.Trim(),
            TotalAmount = total,
            Currency = currency,
            CouponId = couponId,
            GuestAddress = new GuestPendingAddress
            {
                Line1 = shippingAddress.AddressLine1,
                Line2 = shippingAddress.AddressLine2,
                City = shippingAddress.City,
                State = shippingAddress.State,
                PostalCode = shippingAddress.PostalCode,
                Country = shippingAddress.Country,
                Phone = shippingAddress.Phone.Trim()
            },
            Items = lines,
            CheckoutLatitude = checkoutLatitude,
            CheckoutLongitude = checkoutLongitude
        };

        await _stripeCheckoutFulfillment.SavePendingCheckoutAsync(paymentIntent.PaymentIntentId, payload);

        return new GuestOrderResult(
            null,
            paymentIntent.ClientSecret,
            paymentIntent.PaymentIntentId,
            null);
    }

    private async Task<GuestOrderResult> CreateGuestCodOrderAsync(
        string email,
        string name,
        decimal total,
        string currency,
        Guid? couponId,
        List<PendingCheckoutLineItem> lines,
        GuestAddress shippingAddress,
        decimal? checkoutLatitude,
        decimal? checkoutLongitude)
    {
        var orderCode = await _orderCodeService.GenerateOrderCodeAsync();
        var orderId = Guid.NewGuid();
        var shippingAddressId = Guid.NewGuid();

        if (_connection.State != ConnectionState.Open)
        {
            _connection.Open();
        }

        using var transaction = _connection.BeginTransaction();
        try
        {
            await _connection.ExecuteAsync(@"
                INSERT INTO addresses (id, user_id, tenant_id, address_line1, address_line2, city, state, postal_code, country, phone, is_default, created_at)
                VALUES (@Id, NULL, @TenantId, @Line1, @Line2, @City, @State, @PostalCode, @Country, @Phone, FALSE, @CreatedAt)",
                new
                {
                    Id = shippingAddressId,
                    TenantId,
                    Line1 = shippingAddress.AddressLine1,
                    Line2 = shippingAddress.AddressLine2,
                    City = shippingAddress.City,
                    State = shippingAddress.State,
                    PostalCode = shippingAddress.PostalCode,
                    Country = shippingAddress.Country,
                    Phone = shippingAddress.Phone.Trim(),
                    CreatedAt = DateTime.UtcNow
                }, transaction);

            await _connection.ExecuteAsync(@"
                INSERT INTO orders (id, order_code, user_id, guest_email, guest_name, total_amount, status, coupon_id, stripe_payment_intent_id, shipping_address_id, tenant_id, store_id, created_at)
                VALUES (@Id, @OrderCode, NULL, @GuestEmail, @GuestName, @TotalAmount, @Status, @CouponId, NULL, @ShippingAddressId, @TenantId, @StoreId, @CreatedAt)",
                new
                {
                    Id = orderId,
                    OrderCode = orderCode,
                    GuestEmail = email.Trim(),
                    GuestName = name.Trim(),
                    TotalAmount = total,
                    Status = OrderStatus.Pending.ToString(),
                    CouponId = couponId,
                    ShippingAddressId = shippingAddressId,
                    TenantId,
                    StoreId,
                    CreatedAt = DateTime.UtcNow
                }, transaction);

            foreach (var line in lines)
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
                INSERT INTO payments (id, order_id, stripe_payment_id, amount, status, payment_method, currency, tenant_id, created_at)
                VALUES (@Id, @OrderId, @StripePaymentId, @Amount, @Status, @PaymentMethod, @Currency, @TenantId, @CreatedAt)",
                new
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    StripePaymentId = $"COD-{orderCode}",
                    Amount = total,
                    Status = PaymentStatus.Pending.ToString(),
                    PaymentMethod = "COD",
                    Currency = currency,
                    TenantId,
                    CreatedAt = DateTime.UtcNow
                }, transaction);

            await _orderLocationService.SaveCheckoutCoordinatesAsync(
                orderId,
                checkoutLatitude,
                checkoutLongitude,
                transaction);

            transaction.Commit();
            _orderLocationService.ScheduleShippingGeocodeForOrder(orderId, shippingAddressId);
        }
        catch
        {
            transaction.Rollback();
            throw;
        }

        return new GuestOrderResult(orderCode, null, null, orderId, IsCod: true);
    }

    public async Task<string?> GetOrderCodeByPaymentIntentAsync(string paymentIntentId)
    {
        return await _connection.QueryFirstOrDefaultAsync<string>(
            "SELECT order_code FROM orders WHERE stripe_payment_intent_id = @Pi AND tenant_id = @TenantId",
            new { Pi = paymentIntentId, TenantId });
    }

    public Task<GuestOrder?> GetGuestOrderAsync(string orderCode) =>
        LoadGuestOrderAsync(orderCode, email: null);

    public Task<GuestOrder?> GetGuestOrderAsync(string orderCode, string email) =>
        LoadGuestOrderAsync(orderCode, email);

    private async Task<GuestOrder?> LoadGuestOrderAsync(string orderCode, string? email)
    {
        var order = await _connection.QueryFirstOrDefaultAsync(
            @"SELECT * FROM orders WHERE order_code = @OrderCode AND tenant_id = @TenantId",
            new { OrderCode = orderCode, TenantId });

        if (order == null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(email))
        {
            var expected = ((string?)order.guest_email ?? "").Trim();
            if (string.IsNullOrWhiteSpace(expected))
            {
                expected = await _connection.ExecuteScalarAsync<string>(
                    "SELECT email FROM users WHERE id = @UserId",
                    new { UserId = (Guid?)order.user_id }) ?? "";
            }
            if (!string.Equals(expected.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        var orderItems = (await _connection.QueryAsync<OrderItem>(
            @"SELECT
                id AS Id,
                order_id AS OrderId,
                product_id AS ProductId,
                quantity AS Quantity,
                price AS Price,
                selected_color AS SelectedColor,
                selected_size AS SelectedSize,
                custom_number AS CustomNumber,
                writing_color AS WritingColor
              FROM order_items WHERE order_id = @OrderId",
            new { OrderId = order.id })).ToList();

        foreach (var item in orderItems)
        {
            item.Product = await _productService.GetProductByIdAsync(item.ProductId);
        }

        return new GuestOrder(
            order.order_code,
            order.guest_email,
            order.total_amount,
            order.status,
            order.tracking_number,
            order.tracking_url,
            orderItems.ToList(),
            order.id,
            order.created_at,
            order.updated_at);
    }

    public async Task<OrderTrackingInfo?> TrackGuestOrderAsync(string orderCode)
    {
        var order = await _connection.QueryFirstOrDefaultAsync(
            @"SELECT order_code, status, tracking_number, tracking_url, created_at, updated_at
              FROM orders
              WHERE order_code = @OrderCode AND tenant_id = @TenantId",
            new { OrderCode = orderCode, TenantId });

        if (order == null)
        {
            return null;
        }

        return new OrderTrackingInfo(
            order.order_code,
            order.status,
            order.tracking_number,
            order.tracking_url,
            order.created_at,
            order.updated_at);
    }
}
