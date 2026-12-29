namespace ECommerce.DTOs;

public record UpdateCategoryRequest(bool? IsEnabled = null, string? Name = null, int? SortOrder = null);

public record CreateCategoryRequest(string Name, Guid? ParentId = null, bool IsEnabled = true);
