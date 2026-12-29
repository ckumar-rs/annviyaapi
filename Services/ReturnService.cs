using System.Data;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Models;

namespace ECommerce.Services;

public interface IReturnService
{
    Task<OrderReturnResponse> RequestAsync(Guid tenantId, Guid userId, Guid orderId, CreateOrderReturnRequest request);
    Task<OrderReturnResponse> RequestGuestAsync(Guid tenantId, string orderCode, string email, CreateOrderReturnRequest request);
    Task<IReadOnlyList<OrderReturnResponse>> ListForUserAsync(Guid tenantId, Guid userId);
    Task<IReadOnlyList<OrderReturnResponse>> ListForOrderAsync(Guid tenantId, Guid userId, Guid orderId);
    Task<IReadOnlyList<OrderReturnResponse>> ListForGuestOrderAsync(Guid tenantId, string orderCode, string email);
    Task<OrderReturnResponse> CancelAsync(Guid tenantId, Guid userId, Guid returnId);
    Task<OrderReturnResponse> CancelGuestAsync(Guid tenantId, Guid returnId, string email);
    Task<IReadOnlyList<OrderReturnResponse>> AdminListAsync(Guid tenantId, int take = 100);
    Task<OrderReturnResponse> SetStatusAsync(Guid tenantId, Guid returnId, UpdateOrderReturnStatusRequest request);
    Task<ReturnScanMatch?> ScanAsync(Guid tenantId, Guid returnId, string code);
}

public class ReturnService : IReturnService
{
    private const int ReturnWindowDays = 30;

    private static readonly Dictionary<string, HashSet<string>> AdminTransitions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Requested"] = new(StringComparer.OrdinalIgnoreCase) { "Approved", "Rejected" },
        ["Approved"] = new(StringComparer.OrdinalIgnoreCase) { "Received", "Cancelled" },
        ["Received"] = new(StringComparer.OrdinalIgnoreCase) { "Refunded" },
    };

    private readonly IDbConnection _db;
    private readonly ITenantContext _tenant;
    private readonly IStripeService _stripe;
    private readonly IGiftCardService _giftCards;
    private readonly ILogger<ReturnService> _logger;

    public ReturnService(
        IDbConnection db,
        ITenantContext tenant,
        IStripeService stripe,
        IGiftCardService giftCards,
        ILogger<ReturnService> logger)
    {
        _db = db;
        _tenant = tenant;
        _stripe = stripe;
        _giftCards = giftCards;
        _logger = logger;
    }

    private Guid StoreId => TenantScope.StoreId(_tenant);

    public async Task<OrderReturnResponse> RequestAsync(
        Guid tenantId,
        Guid userId,
        Guid orderId,
        CreateOrderReturnRequest request)
    {
        var order = await _db.QueryFirstOrDefaultAsync<OrderRow>(@"
            SELECT id AS Id, status AS Status, order_code AS OrderCode, store_id AS StoreId,
                   created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM orders
            WHERE id = @OrderId AND tenant_id = @TenantId AND user_id = @UserId",
            new { OrderId = orderId, TenantId = tenantId, UserId = userId });

        if (order == null || order.Id == Guid.Empty)
            throw new InvalidOperationException("Order not found.");

        return await RequestForOrderAsync(tenantId, userId, order, request);
    }

    public async Task<OrderReturnResponse> RequestGuestAsync(
        Guid tenantId,
        string orderCode,
        string email,
        CreateOrderReturnRequest request)
    {
        var order = await LoadGuestOrderRowAsync(tenantId, orderCode, email);
        return await RequestForOrderAsync(tenantId, order.UserId, order, request);
    }

    private async Task<OrderReturnResponse> RequestForOrderAsync(
        Guid tenantId,
        Guid? userId,
        OrderRow order,
        CreateOrderReturnRequest request)
    {
        var orderId = order.Id;
        var status = order.Status ?? "";
        if (!string.Equals(status, "Delivered", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(status, "Shipped", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Returns can only be requested for shipped or delivered orders.");
        }

        var windowStart = order.UpdatedAt ?? order.CreatedAt;
        if (windowStart < DateTime.UtcNow.AddDays(-ReturnWindowDays))
        {
            throw new InvalidOperationException($"Returns must be requested within {ReturnWindowDays} days.");
        }

        var reason = (request.Reason ?? "").Trim();
        if (reason.Length < 3)
            throw new InvalidOperationException("Please provide a short reason for the return.");

        var orderItems = (await _db.QueryAsync<OrderItemRow>(@"
            SELECT oi.id AS Id, oi.product_id AS ProductId, oi.quantity AS Quantity, oi.price AS Price,
                   oi.selected_color AS SelectedColor, oi.selected_size AS SelectedSize
            FROM order_items oi
            WHERE oi.order_id = @OrderId",
            new { OrderId = orderId })).ToList();

        if (orderItems.Count == 0)
            throw new InvalidOperationException("This order has no items to return.");

        var alreadyReturned = (await _db.QueryAsync<(Guid OrderItemId, int Qty)>(@"
            SELECT i.order_item_id AS OrderItemId, COALESCE(SUM(i.quantity), 0)::int AS Qty
            FROM order_return_items i
            JOIN order_returns r ON r.id = i.return_id
            WHERE r.tenant_id = @TenantId AND r.order_id = @OrderId
              AND r.status NOT IN ('Rejected', 'Cancelled')
            GROUP BY i.order_item_id",
            new { TenantId = tenantId, OrderId = orderId }))
            .ToDictionary(x => x.OrderItemId, x => x.Qty);

        var requested = request.Items?.Where(i => i.Quantity > 0).ToList();
        if (requested == null || requested.Count == 0)
        {
            requested = orderItems
                .Select(oi => new CreateOrderReturnItemRequest
                {
                    OrderItemId = oi.Id,
                    Quantity = oi.Quantity - alreadyReturned.GetValueOrDefault(oi.Id),
                })
                .Where(i => i.Quantity > 0)
                .ToList();
        }

        if (requested.Count == 0)
            throw new InvalidOperationException("Every item on this order has already been returned.");

        var lines = new List<OrderItemRow>();
        foreach (var line in requested)
        {
            var item = orderItems.FirstOrDefault(oi => oi.Id == line.OrderItemId)
                ?? throw new InvalidOperationException("That item is not on this order.");
            var remaining = item.Quantity - alreadyReturned.GetValueOrDefault(item.Id);
            if (line.Quantity > remaining)
                throw new InvalidOperationException($"You can return at most {remaining} of that item.");
            item.ReturnQuantity = line.Quantity;
            lines.Add(item);
        }

        var id = Guid.NewGuid();
        var returnCode = "RET-" + id.ToString("N")[..8].ToUpperInvariant();

        if (_db.State != ConnectionState.Open)
            _db.Open();

        using var tx = _db.BeginTransaction();
        try
        {
            await _db.ExecuteAsync(@"
                INSERT INTO order_returns (id, tenant_id, order_id, user_id, reason, notes, status, return_code)
                VALUES (@Id, @TenantId, @OrderId, @UserId, @Reason, @Notes, 'Requested', @ReturnCode)",
                new
                {
                    Id = id,
                    TenantId = tenantId,
                    OrderId = orderId,
                    UserId = userId,
                    Reason = reason,
                    Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                    ReturnCode = returnCode,
                },
                tx);

            foreach (var item in lines)
            {
                await _db.ExecuteAsync(@"
                    INSERT INTO order_return_items
                        (id, tenant_id, return_id, order_item_id, product_id, quantity, unit_price, selected_color, selected_size, restock)
                    VALUES
                        (@Id, @TenantId, @ReturnId, @OrderItemId, @ProductId, @Quantity, @UnitPrice, @SelectedColor, @SelectedSize, TRUE)",
                    new
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        ReturnId = id,
                        OrderItemId = item.Id,
                        ProductId = item.ProductId,
                        Quantity = item.ReturnQuantity,
                        UnitPrice = item.Price,
                        item.SelectedColor,
                        item.SelectedSize,
                    },
                    tx);
            }

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }

        return (await GetAsync(tenantId, id))!;
    }

    public async Task<IReadOnlyList<OrderReturnResponse>> ListForUserAsync(Guid tenantId, Guid userId)
    {
        var rows = (await _db.QueryAsync<OrderReturnResponse>(HeaderSql + @"
            WHERE r.tenant_id = @TenantId AND r.user_id = @UserId
            ORDER BY r.created_at DESC
            LIMIT 100",
            new { TenantId = tenantId, UserId = userId })).ToList();
        await EnsureItemsAsync(tenantId, rows);
        await AttachItemsAsync(tenantId, rows);
        return rows;
    }

    public async Task<IReadOnlyList<OrderReturnResponse>> ListForOrderAsync(Guid tenantId, Guid userId, Guid orderId)
    {
        var rows = (await _db.QueryAsync<OrderReturnResponse>(HeaderSql + @"
            WHERE r.tenant_id = @TenantId AND r.order_id = @OrderId AND r.user_id = @UserId
            ORDER BY r.created_at DESC",
            new { TenantId = tenantId, OrderId = orderId, UserId = userId })).ToList();
        await EnsureItemsAsync(tenantId, rows);
        await AttachItemsAsync(tenantId, rows);
        return rows;
    }

    public async Task<OrderReturnResponse> CancelAsync(Guid tenantId, Guid userId, Guid returnId)
    {
        var current = await GetAsync(tenantId, returnId)
            ?? throw new InvalidOperationException("Return not found.");
        if (current.UserId != userId)
            throw new InvalidOperationException("Return not found.");
        if (!string.Equals(current.Status, "Requested", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only a requested return can be cancelled.");

        await _db.ExecuteAsync(@"
            UPDATE order_returns
            SET status = 'Cancelled', updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND tenant_id = @TenantId AND user_id = @UserId",
            new { Id = returnId, TenantId = tenantId, UserId = userId });
        return (await GetAsync(tenantId, returnId))!;
    }

    public async Task<IReadOnlyList<OrderReturnResponse>> ListForGuestOrderAsync(Guid tenantId, string orderCode, string email)
    {
        var order = await LoadGuestOrderRowAsync(tenantId, orderCode, email);
        var rows = (await _db.QueryAsync<OrderReturnResponse>(HeaderSql + @"
            WHERE r.tenant_id = @TenantId AND r.order_id = @OrderId
            ORDER BY r.created_at DESC",
            new { TenantId = tenantId, OrderId = order.Id })).ToList();
        await EnsureItemsAsync(tenantId, rows);
        await AttachItemsAsync(tenantId, rows);
        return rows;
    }

    public async Task<OrderReturnResponse> CancelGuestAsync(Guid tenantId, Guid returnId, string email)
    {
        var current = await GetAsync(tenantId, returnId)
            ?? throw new InvalidOperationException("Return not found.");
        await LoadGuestOrderRowAsync(tenantId, current.OrderCode ?? "", email);
        if (!string.Equals(current.Status, "Requested", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only a requested return can be cancelled.");

        await _db.ExecuteAsync(@"
            UPDATE order_returns
            SET status = 'Cancelled', updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = returnId, TenantId = tenantId });
        return (await GetAsync(tenantId, returnId))!;
    }

    public async Task<IReadOnlyList<OrderReturnResponse>> AdminListAsync(Guid tenantId, int take = 100)
    {
        var rows = (await _db.QueryAsync<OrderReturnResponse>(HeaderSql + @"
            WHERE r.tenant_id = @TenantId
            ORDER BY r.created_at DESC
            LIMIT @Take",
            new { TenantId = tenantId, Take = Math.Clamp(take, 1, 500) })).ToList();
        await EnsureItemsAsync(tenantId, rows);
        await AttachItemsAsync(tenantId, rows);
        return rows;
    }

    public async Task<OrderReturnResponse> SetStatusAsync(
        Guid tenantId,
        Guid returnId,
        UpdateOrderReturnStatusRequest request)
    {
        var status = (request.Status ?? "").Trim();
        var current = await GetAsync(tenantId, returnId)
            ?? throw new InvalidOperationException("Return not found.");

        if (!AdminTransitions.TryGetValue(current.Status, out var allowed) || !allowed.Contains(status))
        {
            throw new InvalidOperationException($"Cannot move a {current.Status} return to {status}.");
        }

        if (_db.State != ConnectionState.Open)
            _db.Open();

        if (string.Equals(status, "Received", StringComparison.OrdinalIgnoreCase))
        {
            await ReceiveAsync(tenantId, current, request);
        }
        else if (string.Equals(status, "Refunded", StringComparison.OrdinalIgnoreCase))
        {
            await RefundAsync(tenantId, current, request);
        }
        else
        {
            await _db.ExecuteAsync(@"
                UPDATE order_returns
                SET status = @Status,
                    admin_note = COALESCE(@AdminNote, admin_note),
                    updated_at = CURRENT_TIMESTAMP
                WHERE id = @Id AND tenant_id = @TenantId",
                new
                {
                    Status = status,
                    AdminNote = string.IsNullOrWhiteSpace(request.AdminNote) ? null : request.AdminNote.Trim(),
                    Id = returnId,
                    TenantId = tenantId,
                });
        }

        return (await GetAsync(tenantId, returnId))!;
    }

    public async Task<ReturnScanMatch?> ScanAsync(Guid tenantId, Guid returnId, string code)
    {
        var trimmed = (code ?? "").Trim();
        if (trimmed.Length == 0) return null;

        var current = await GetAsync(tenantId, returnId);
        if (current == null) return null;
        if (!string.Equals(current.Status, "Approved", StringComparison.OrdinalIgnoreCase))
            return null;

        foreach (var item in current.Items)
        {
            if (MatchesCode(item.Barcode, trimmed) || MatchesCode(item.Sku, trimmed))
            {
                return new ReturnScanMatch
                {
                    ProductId = item.ProductId,
                    ProductName = item.ProductName,
                    Sku = item.Sku,
                    Barcode = item.Barcode,
                    Color = item.SelectedColor,
                    Size = item.SelectedSize,
                    ReturnItemId = item.Id,
                };
            }
        }

        return null;
    }

    private async Task ReceiveAsync(Guid tenantId, OrderReturnResponse current, UpdateOrderReturnStatusRequest request)
    {
        var order = await _db.QueryFirstAsync<(Guid? StoreId, Guid Id)>(
            "SELECT store_id AS StoreId, id AS Id FROM orders WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = current.OrderId, TenantId = tenantId });
        var storeId = order.StoreId is { } sid && sid != Guid.Empty ? sid : StoreId;

        using var tx = _db.BeginTransaction();
        try
        {
            await ProductInventory.SetReasonAsync(_db, tx, "return");
            foreach (var item in current.Items)
            {
                var incoming = request.Items?.FirstOrDefault(i => i.Id == item.Id);
                var received = incoming?.ReceivedQuantity ?? item.Quantity;
                if (received < 0 || received > item.Quantity)
                    throw new InvalidOperationException($"Received quantity for {item.ProductName} must be between 0 and {item.Quantity}.");
                var restock = incoming?.Restock ?? true;

                await _db.ExecuteAsync(@"
                    UPDATE order_return_items
                    SET received_quantity = @Received, restock = @Restock
                    WHERE id = @Id AND return_id = @ReturnId",
                    new { Received = received, Restock = restock, Id = item.Id, ReturnId = current.Id },
                    tx);

                if (restock && received > 0)
                {
                    await ProductInventory.RestockAsync(
                        _db, tx, item.ProductId, received, item.SelectedColor, item.SelectedSize, tenantId, storeId);
                }
            }

            var receivedTotal = current.Items.Sum(item =>
            {
                var incoming = request.Items?.FirstOrDefault(i => i.Id == item.Id);
                return incoming?.ReceivedQuantity ?? item.Quantity;
            });
            if (receivedTotal <= 0)
                throw new InvalidOperationException("Scan or enter at least one received unit before marking the return received.");

            await _db.ExecuteAsync(@"
                UPDATE order_returns
                SET status = 'Received',
                    admin_note = COALESCE(@AdminNote, admin_note),
                    received_at = CURRENT_TIMESTAMP,
                    updated_at = CURRENT_TIMESTAMP
                WHERE id = @Id AND tenant_id = @TenantId",
                new
                {
                    AdminNote = string.IsNullOrWhiteSpace(request.AdminNote) ? null : request.AdminNote.Trim(),
                    Id = current.Id,
                    TenantId = tenantId,
                },
                tx);
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    private async Task RefundAsync(Guid tenantId, OrderReturnResponse current, UpdateOrderReturnStatusRequest request)
    {
        var merchandise = current.Items.Sum(i => i.UnitPrice * i.ReceivedQuantity);
        if (merchandise <= 0)
            throw new InvalidOperationException("Nothing was received, so there is no refund to issue.");

        var order = await _db.QueryFirstAsync<RefundOrderRow>(@"
            SELECT stripe_payment_intent_id AS PaymentIntentId,
                   total_amount AS TotalAmount,
                   COALESCE(tax_amount, 0) AS TaxAmount,
                   COALESCE(shipping_amount, 0) AS ShippingAmount,
                   COALESCE(discount_amount, 0) AS DiscountAmount,
                   COALESCE(gift_card_amount, 0) AS GiftCardAmount,
                   gift_card_id AS GiftCardId
            FROM orders WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = current.OrderId, TenantId = tenantId });

        var orderSubtotal = await _db.ExecuteScalarAsync<decimal>(
            "SELECT COALESCE(SUM(price * quantity), 0) FROM order_items WHERE order_id = @OrderId",
            new { OrderId = current.OrderId });
        if (orderSubtotal <= 0) orderSubtotal = merchandise;

        var alreadyRefunded = await _db.ExecuteScalarAsync<decimal>(@"
            SELECT COALESCE(SUM(refund_amount), 0)
            FROM order_returns
            WHERE tenant_id = @TenantId AND order_id = @OrderId AND status = 'Refunded' AND id <> @Id",
            new { TenantId = tenantId, OrderId = current.OrderId, Id = current.Id });

        var receivedByItem = (await _db.QueryAsync<(Guid OrderItemId, int Qty)>(@"
            SELECT i.order_item_id AS OrderItemId, COALESCE(SUM(i.received_quantity), 0)::int AS Qty
            FROM order_return_items i
            JOIN order_returns r ON r.id = i.return_id
            WHERE r.tenant_id = @TenantId AND r.order_id = @OrderId
              AND r.status IN ('Received', 'Refunded')
            GROUP BY i.order_item_id",
            new { TenantId = tenantId, OrderId = current.OrderId }))
            .ToDictionary(x => x.OrderItemId, x => x.Qty);

        var orderLines = (await _db.QueryAsync<(Guid Id, int Quantity)>(
            "SELECT id AS Id, quantity AS Quantity FROM order_items WHERE order_id = @OrderId",
            new { OrderId = current.OrderId })).ToList();
        var fullOrderReturned = orderLines.Count > 0
            && orderLines.All(line => receivedByItem.GetValueOrDefault(line.Id) >= line.Quantity);

        var ratio = merchandise / orderSubtotal;
        var discountShare = Math.Round(order.DiscountAmount * ratio, 2, MidpointRounding.AwayFromZero);
        var taxShare = Math.Round(order.TaxAmount * ratio, 2, MidpointRounding.AwayFromZero);
        var shippingShare = fullOrderReturned ? order.ShippingAmount : 0;
        var gross = Math.Round(merchandise - discountShare + taxShare + shippingShare, 2, MidpointRounding.AwayFromZero);

        var orderGross = order.TotalAmount + order.GiftCardAmount;
        var remainingGross = Math.Max(0, orderGross - alreadyRefunded);
        if (gross > remainingGross) gross = remainingGross;
        if (gross <= 0)
            throw new InvalidOperationException("This order has already been fully refunded.");

        var giftShare = 0m;
        if (order.GiftCardId is { } giftId && giftId != Guid.Empty && order.GiftCardAmount > 0 && orderGross > 0)
        {
            var alreadyGift = Math.Round(order.GiftCardAmount * (alreadyRefunded / orderGross), 2, MidpointRounding.AwayFromZero);
            var remainingGift = Math.Max(0, order.GiftCardAmount - alreadyGift);
            giftShare = Math.Min(remainingGift, Math.Round(order.GiftCardAmount * (gross / orderGross), 2, MidpointRounding.AwayFromZero));
        }

        var cardShare = Math.Round(gross - giftShare, 2, MidpointRounding.AwayFromZero);
        if (cardShare > order.TotalAmount) cardShare = order.TotalAmount;
        if (cardShare < 0) cardShare = 0;

        string? refundId = null;
        if (cardShare > 0 && !string.IsNullOrWhiteSpace(order.PaymentIntentId))
        {
            try
            {
                refundId = await _stripe.RefundPaymentIntentAsync(order.PaymentIntentId, cardShare);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Stripe refund failed for return {ReturnId}", current.Id);
                throw new InvalidOperationException("The card refund could not be completed. Try again or refund from Stripe.");
            }
        }

        if (giftShare > 0 && order.GiftCardId is { } restoreCard && restoreCard != Guid.Empty)
        {
            await _giftCards.RefundAsync(
                tenantId,
                restoreCard,
                giftShare,
                current.OrderId,
                current.UserId is { } actor && actor != Guid.Empty ? actor : null);
        }

        await _db.ExecuteAsync(@"
            UPDATE order_returns
            SET status = 'Refunded',
                admin_note = COALESCE(@AdminNote, admin_note),
                refund_amount = @Amount,
                refunded_at = CURRENT_TIMESTAMP,
                stripe_refund_id = @RefundId,
                updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND tenant_id = @TenantId",
            new
            {
                AdminNote = string.IsNullOrWhiteSpace(request.AdminNote) ? null : request.AdminNote.Trim(),
                Amount = gross,
                RefundId = refundId,
                Id = current.Id,
                TenantId = tenantId,
            });

        if (fullOrderReturned)
        {
            await _db.ExecuteAsync(@"
                UPDATE payments
                SET status = 'Refunded', updated_at = CURRENT_TIMESTAMP
                WHERE order_id = @OrderId AND tenant_id = @TenantId AND status = 'Completed'",
                new { OrderId = current.OrderId, TenantId = tenantId });
        }
    }

    /// <summary>Older returns were order-level. Attach remaining order lines so receive/refund still work.</summary>
    private async Task EnsureItemsAsync(Guid tenantId, List<OrderReturnResponse> returns)
    {
        foreach (var ret in returns)
        {
            await EnsureItemsAsync(tenantId, ret);
        }
    }

    private async Task EnsureItemsAsync(Guid tenantId, OrderReturnResponse ret)
    {
        var count = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM order_return_items WHERE return_id = @Id",
            new { Id = ret.Id });
        if (count > 0) return;

        var orderItems = (await _db.QueryAsync<OrderItemRow>(@"
            SELECT oi.id AS Id, oi.product_id AS ProductId, oi.quantity AS Quantity, oi.price AS Price,
                   oi.selected_color AS SelectedColor, oi.selected_size AS SelectedSize
            FROM order_items oi
            WHERE oi.order_id = @OrderId",
            new { OrderId = ret.OrderId })).ToList();

        foreach (var item in orderItems)
        {
            await _db.ExecuteAsync(@"
                INSERT INTO order_return_items
                    (id, tenant_id, return_id, order_item_id, product_id, quantity, unit_price, selected_color, selected_size, restock)
                VALUES
                    (@Id, @TenantId, @ReturnId, @OrderItemId, @ProductId, @Quantity, @UnitPrice, @SelectedColor, @SelectedSize, TRUE)",
                new
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    ReturnId = ret.Id,
                    OrderItemId = item.Id,
                    ProductId = item.ProductId,
                    item.Quantity,
                    UnitPrice = item.Price,
                    item.SelectedColor,
                    item.SelectedSize,
                });
        }

        if (string.IsNullOrWhiteSpace(ret.ReturnCode))
        {
            var code = "RET-" + ret.Id.ToString("N")[..8].ToUpperInvariant();
            await _db.ExecuteAsync(
                "UPDATE order_returns SET return_code = @Code WHERE id = @Id AND return_code IS NULL",
                new { Code = code, Id = ret.Id });
            ret.ReturnCode = code;
        }
    }

    private async Task AttachItemsAsync(Guid tenantId, List<OrderReturnResponse> returns)
    {
        if (returns.Count == 0) return;
        var ids = returns.Select(r => r.Id).ToArray();
        var items = (await _db.QueryAsync<OrderReturnItemResponse>(@"
            SELECT i.id AS Id, i.return_id AS ReturnId, i.order_item_id AS OrderItemId, i.product_id AS ProductId,
                   COALESCE(p.name, 'Product') AS ProductName, p.sku AS Sku,
                   COALESCE(NULLIF(p.barcode, ''), p.sku) AS Barcode,
                   i.quantity AS Quantity, i.received_quantity AS ReceivedQuantity, i.unit_price AS UnitPrice,
                   i.selected_color AS SelectedColor, i.selected_size AS SelectedSize, i.restock AS Restock
            FROM order_return_items i
            LEFT JOIN products p ON p.id = i.product_id
            WHERE i.tenant_id = @TenantId AND i.return_id = ANY(@Ids)",
            new { TenantId = tenantId, Ids = ids })).ToList();

        // Prefer the variant barcode/SKU when the returned line is a color/size combination.
        foreach (var item in items)
        {
            var product = await _db.QueryFirstOrDefaultAsync<(string? VariantsJson, string? Sku, string? Barcode)>(@"
                SELECT COALESCE(variants::text, '[]') AS VariantsJson, sku AS Sku, barcode AS Barcode
                FROM products WHERE id = @Id",
                new { Id = item.ProductId });
            var variants = ProductVariantRules.Deserialize(product.VariantsJson);
            var variant = variants.FirstOrDefault(v =>
                string.Equals((v.Color ?? "").Trim(), (item.SelectedColor ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals((v.Size ?? "").Trim(), (item.SelectedSize ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
            if (variant != null)
            {
                item.Sku = variant.Sku ?? item.Sku;
                item.Barcode = variant.Barcode ?? variant.Sku ?? product.Barcode ?? product.Sku;
            }
            else
            {
                item.Barcode = product.Barcode ?? product.Sku;
            }
        }

        var byReturn = items.GroupBy(i => i.ReturnId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var ret in returns)
        {
            ret.Items = byReturn.GetValueOrDefault(ret.Id) ?? new List<OrderReturnItemResponse>();
        }
    }

    private async Task<OrderReturnResponse?> GetAsync(Guid tenantId, Guid id)
    {
        var row = await _db.QueryFirstOrDefaultAsync<OrderReturnResponse>(HeaderSql + @"
            WHERE r.id = @Id AND r.tenant_id = @TenantId",
            new { Id = id, TenantId = tenantId });
        if (row == null) return null;
        await EnsureItemsAsync(tenantId, row);
        await AttachItemsAsync(tenantId, new List<OrderReturnResponse> { row });
        return row;
    }

    private static bool MatchesCode(string? value, string code) =>
        !string.IsNullOrWhiteSpace(value) && string.Equals(value.Trim(), code, StringComparison.OrdinalIgnoreCase);

    private const string HeaderSql = @"
            SELECT r.id AS Id, r.return_code AS ReturnCode, r.order_id AS OrderId, o.order_code AS OrderCode,
                   r.user_id AS UserId, r.reason AS Reason, r.notes AS Notes, r.status AS Status,
                   r.admin_note AS AdminNote, r.refund_amount AS RefundAmount, r.received_at AS ReceivedAt,
                   r.refunded_at AS RefundedAt, r.created_at AS CreatedAt, r.updated_at AS UpdatedAt
            FROM order_returns r
            JOIN orders o ON o.id = r.order_id";

    private async Task<OrderRow> LoadGuestOrderRowAsync(Guid tenantId, string orderCode, string email)
    {
        var code = (orderCode ?? "").Trim();
        var mail = (email ?? "").Trim();
        if (code.Length == 0 || mail.Length == 0)
            throw new InvalidOperationException("Order not found.");

        var order = await _db.QueryFirstOrDefaultAsync<OrderRow>(@"
            SELECT o.id AS Id, o.status AS Status, o.order_code AS OrderCode, o.store_id AS StoreId,
                   o.created_at AS CreatedAt, o.updated_at AS UpdatedAt, o.user_id AS UserId
            FROM orders o
            LEFT JOIN users u ON u.id = o.user_id
            WHERE o.tenant_id = @TenantId
              AND o.order_code = @OrderCode
              AND (
                    LOWER(COALESCE(o.guest_email, '')) = LOWER(@Email)
                    OR LOWER(COALESCE(u.email, '')) = LOWER(@Email)
                  )",
            new { TenantId = tenantId, OrderCode = code, Email = mail });

        if (order == null || order.Id == Guid.Empty)
            throw new InvalidOperationException("Order not found.");
        return order;
    }

    private sealed class OrderRow
    {
        public Guid Id { get; set; }
        public string? Status { get; set; }
        public string? OrderCode { get; set; }
        public Guid StoreId { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public Guid? UserId { get; set; }
    }

    private sealed class OrderItemRow
    {
        public Guid Id { get; set; }
        public Guid ProductId { get; set; }
        public int Quantity { get; set; }
        public decimal Price { get; set; }
        public string? SelectedColor { get; set; }
        public string? SelectedSize { get; set; }
        public int ReturnQuantity { get; set; }
    }

    private sealed class RefundOrderRow
    {
        public string? PaymentIntentId { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal TaxAmount { get; set; }
        public decimal ShippingAmount { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal GiftCardAmount { get; set; }
        public Guid? GiftCardId { get; set; }
    }
}
