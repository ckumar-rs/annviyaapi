using ECommerce.DTOs;
using ECommerce.Models;
using ECommerce.Services;
using ECommerce.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = "StoreAdmin")]
public class AdminController : ControllerBase
{
    private readonly IAdminService _adminService;
    private readonly IEmailService _emailService;
    private readonly ISMSService _smsService;
    private readonly IAuditLogService _auditLog;
    private readonly IStoreSettingsService _storeSettings;

    public AdminController(
        IAdminService adminService,
        IEmailService emailService,
        ISMSService smsService,
        IAuditLogService auditLog,
        IStoreSettingsService storeSettings)
    {
        _adminService = adminService;
        _emailService = emailService;
        _smsService = smsService;
        _auditLog = auditLog;
        _storeSettings = storeSettings;
    }

    private async Task<string> StoreCurrencyRegionAsync()
    {
        var cfg = await _storeSettings.GetCurrencySettingsAsync();
        return cfg.DefaultRegion;
    }

    private Guid GetAdminUserId() =>
        Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    [HttpGet("orders")]
    [ProducesResponseType(typeof(AdminOrdersResponse), 200)]
    public async Task<IActionResult> GetAllOrders(
        [FromQuery] string? status = null,
        [FromQuery] DateTime? startDate = null,
        [FromQuery] DateTime? endDate = null,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10)
    {
        var (orders, totalCount) = await _adminService.GetAllOrdersAsync(status, startDate, endDate, search, page, pageSize);
        return Ok(new AdminOrdersResponse
        {
            Orders = orders,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize,
            TotalPages = (int)Math.Ceiling(totalCount / (double)pageSize)
        });
    }

    [HttpGet("orders/{id:guid}")]
    [ProducesResponseType(typeof(AdminOrderDetailResponse), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetOrderById(Guid id)
    {
        var order = await _adminService.GetOrderByIdAsync(id);
        if (order == null)
        {
            return NotFound();
        }

        return Ok(order);
    }

    [HttpPut("orders/{id:guid}/status")]
    [ProducesResponseType(typeof(Order), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> UpdateOrderStatus(Guid id, [FromBody] UpdateOrderStatusRequest request)
    {
        // Parse status to enum
        if (!Enum.TryParse<OrderStatus>(request.Status, out var orderStatus))
        {
            return BadRequest(new { message = "Invalid order status" });
        }

        try
        {
            // Get order details for notifications (before update)
            var existingOrder = await _adminService.GetOrderByIdAsync(id);
            if (existingOrder == null)
            {
                return NotFound();
            }

            // Update order status using service
            var updatedOrder = await _adminService.UpdateOrderStatusAsync(
                id,
                orderStatus,
                request.TrackingNumber,
                request.TrackingUrl,
                request.Notes);

            if (updatedOrder == null)
            {
                return NotFound();
            }

            // Send email and SMS notifications (handle both guest and customer)
            var email = existingOrder.UserEmail;
            var orderCode = OrderCodeRules.Display(existingOrder.OrderCode);
            
            if (!string.IsNullOrEmpty(email))
            {
                await _emailService.SendOrderStatusUpdateAsync(
                    email,
                    orderCode,
                    request.Status,
                    request.Notes);

                await _smsService.SendOrderStatusUpdateAsync(
                    existingOrder.UserPhoneNumber ?? email,
                    orderCode,
                    request.Status);

                // If order is delivered, send invoice to customer
                if (orderStatus == OrderStatus.Delivered)
                {
                    var invoiceHtml = ECommerce.Utils.OrderInvoiceHtml.Build(existingOrder, existingOrder.StoreName, await StoreCurrencyRegionAsync());
                    var invoiceUrl = $"{Request.Scheme}://{Request.Host}/api/orders/{id}/invoice";
                    
                    await _emailService.SendInvoiceAsync(
                        email,
                        orderCode,
                        invoiceHtml,
                        invoiceUrl);
                }
            }

            _auditLog.LogAdminAction(GetAdminUserId(), "UpdateOrderStatus", "Order", id.ToString(),
                new { Status = request.Status, TrackingNumber = request.TrackingNumber });

            return Ok(updatedOrder);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("coupons")]
    [ProducesResponseType(typeof(Coupon), 201)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> CreateCoupon([FromBody] CreateCouponRequest request)
    {
        try
        {
            var coupon = await _adminService.CreateCouponAsync(
                request.Code,
                request.DiscountType,
                request.DiscountValue,
                request.ExpiryDate,
                request.UsageLimit,
                request.MinPurchaseAmount,
                request.MaxDiscountAmount,
                request.StartsAt);

            _auditLog.LogAdminAction(GetAdminUserId(), "CreateCoupon", "Coupon", coupon.Id.ToString(),
                new { request.Code, request.DiscountType, request.DiscountValue });

            return CreatedAtAction(nameof(GetCouponById), new { id = coupon.Id }, coupon);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("coupons/{id:guid}")]
    [ProducesResponseType(typeof(Coupon), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetCouponById(Guid id)
    {
        var coupon = await _adminService.GetCouponByIdAsync(id);
        if (coupon == null)
        {
            return NotFound();
        }

        return Ok(coupon);
    }

    [HttpPut("coupons/{id:guid}")]
    [ProducesResponseType(typeof(Coupon), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> UpdateCoupon(Guid id, [FromBody] UpdateCouponRequest request)
    {
        var updatedCoupon = await _adminService.UpdateCouponAsync(
            id,
            request.Code,
            request.DiscountValue,
            request.ExpiryDate,
            request.UsageLimit,
            request.IsActive,
            request.MinPurchaseAmount,
            request.MaxDiscountAmount,
            request.StartsAt);

        if (updatedCoupon == null)
        {
            return NotFound();
        }

        _auditLog.LogAdminAction(GetAdminUserId(), "UpdateCoupon", "Coupon", id.ToString(),
            new { request.Code, request.IsActive });

        return Ok(updatedCoupon);
    }

    [HttpDelete("coupons/{id:guid}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> DeleteCoupon(Guid id)
    {
        var success = await _adminService.DeleteCouponAsync(id);
        if (!success)
        {
            return NotFound();
        }

        _auditLog.LogAdminAction(GetAdminUserId(), "DeleteCoupon", "Coupon", id.ToString());

        return NoContent();
    }

    [HttpPut("orders/{id:guid}/tracking")]
    [ProducesResponseType(typeof(Order), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> UpdateTracking(Guid id, [FromBody] UpdateTrackingRequest request)
    {
        // Get order details for notifications (before update)
        var existingOrder = await _adminService.GetOrderByIdAsync(id);
        if (existingOrder == null)
        {
            return NotFound();
        }

        var updatedOrder = await _adminService.UpdateOrderTrackingAsync(
            id,
            request.TrackingNumber,
            request.TrackingUrl);

        if (updatedOrder == null)
        {
            return NotFound();
        }

        // Send tracking notification
        var email = existingOrder.UserEmail;
        var orderCode = OrderCodeRules.Display(existingOrder.OrderCode);

        if (!string.IsNullOrEmpty(email))
        {
            await _emailService.SendTrackingUpdateAsync(
                email,
                orderCode,
                request.TrackingNumber,
                request.TrackingUrl);

            await _smsService.SendSMSAsync(
                existingOrder.UserPhoneNumber ?? email,
                $"Order {orderCode} tracking: {request.TrackingNumber}");
        }

        _auditLog.LogAdminAction(GetAdminUserId(), "UpdateTracking", "Order", id.ToString(),
            new { request.TrackingNumber, request.TrackingUrl });

        return Ok(updatedOrder);
    }

    [HttpGet("orders/{id:guid}/invoice")]
    [ProducesResponseType(typeof(FileResult), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> DownloadInvoice(Guid id)
    {
        var order = await _adminService.GetOrderByIdAsync(id);
        if (order == null)
        {
            return NotFound();
        }

        var invoiceHtml = ECommerce.Utils.OrderInvoiceHtml.Build(order, order.StoreName, await StoreCurrencyRegionAsync());
        return Content(invoiceHtml, "text/html");
    }

    [HttpGet("customers")]
    [ProducesResponseType(typeof(CustomersResponse), 200)]
    public async Task<IActionResult> GetAllCustomers(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null,
        [FromQuery] string? blocked = null)
    {
        var (customers, totalCount) = await _adminService.GetAllCustomersAsync(page, pageSize, search, blocked);
        return Ok(new CustomersResponse
        {
            Customers = customers,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize,
            TotalPages = (int)Math.Ceiling(totalCount / (double)pageSize)
        });
    }

    [HttpGet("customers/{id:guid}")]
    [ProducesResponseType(typeof(CustomerDetailResponse), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetCustomerById(Guid id)
    {
        var customer = await _adminService.GetCustomerByIdAsync(id);
        if (customer == null)
        {
            return NotFound();
        }

        return Ok(customer);
    }

    [HttpGet("customers/lapsed")]
    public async Task<IActionResult> ListLapsedCustomers(
        [FromQuery] int days = 90,
        [FromQuery] int take = 50) =>
        Ok(await _adminService.ListLapsedCustomersAsync(days, take));

    [HttpPost("customers/win-back")]
    public async Task<IActionResult> SendWinBack([FromBody] WinBackRequest request)
    {
        var (ok, sent, error) = await _adminService.SendWinBackAsync(
            request.DaysSinceLastOrder <= 0 ? 90 : request.DaysSinceLastOrder,
            request.CouponCode,
            GetAdminUserId());
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { sent });
    }

}

public record WinBackRequest(int DaysSinceLastOrder = 90, string? CouponCode = null);

