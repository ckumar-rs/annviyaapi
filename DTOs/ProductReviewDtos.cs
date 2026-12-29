namespace ECommerce.DTOs;

public class ProductReviewDto
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    public int Rating { get; set; }
    public string? Title { get; set; }
    public string Body { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public bool IsVerifiedBuyer { get; set; }
    public List<string> PhotoUrls { get; set; } = new();
}

public class ProductReviewSummaryDto
{
    public double AverageRating { get; set; }
    public int Count { get; set; }
    public IReadOnlyList<ProductReviewDto> Reviews { get; set; } = Array.Empty<ProductReviewDto>();
}

public record CreateProductReviewRequest(
    string AuthorName,
    int Rating,
    string Body,
    string? Title = null,
    List<string>? PhotoUrls = null);

public class AdminProductReviewDto : ProductReviewDto
{
    public bool IsPublished { get; set; }
    public string? ProductName { get; set; }
}

public record SetReviewPublishedRequest(bool IsPublished);

public record SubscribeStockAlertRequest(string Email);
