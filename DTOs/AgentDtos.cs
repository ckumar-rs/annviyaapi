using System.ComponentModel.DataAnnotations;

namespace ECommerce.DTOs;

public class AgentChatMessageDto
{
    [Required, MaxLength(32)]
    public string Role { get; set; } = "user";

    [Required, MaxLength(4000)]
    public string Content { get; set; } = string.Empty;
}

public class AgentChatRequest
{
    [Required, MinLength(1)]
    public List<AgentChatMessageDto> Messages { get; set; } = new();

    [MaxLength(100)]
    public string? SessionId { get; set; }
}

public class AgentProductCardDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Slug { get; set; }
    public decimal Price { get; set; }
    public string? ImageUrl { get; set; }
}

public class AgentOrderCardDto
{
    public Guid? Id { get; set; }
    public string OrderCode { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal? Total { get; set; }
}

public class AgentTicketCardDto
{
    public Guid Id { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? Email { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class AgentLinkDto
{
    public string Label { get; set; } = string.Empty;
    public string Href { get; set; } = string.Empty;
}

public class AgentChatResponse
{
    public string Reply { get; set; } = string.Empty;
    public string? Provider { get; set; }
    public List<AgentProductCardDto>? Products { get; set; }
    public List<AgentOrderCardDto>? Orders { get; set; }
    public List<AgentTicketCardDto>? Tickets { get; set; }
    public List<AgentLinkDto>? Links { get; set; }
}
