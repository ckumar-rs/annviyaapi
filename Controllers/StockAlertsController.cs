using ECommerce.DTOs;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/products/{productId:guid}/stock-alerts")]
public class StockAlertsController : ControllerBase
{
    private readonly IStockAlertService _alerts;
    private readonly ITenantContext _tenant;

    public StockAlertsController(IStockAlertService alerts, ITenantContext tenant)
    {
        _alerts = alerts;
        _tenant = tenant;
    }

    private Guid TenantId => TenantScope.TenantId(_tenant);
    private Guid StoreId => TenantScope.StoreId(_tenant);

    [HttpPost]
    [AllowAnonymous]
    public async Task<IActionResult> Subscribe(Guid productId, [FromBody] SubscribeStockAlertRequest request)
    {
        var (ok, error) = await _alerts.SubscribeAsync(TenantId, StoreId, productId, request.Email);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true, message = "We'll email you when it's back." });
    }
}
