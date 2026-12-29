using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/products/{productId:guid}/reviews")]
public class ProductReviewsController : ControllerBase
{
    private readonly IProductReviewService _reviews;
    private readonly ITenantContext _tenant;

    public ProductReviewsController(IProductReviewService reviews, ITenantContext tenant)
    {
        _reviews = reviews;
        _tenant = tenant;
    }

    private Guid TenantId => TenantScope.TenantId(_tenant);
    private Guid StoreId => TenantScope.StoreId(_tenant);

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> List(Guid productId, [FromQuery] int limit = 20) =>
        Ok(await _reviews.ListForProductAsync(TenantId, productId, limit));

    [HttpPost]
    [AllowAnonymous]
    public async Task<IActionResult> Create(Guid productId, [FromBody] CreateProductReviewRequest request)
    {
        Guid? userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : null;
        var (ok, review, error) = await _reviews.CreateAsync(TenantId, StoreId, productId, userId, request);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { review, message = "Thanks — your review is pending moderation." });
    }
}

[ApiController]
[Route("api/admin/reviews")]
[Authorize(Policy = "StoreAdmin")]
public class AdminProductReviewsController : ControllerBase
{
    private readonly IProductReviewService _reviews;
    private readonly ITenantContext _tenant;

    public AdminProductReviewsController(IProductReviewService reviews, ITenantContext tenant)
    {
        _reviews = reviews;
        _tenant = tenant;
    }

    private Guid TenantId => TenantScope.TenantId(_tenant);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status = "pending", [FromQuery] int limit = 100) =>
        Ok(await _reviews.ListAdminAsync(TenantId, status, limit));

    [HttpPut("{id:guid}/publish")]
    public async Task<IActionResult> SetPublished(Guid id, [FromBody] SetReviewPublishedRequest request)
    {
        var (ok, error) = await _reviews.SetPublishedAsync(TenantId, id, request.IsPublished);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true, isPublished = request.IsPublished });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var (ok, error) = await _reviews.DeleteAsync(TenantId, id);
        if (!ok) return BadRequest(new { message = error });
        return Ok(new { success = true });
    }
}
