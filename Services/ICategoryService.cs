using ECommerce.Models;

namespace ECommerce.Services;

public interface ICategoryService
{
    Task<List<StoreCategory>> ListAsync(bool enabledOnly);
    Task<StoreCategory?> GetByIdAsync(Guid id);
    Task<StoreCategory> CreateAsync(string name, Guid? parentId, bool isEnabled = true);
    Task<StoreCategory?> UpdateAsync(Guid id, bool? isEnabled = null, string? name = null, int? sortOrder = null);
    Task EnsureFromCatalogAsync();
}
