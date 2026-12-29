using ECommerce.DTOs;
using ECommerce.Models;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CategoriesController : ControllerBase
{
    private readonly ICategoryService _categories;

    public CategoriesController(ICategoryService categories)
    {
        _categories = categories;
    }

    /// <summary>Storefront category tree. Disabled categories and subcategories are omitted.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(List<StoreCategory>), 200)]
    public async Task<IActionResult> GetPublic()
    {
        return Ok(await _categories.ListAsync(enabledOnly: true));
    }

    [HttpGet("admin")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(List<StoreCategory>), 200)]
    public async Task<IActionResult> GetAdmin()
    {
        return Ok(await _categories.ListAsync(enabledOnly: false));
    }

    [HttpPost]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(StoreCategory), 201)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> Create([FromBody] CreateCategoryRequest request)
    {
        try
        {
            var created = await _categories.CreateAsync(request.Name, request.ParentId, request.IsEnabled);
            return CreatedAtAction(nameof(GetAdmin), created);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "StoreAdmin")]
    [ProducesResponseType(typeof(StoreCategory), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateCategoryRequest request)
    {
        try
        {
            var updated = await _categories.UpdateAsync(id, request.IsEnabled, request.Name, request.SortOrder);
            if (updated == null)
            {
                return NotFound();
            }

            return Ok(updated);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
