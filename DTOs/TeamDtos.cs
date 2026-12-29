namespace ECommerce.DTOs;

public record TeamMemberResponse
{
    public string UserId { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string? Name { get; init; }
    public string Role { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
}

public record TeamInviteResponse
{
    public string Id { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTime ExpiresAt { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? AcceptedAt { get; init; }
}

public record CreateTeamInviteRequest
{
    public string Email { get; init; } = string.Empty;
    public string Role { get; init; } = "Admin";
}

public record CreateTeamInviteResponse : TeamInviteResponse
{
  /// <summary>Plain token when email was not sent — copy invite link manually.</summary>
    public string? Token { get; init; }
    public string? InviteLink { get; init; }
    public bool EmailSent { get; init; }
}

public record ChangeTeamMemberRoleRequest
{
    public string Role { get; init; } = string.Empty;
}

public record AcceptInviteRequest
{
    public string Token { get; init; } = string.Empty;
}

public record AcceptInviteResponse
{
    public bool Success { get; init; }
    public string? Message { get; init; }
    public string? TenantId { get; init; }
    public string? StoreId { get; init; }
    public string? Role { get; init; }
}