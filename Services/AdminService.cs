using ECommerce.Models;
using ECommerce.Utils;
using System.Data;
using Dapper;

namespace ECommerce.Services;

public class AdminService : IAdminService
{
    private readonly IDbConnection _connection;
    private readonly IRedisService _redisService;
    private readonly IOrderService _orderService;
    private readonly ICouponService _couponService;
    private readonly INotificationQueueService _notificationQueue;
    private readonly IEmailService _email;
    private readonly IAuditLogService _audit;
    private readonly ILogger<AdminService> _logger;
    private readonly ITenantContext _tenantContext;

    private Guid TenantId => TenantScope.TenantId(_tenantContext);

    public AdminService(
        IDbConnection connection,
        IRedisService redisService,
        IOrderService orderService,
        ICouponService couponService,
        INotificationQueueService notificationQueue,
        IEmailService email,
        IAuditLogService audit,
        ILogger<AdminService> logger,
        ITenantContext tenantContext)
    {
        _connection = connection;
        _redisService = redisService;
        _orderService = orderService;
        _couponService = couponService;
        _notificationQueue = notificationQueue;
        _email = email;
        _audit = audit;
        _logger = logger;
        _tenantContext = tenantContext;
    }

    public async Task<(List<AdminOrderResponse> Orders, int TotalCount)> GetAllOrdersAsync(
        string? status = null,
        DateTime? startDate = null,
        DateTime? endDate = null,
        string? search = null,
        int page = 1,
        int pageSize = 10)
    {
        var sql = @"
            SELECT 
                o.id,
                o.order_code,
                o.user_id,
                o.guest_email,
                o.guest_name,
                o.total_amount,
                o.status,
                o.tracking_number,
                o.tracking_url,
                o.stripe_payment_intent_id,
                o.notes,
                o.cancellation_reason,
                o.shipping_latitude,
                o.shipping_longitude,
                o.checkout_latitude,
                o.checkout_longitude,
                o.location_distance_km,
                o.location_mismatch_flag,
                o.created_at,
                o.updated_at,
                u.name as user_name,
                u.email as user_email,
                c.code as coupon_code,
                a.address_line1,
                a.address_line2,
                a.city,
                a.state,
                a.postal_code,
                a.country
            FROM orders o
            LEFT JOIN users u ON o.user_id = u.id
            LEFT JOIN coupons c ON o.coupon_id = c.id
            LEFT JOIN addresses a ON o.shipping_address_id = a.id
            WHERE o.tenant_id = @TenantId";

        var parameters = new DynamicParameters();
        parameters.Add("TenantId", TenantId);

        if (!string.IsNullOrEmpty(status))
        {
            sql += " AND o.status = @Status";
            parameters.Add("Status", status);
        }

        if (startDate.HasValue)
        {
            sql += " AND o.created_at >= @StartDate";
            parameters.Add("StartDate", startDate.Value);
        }

        if (endDate.HasValue)
        {
            sql += " AND o.created_at <= @EndDate";
            parameters.Add("EndDate", endDate.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            sql += @" AND (
                o.order_code ILIKE @Search
                OR COALESCE(u.email, '') ILIKE @Search
                OR COALESCE(u.name, '') ILIKE @Search
                OR COALESCE(o.guest_email, '') ILIKE @Search
                OR COALESCE(o.guest_name, '') ILIKE @Search
            )";
            parameters.Add("Search", $"%{search.Trim()}%");
        }

        // Get total count for pagination (before adding LIMIT/OFFSET)
        var countSql = @"
            SELECT COUNT(*)
            FROM orders o
            LEFT JOIN users u ON o.user_id = u.id
            WHERE o.tenant_id = @TenantId";
        var countParameters = new DynamicParameters();
        countParameters.Add("TenantId", TenantId);
        if (!string.IsNullOrEmpty(status))
        {
            countSql += " AND o.status = @Status";
            countParameters.Add("Status", status);
        }
        if (startDate.HasValue)
        {
            countSql += " AND o.created_at >= @StartDate";
            countParameters.Add("StartDate", startDate.Value);
        }
        if (endDate.HasValue)
        {
            countSql += " AND o.created_at <= @EndDate";
            countParameters.Add("EndDate", endDate.Value);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            countSql += @" AND (
                o.order_code ILIKE @Search
                OR COALESCE(u.email, '') ILIKE @Search
                OR COALESCE(u.name, '') ILIKE @Search
                OR COALESCE(o.guest_email, '') ILIKE @Search
                OR COALESCE(o.guest_name, '') ILIKE @Search
            )";
            countParameters.Add("Search", $"%{search.Trim()}%");
        }
        var totalCount = await _connection.QueryFirstOrDefaultAsync<int>(countSql, countParameters);

        // Add pagination and ordering
        var offset = (page - 1) * pageSize;
        sql += " ORDER BY o.created_at DESC LIMIT @PageSize OFFSET @Offset";
        parameters.Add("PageSize", pageSize);
        parameters.Add("Offset", offset);

        var orders = await _connection.QueryAsync(sql, parameters);
        var orderList = orders.ToList();
        
        // Load order items for each order
        var orderIds = orderList.Select(o => (Guid)o.id).ToList();
        var orderItems = new Dictionary<Guid, List<dynamic>>();
        
        if (orderIds.Any())
        {
            // Use IN clause instead of ANY for better compatibility
            var itemsSql = $@"
                SELECT 
                    oi.order_id,
                    oi.product_id,
                    oi.quantity,
                    oi.price,
                    oi.selected_color,
                    oi.selected_size,
                    oi.custom_number,
                    oi.writing_color,
                    p.name as product_name,
                    p.sku as product_sku,
                    CASE
                        WHEN p.images IS NOT NULL AND array_length(p.images, 1) > 0 THEN p.images[1]
                        ELSE NULL
                    END as product_image_url
                FROM order_items oi
                LEFT JOIN products p ON oi.product_id = p.id
                WHERE oi.order_id IN ({string.Join(",", orderIds.Select((_, i) => $"@OrderId{i}"))})";
            
            var parametersDict = new Dictionary<string, object>();
            for (int i = 0; i < orderIds.Count; i++)
            {
                parametersDict[$"OrderId{i}"] = orderIds[i];
            }
            
            var items = await _connection.QueryAsync(itemsSql, parametersDict);
            foreach (var item in items)
            {
                var orderId = (Guid)item.order_id;
                if (!orderItems.ContainsKey(orderId))
                {
                    orderItems[orderId] = new List<dynamic>();
                }
                orderItems[orderId].Add(item);
            }
        }

        var ordersList = orderList.Select(o => new AdminOrderResponse
        {
            Id = o.id,
            OrderCode = o.order_code,
            UserId = o.user_id,
            UserName = o.user_name ?? o.guest_name,
            UserEmail = o.user_email ?? o.guest_email,
            GuestEmail = o.guest_email,
            GuestName = o.guest_name,
            TotalAmount = o.total_amount,
            Status = o.status,
            CouponCode = o.coupon_code,
            TrackingNumber = o.tracking_number,
            TrackingUrl = o.tracking_url,
            PaymentMethod = !string.IsNullOrEmpty(o.stripe_payment_intent_id) ? "Stripe" : "Cash on Delivery",
            Notes = o.notes,
            CancellationReason = o.cancellation_reason,
            ShippingAddress = !string.IsNullOrEmpty(o.address_line1) 
                ? $"{o.address_line1}{(string.IsNullOrEmpty(o.address_line2) ? "" : ", " + o.address_line2)}, {o.city}, {o.state} {o.postal_code}, {o.country}"
                : null,
            ShippingLatitude = (decimal?)o.shipping_latitude,
            ShippingLongitude = (decimal?)o.shipping_longitude,
            CheckoutLatitude = (decimal?)o.checkout_latitude,
            CheckoutLongitude = (decimal?)o.checkout_longitude,
            LocationDistanceKm = (decimal?)o.location_distance_km,
            LocationMismatchFlag = o.location_mismatch_flag is bool b ? b : Convert.ToBoolean(o.location_mismatch_flag ?? false),
            CreatedAt = o.created_at,
            UpdatedAt = o.updated_at,
            OrderItems = orderItems.ContainsKey((Guid)o.id) 
                ? orderItems[(Guid)o.id].Select(item => new AdminOrderItemInfo
                {
                    ProductId = item.product_id,
                    ImageUrl = item.product_image_url,
                    ProductName = item.product_name ?? "Unknown Product",
                    ProductSku = item.product_sku ?? "N/A",
                    Quantity = item.quantity,
                    Price = item.price,
                    SelectedColor = item.selected_color,
                    SelectedSize = item.selected_size,
                    CustomNumber = item.custom_number,
                    WritingColor = item.writing_color
                }).ToList()
                : new List<AdminOrderItemInfo>()
        }).ToList();

        return (ordersList, totalCount);
    }

    public async Task<AdminOrderDetailResponse?> GetOrderByIdAsync(Guid orderId)
    {
        var order = await _connection.QueryFirstOrDefaultAsync(
            @"
            SELECT o.*, u.name as user_name, u.email as user_email, u.phone_number as user_phone_number,
                   sa.phone as shipping_phone,
                   c.code as coupon_code, o.order_code, o.guest_email,
                   p.payment_method,
                   (SELECT s.name FROM stores s WHERE s.tenant_id = o.tenant_id ORDER BY s.created_at LIMIT 1) AS store_name
            FROM orders o
            LEFT JOIN users u ON o.user_id = u.id
            LEFT JOIN addresses sa ON o.shipping_address_id = sa.id
            LEFT JOIN coupons c ON o.coupon_id = c.id
            LEFT JOIN payments p ON p.order_id = o.id
            WHERE o.id = @Id AND o.tenant_id = @TenantId",
            new { Id = orderId, TenantId });

        if (order == null)
        {
            return null;
        }

        var orderItems = await _connection.QueryAsync(
            @"SELECT 
                oi.id,
                oi.order_id,
                oi.product_id,
                oi.quantity,
                oi.price,
                oi.selected_color,
                oi.selected_size,
                oi.custom_number,
                oi.writing_color,
                p.name as product_name
            FROM order_items oi
            INNER JOIN products p ON oi.product_id = p.id
            WHERE oi.order_id = @OrderId AND p.tenant_id = @TenantId",
            new { OrderId = orderId, TenantId });

        decimal ReadMoney(object? value) =>
            value == null || value is DBNull ? 0m : Convert.ToDecimal(value);

        return new AdminOrderDetailResponse
        {
            Id = order.id,
            UserId = order.user_id,
            UserName = order.user_name ?? (string?)order.guest_name,
            UserEmail = order.user_email ?? order.guest_email,
            UserPhoneNumber = (string?)order.user_phone_number ?? (string?)order.shipping_phone,
            TotalAmount = order.total_amount,
            TaxAmount = ReadMoney((object?)order.tax_amount),
            ShippingAmount = ReadMoney((object?)order.shipping_amount),
            DiscountAmount = ReadMoney((object?)order.discount_amount),
            Status = order.status,
            CouponCode = order.coupon_code,
            OrderCode = order.order_code,
            GuestEmail = order.guest_email,
            GuestName = (string?)order.guest_name,
            PaymentMethod = (string?)order.payment_method,
            StoreName = (string?)order.store_name,
            CreatedAt = order.created_at,
            OrderItems = orderItems.Select(oi => new OrderItem
            {
                Id = oi.id,
                OrderId = oi.order_id,
                ProductId = oi.product_id,
                Quantity = oi.quantity,
                Price = oi.price,
                SelectedColor = oi.selected_color,
                SelectedSize = oi.selected_size,
                CustomNumber = oi.custom_number,
                WritingColor = oi.writing_color,
                Product = new Product { Name = oi.product_name ?? "Unknown Product" }
            }).ToList()
        };
    }

    public async Task<Order?> UpdateOrderStatusAsync(
        Guid orderId,
        OrderStatus status,
        string? trackingNumber = null,
        string? trackingUrl = null,
        string? notes = null)
    {
        // Validate status transition
        var existingOrder = await _connection.QueryFirstOrDefaultAsync<Order>(
            "SELECT * FROM orders WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = orderId, TenantId });

        if (existingOrder == null)
        {
            return null;
        }

        // Allow admin to update to any status except going backwards from Delivered/Cancelled
        // Only prevent going backwards from final states
        if (existingOrder.Status == OrderStatus.Delivered && status != OrderStatus.Delivered)
        {
            throw new InvalidOrderStatusException("Delivered", status.ToString());
        }

        if (existingOrder.Status == OrderStatus.Cancelled && status != OrderStatus.Cancelled)
        {
            throw new InvalidOrderStatusException("Cancelled", status.ToString());
        }

        // Get user information for notifications (before update)
        var userInfo = await _connection.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT 
                u.email AS Email,
                u.name AS Name
              FROM orders o
              LEFT JOIN users u ON o.user_id = u.id
              WHERE o.id = @OrderId AND o.tenant_id = @TenantId",
            new { OrderId = orderId, TenantId });

        // Update order using OrderService
        var updatedOrder = await _orderService.UpdateOrderStatusAsync(
            orderId,
            status,
            trackingNumber,
            trackingUrl);

        // Queue notification in background (non-blocking)
        if (updatedOrder != null && userInfo != null)
        {
            try
            {
                // Get phone number if available (you may need to add this to users table or addresses)
                var phoneNumber = await _connection.QueryFirstOrDefaultAsync<string>(
                    @"SELECT phone FROM addresses WHERE user_id = (SELECT user_id FROM orders WHERE id = @OrderId AND tenant_id = @TenantId) AND is_default = TRUE LIMIT 1",
                    new { OrderId = orderId, TenantId });

                await _notificationQueue.EnqueueOrderStatusNotificationAsync(
                    new OrderStatusNotificationRequest(
                        updatedOrder.Id,
                        updatedOrder.OrderCode,
                        userInfo.Email ?? "",
                        phoneNumber,
                        status.ToString(),
                        trackingNumber,
                        trackingUrl,
                        notes));
            }
            catch (Exception ex)
            {
                // Log but don't fail the order update
                _logger.LogError(ex, "Failed to queue notification for order {OrderId}", orderId);
            }
        }

        // Update notes if provided
        if (!string.IsNullOrEmpty(notes) && updatedOrder != null)
        {
            await _connection.ExecuteAsync(
                "UPDATE orders SET notes = @Notes WHERE id = @Id AND tenant_id = @TenantId",
                new { Notes = notes, Id = orderId, TenantId });
        }

        return updatedOrder;
    }

    public async Task<Order?> UpdateOrderTrackingAsync(
        Guid orderId,
        string trackingNumber,
        string? trackingUrl)
    {
        var order = await _connection.QueryFirstOrDefaultAsync<Order>(
            "SELECT * FROM orders WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = orderId, TenantId });

        if (order == null)
        {
            return null;
        }

        await _connection.ExecuteAsync(
            @"UPDATE orders 
              SET tracking_number = @TrackingNumber, 
                  tracking_url = @TrackingUrl,
                  updated_at = CURRENT_TIMESTAMP
              WHERE id = @Id AND tenant_id = @TenantId",
            new
            {
                TrackingNumber = trackingNumber,
                TrackingUrl = trackingUrl,
                Id = orderId,
                TenantId
            });

        return await _connection.QueryFirstOrDefaultAsync<Order>(
            "SELECT * FROM orders WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = orderId, TenantId });
    }

    public async Task<Coupon> CreateCouponAsync(
        string code,
        DiscountType discountType,
        decimal discountValue,
        DateTime? expiryDate = null,
        int? usageLimit = null,
        decimal minPurchaseAmount = 0,
        decimal? maxDiscountAmount = null,
        DateTime? startsAt = null)
    {
        var existingCoupon = await _connection.QueryFirstOrDefaultAsync<Coupon>(
            @"SELECT 
                id AS Id,
                code AS Code,
                discount_type AS DiscountType,
                discount_value AS DiscountValue,
                expiry_date AS ExpiryDate,
                starts_at AS StartsAt,
                usage_limit AS UsageLimit,
                usage_count AS UsageCount,
                is_active AS IsActive,
                min_purchase_amount AS MinPurchaseAmount,
                max_discount_amount AS MaxDiscountAmount,
                created_at AS CreatedAt
              FROM coupons WHERE code = @Code AND tenant_id = @TenantId",
            new { Code = code.ToUpper(), TenantId });

        if (existingCoupon != null)
        {
            throw new DuplicateCouponException(code.ToUpper());
        }

        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = code.ToUpper(),
            DiscountType = discountType,
            DiscountValue = discountValue,
            StartsAt = startsAt,
            ExpiryDate = expiryDate,
            UsageLimit = usageLimit,
            IsActive = true,
            MinPurchaseAmount = minPurchaseAmount,
            MaxDiscountAmount = maxDiscountAmount,
            CreatedAt = DateTime.UtcNow
        };

        await _connection.ExecuteAsync(@"
            INSERT INTO coupons (id, code, discount_type, discount_value, expiry_date, starts_at, usage_limit, 
                               usage_count, is_active, min_purchase_amount, max_discount_amount, tenant_id, created_at)
            VALUES (@Id, @Code, @DiscountType, @DiscountValue, @ExpiryDate, @StartsAt, @UsageLimit, @UsageCount,
                   @IsActive, @MinPurchaseAmount, @MaxDiscountAmount, @TenantId, @CreatedAt)",
            new
            {
                coupon.Id,
                Code = coupon.Code,
                DiscountType = coupon.DiscountType.ToString(),
                DiscountValue = coupon.DiscountValue,
                ExpiryDate = coupon.ExpiryDate,
                StartsAt = coupon.StartsAt,
                coupon.UsageLimit,
                UsageCount = coupon.UsageCount,
                IsActive = coupon.IsActive,
                coupon.MinPurchaseAmount,
                coupon.MaxDiscountAmount,
                TenantId,
                CreatedAt = coupon.CreatedAt
            });

        // Invalidate coupon cache
        var couponCachePrefix = TenantScope.CachePrefix(_tenantContext);
        await _redisService.DeleteAsync($"{couponCachePrefix}:coupons:all");
        await _redisService.DeleteByPatternAsync($"{couponCachePrefix}:coupon:*");

        return coupon;
    }

    public async Task<Coupon?> GetCouponByIdAsync(Guid couponId)
    {
        return await _connection.QueryFirstOrDefaultAsync<Coupon>(
            @"SELECT 
                id AS Id,
                code AS Code,
                discount_type AS DiscountType,
                discount_value AS DiscountValue,
                expiry_date AS ExpiryDate,
                usage_limit AS UsageLimit,
                usage_count AS UsageCount,
                is_active AS IsActive,
                min_purchase_amount AS MinPurchaseAmount,
                max_discount_amount AS MaxDiscountAmount,
                created_at AS CreatedAt
              FROM coupons WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = couponId, TenantId });
    }

    public async Task<Coupon?> UpdateCouponAsync(
        Guid couponId,
        string? code = null,
        decimal? discountValue = null,
        DateTime? expiryDate = null,
        int? usageLimit = null,
        bool? isActive = null,
        decimal? minPurchaseAmount = null,
        decimal? maxDiscountAmount = null,
        DateTime? startsAt = null)
    {
        var coupon = await _connection.QueryFirstOrDefaultAsync<Coupon>(
            @"SELECT 
                id AS Id,
                code AS Code,
                discount_type AS DiscountType,
                discount_value AS DiscountValue,
                expiry_date AS ExpiryDate,
                starts_at AS StartsAt,
                usage_limit AS UsageLimit,
                usage_count AS UsageCount,
                is_active AS IsActive,
                min_purchase_amount AS MinPurchaseAmount,
                max_discount_amount AS MaxDiscountAmount,
                created_at AS CreatedAt
              FROM coupons WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = couponId, TenantId });

        if (coupon == null)
        {
            return null;
        }

        var updateFields = new List<string>();
        var parameters = new DynamicParameters();
        parameters.Add("Id", couponId);
        parameters.Add("TenantId", TenantId);

        if (code != null)
        {
            updateFields.Add("code = @Code");
            parameters.Add("Code", code.ToUpper());
        }

        if (discountValue.HasValue)
        {
            updateFields.Add("discount_value = @DiscountValue");
            parameters.Add("DiscountValue", discountValue.Value);
        }

        if (expiryDate.HasValue)
        {
            updateFields.Add("expiry_date = @ExpiryDate");
            parameters.Add("ExpiryDate", expiryDate.Value);
        }

        if (usageLimit.HasValue)
        {
            updateFields.Add("usage_limit = @UsageLimit");
            parameters.Add("UsageLimit", usageLimit.Value);
        }

        if (isActive.HasValue)
        {
            updateFields.Add("is_active = @IsActive");
            parameters.Add("IsActive", isActive.Value);
        }

        if (minPurchaseAmount.HasValue)
        {
            updateFields.Add("min_purchase_amount = @MinPurchaseAmount");
            parameters.Add("MinPurchaseAmount", minPurchaseAmount.Value);
        }

        if (maxDiscountAmount.HasValue)
        {
            updateFields.Add("max_discount_amount = @MaxDiscountAmount");
            parameters.Add("MaxDiscountAmount", maxDiscountAmount.Value);
        }

        if (startsAt.HasValue)
        {
            updateFields.Add("starts_at = @StartsAt");
            parameters.Add("StartsAt", startsAt.Value);
        }

        if (updateFields.Count == 0)
        {
            return coupon;
        }

        var sql = $"UPDATE coupons SET {string.Join(", ", updateFields)} WHERE id = @Id AND tenant_id = @TenantId";
        await _connection.ExecuteAsync(sql, parameters);

        var updatedCoupon = await _connection.QueryFirstOrDefaultAsync<Coupon>(
            @"SELECT 
                id AS Id,
                code AS Code,
                discount_type AS DiscountType,
                discount_value AS DiscountValue,
                expiry_date AS ExpiryDate,
                usage_limit AS UsageLimit,
                usage_count AS UsageCount,
                is_active AS IsActive,
                min_purchase_amount AS MinPurchaseAmount,
                max_discount_amount AS MaxDiscountAmount,
                created_at AS CreatedAt
              FROM coupons WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = couponId, TenantId });

        // Invalidate coupon cache
        var couponCachePrefix = TenantScope.CachePrefix(_tenantContext);
        await _redisService.DeleteAsync($"{couponCachePrefix}:coupons:all");
        await _redisService.DeleteByPatternAsync($"{couponCachePrefix}:coupon:*");

        return updatedCoupon;
    }

    public async Task<bool> DeleteCouponAsync(Guid couponId)
    {
        var coupon = await _connection.QueryFirstOrDefaultAsync<Coupon>(
            @"SELECT 
                id AS Id,
                code AS Code,
                discount_type AS DiscountType,
                discount_value AS DiscountValue,
                expiry_date AS ExpiryDate,
                usage_limit AS UsageLimit,
                usage_count AS UsageCount,
                is_active AS IsActive,
                min_purchase_amount AS MinPurchaseAmount,
                max_discount_amount AS MaxDiscountAmount,
                created_at AS CreatedAt
              FROM coupons WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = couponId, TenantId });

        if (coupon == null)
        {
            return false;
        }

        // Soft delete by setting is_active to false
        await _connection.ExecuteAsync(
            "UPDATE coupons SET is_active = FALSE WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = couponId, TenantId });

        // Invalidate coupon cache
        var couponCachePrefix = TenantScope.CachePrefix(_tenantContext);
        await _redisService.DeleteAsync($"{couponCachePrefix}:coupons:all");
        await _redisService.DeleteByPatternAsync($"{couponCachePrefix}:coupon:*");

        return true;
    }

    public async Task<(List<CustomerResponse> Customers, int TotalCount)> GetAllCustomersAsync(
        int page = 1,
        int pageSize = 10,
        string? search = null,
        string? blocked = null)
    {
        var sql = @"
            SELECT 
                u.id,
                u.name,
                u.email,
                u.role,
                u.provider,
                u.cancellation_count,
                u.order_blocked_until,
                u.created_at,
                COUNT(DISTINCT o.id) as total_orders,
                COALESCE(SUM(CASE WHEN o.status = 'Delivered' THEN o.total_amount ELSE 0 END), 0) as total_spent
            FROM users u
            LEFT JOIN orders o ON u.id = o.user_id AND o.tenant_id = @TenantId
            WHERE 1=1";

        var parameters = new DynamicParameters();
        parameters.Add("TenantId", TenantId);

        if (!string.IsNullOrEmpty(search))
        {
            sql += " AND (u.name ILIKE @Search OR u.email ILIKE @Search)";
            parameters.Add("Search", $"%{search}%");
        }

        if (string.Equals(blocked, "blocked", StringComparison.OrdinalIgnoreCase))
        {
            sql += " AND u.order_blocked_until IS NOT NULL AND u.order_blocked_until > NOW()";
        }
        else if (string.Equals(blocked, "active", StringComparison.OrdinalIgnoreCase))
        {
            sql += " AND (u.order_blocked_until IS NULL OR u.order_blocked_until <= NOW())";
        }

        sql += " GROUP BY u.id, u.name, u.email, u.role, u.provider, u.cancellation_count, u.order_blocked_until, u.created_at";

        // Get total count - use a separate query to count distinct users
        var countSql = @"
            SELECT COUNT(DISTINCT u.id)
            FROM users u
            WHERE 1=1";
        
        if (!string.IsNullOrEmpty(search))
        {
            countSql += " AND (u.name ILIKE @Search OR u.email ILIKE @Search)";
        }

        if (string.Equals(blocked, "blocked", StringComparison.OrdinalIgnoreCase))
        {
            countSql += " AND u.order_blocked_until IS NOT NULL AND u.order_blocked_until > NOW()";
        }
        else if (string.Equals(blocked, "active", StringComparison.OrdinalIgnoreCase))
        {
            countSql += " AND (u.order_blocked_until IS NULL OR u.order_blocked_until <= NOW())";
        }
        
        var totalCountLong = await _connection.QueryFirstOrDefaultAsync<long>(countSql, parameters);
        var totalCount = (int)totalCountLong;

        // Add pagination
        sql += " ORDER BY u.created_at DESC LIMIT @PageSize OFFSET @Offset";
        parameters.Add("PageSize", pageSize);
        parameters.Add("Offset", (page - 1) * pageSize);

        var customers = await _connection.QueryAsync(sql, parameters);

        var customerList = customers.Select(c => new CustomerResponse
        {
            Id = c.id,
            Name = c.name,
            Email = c.email,
            Role = c.role,
            Provider = c.provider,
            TotalOrders = (int)(c.total_orders ?? 0),
            TotalSpent = c.total_spent ?? 0,
            CancellationCount = c.cancellation_count ?? 0,
            OrderBlockedUntil = c.order_blocked_until,
            CreatedAt = c.created_at
        }).ToList();

        return (customerList, totalCount);
    }

    public async Task<CustomerDetailResponse?> GetCustomerByIdAsync(Guid customerId)
    {
        var customer = await _connection.QueryFirstOrDefaultAsync(
            @"SELECT 
                u.id,
                u.name,
                u.email,
                u.role,
                u.provider,
                u.cancellation_count,
                u.order_blocked_until,
                u.created_at,
                u.updated_at,
                COUNT(DISTINCT o.id) as total_orders,
                COALESCE(SUM(CASE WHEN o.status = 'Delivered' THEN o.total_amount ELSE 0 END), 0) as total_spent
            FROM users u
            LEFT JOIN orders o ON u.id = o.user_id AND o.tenant_id = @TenantId
            WHERE u.id = @CustomerId
            GROUP BY u.id, u.name, u.email, u.role, u.provider, u.cancellation_count, u.order_blocked_until, u.created_at, u.updated_at",
            new { CustomerId = customerId, TenantId });

        if (customer == null)
        {
            return null;
        }

        var recentOrders = await _connection.QueryAsync(
            @"SELECT 
                o.id as order_id,
                o.order_code,
                o.total_amount,
                o.status,
                o.created_at
            FROM orders o
            WHERE o.user_id = @CustomerId AND o.tenant_id = @TenantId
            ORDER BY o.created_at DESC
            LIMIT 10",
            new { CustomerId = customerId, TenantId });

        return new CustomerDetailResponse
        {
            Id = customer.id,
            Name = customer.name,
            Email = customer.email,
            Role = customer.role,
            Provider = customer.provider,
            TotalOrders = (int)(customer.total_orders ?? 0),
            TotalSpent = customer.total_spent ?? 0,
            CancellationCount = customer.cancellation_count ?? 0,
            OrderBlockedUntil = customer.order_blocked_until,
            CreatedAt = customer.created_at,
            UpdatedAt = customer.updated_at,
            RecentOrders = recentOrders.Select(o => new CustomerOrderInfo
            {
                OrderId = o.order_id,
                OrderCode = OrderCodeRules.Display((string?)o.order_code),
                TotalAmount = o.total_amount,
                Status = o.status,
                CreatedAt = o.created_at
            }).ToList()
        };
    }

    public async Task<IReadOnlyList<CustomerResponse>> ListLapsedCustomersAsync(int daysSinceLastOrder, int take = 50)
    {
        daysSinceLastOrder = Math.Clamp(daysSinceLastOrder, 7, 365);
        take = Math.Clamp(take, 1, 200);
        var cutoff = DateTime.UtcNow.AddDays(-daysSinceLastOrder);

        var rows = await _connection.QueryAsync(@"
            SELECT u.id, u.name, u.email, u.role, u.provider, u.created_at,
                   COUNT(o.id)::int AS total_orders,
                   COALESCE(SUM(CASE WHEN o.status IN ('Paid','Packed','Shipped','Delivered') THEN o.total_amount ELSE 0 END), 0) AS total_spent,
                   MAX(o.created_at) AS last_order_at
            FROM users u
            INNER JOIN orders o ON o.user_id = u.id AND o.tenant_id = @TenantId
            WHERE o.status IN ('Paid','Packed','Shipped','Delivered')
            GROUP BY u.id, u.name, u.email, u.role, u.provider, u.created_at
            HAVING MAX(o.created_at) < @Cutoff
            ORDER BY MAX(o.created_at) ASC
            LIMIT @Take",
            new { TenantId, Cutoff = cutoff, Take = take });

        return rows.Select(c => new CustomerResponse
        {
            Id = c.id,
            Name = c.name,
            Email = c.email,
            Role = c.role,
            Provider = c.provider,
            TotalOrders = (int)(c.total_orders ?? 0),
            TotalSpent = c.total_spent ?? 0,
            CreatedAt = c.created_at
        }).ToList();
    }

    public async Task<(bool Success, int Sent, string? Error)> SendWinBackAsync(
        int daysSinceLastOrder,
        string? couponCode,
        Guid actorUserId)
    {
        var customers = await ListLapsedCustomersAsync(daysSinceLastOrder, take: 100);
        if (customers.Count == 0)
        {
            return (true, 0, null);
        }

        var code = string.IsNullOrWhiteSpace(couponCode) ? null : couponCode.Trim().ToUpperInvariant();
        if (code != null)
        {
            var exists = await _connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM coupons WHERE tenant_id = @TenantId AND code = @Code AND is_active = TRUE",
                new { TenantId, Code = code });
            if (exists == 0)
            {
                return (false, 0, "Coupon code not found or inactive.");
            }
        }

        var storeName = await _connection.ExecuteScalarAsync<string?>(
            "SELECT name FROM stores WHERE tenant_id = @TenantId ORDER BY created_at LIMIT 1",
            new { TenantId }) ?? "our store";

        var sent = 0;
        foreach (var c in customers)
        {
            if (string.IsNullOrWhiteSpace(c.Email)) continue;
            try
            {
                var body = $"We miss you at {storeName}. Come back and shop again.";
                if (code != null)
                {
                    body += $" Use code {code} on your next order.";
                }

                await _email.SendEmailAsync(c.Email, $"We saved something for you at {storeName}", body);
                sent++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Win-back email failed for {Email}", c.Email);
            }
        }

        _audit.LogAdminAction(actorUserId, "SendWinBack", "Customer", null,
            new { daysSinceLastOrder, couponCode = code, sent, targeted = customers.Count });
        return (true, sent, null);
    }
}

