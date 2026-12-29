using System.ComponentModel.DataAnnotations;

namespace ECommerce.DTOs;

public class CreateStoreSupportTicketRequest
{
    [Required, MaxLength(120)]
    public string Name { get; set; } = string.Empty;

    [Required, EmailAddress, MaxLength(320)]
    public string Email { get; set; } = string.Empty;

    [Required, MaxLength(200)]
    public string Subject { get; set; } = string.Empty;

    [Required, MaxLength(8000)]
    public string Message { get; set; } = string.Empty;

    [MaxLength(64)]
    public string? OrderCode { get; set; }

    [MaxLength(40)]
    public string? Source { get; set; }

    public string? CaptchaToken { get; set; }
}

public class UpdateStoreSupportTicketRequest
{
    [MaxLength(40)]
    public string? Status { get; set; }

    [MaxLength(20)]
    public string? Priority { get; set; }

    [MaxLength(4000)]
    public string? AdminNote { get; set; }
}

public class StoreSupportTicketResponse
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public string? OrderCode { get; set; }
    public string Source { get; set; } = string.Empty;
    public string? AdminNote { get; set; }
    public Guid? UserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
