namespace ECommerce.Services;

public interface ITeamService
{
    Task<(bool Ok, CreateTeamInviteResult? Invite, string? Error)> CreateInviteAsync(
        Guid tenantId,
        string email,
        string role,
        Guid invitedByUserId);

    Task<IReadOnlyList<TeamInviteRow>> ListInvitesAsync(Guid tenantId);
    Task<(bool Ok, string? Error)> RevokeInviteAsync(Guid tenantId, Guid inviteId);
    Task<IReadOnlyList<TeamMemberRow>> ListMembersAsync(Guid tenantId);
    Task<(bool Ok, string? Error)> RemoveMemberAsync(Guid tenantId, Guid userId, Guid actingUserId);
    Task<(bool Ok, string? Error)> ChangeRoleAsync(Guid tenantId, Guid userId, string role, Guid actingUserId);
    Task<(bool Ok, AcceptInviteResult? Result, string? Error)> AcceptInviteAsync(string token, Guid userId, string userEmail);
}

public sealed class CreateTeamInviteResult
{
    public Guid Id { get; init; }
    public string Email { get; init; } = string.Empty;
    public string Role { get; init; } = "Admin";
    public string Status { get; init; } = "Pending";
    public DateTime ExpiresAt { get; init; }
    public DateTime CreatedAt { get; init; }
    public string PlainToken { get; init; } = string.Empty;
    public string InviteLink { get; init; } = string.Empty;
    public bool EmailSent { get; init; }
}

public sealed class TeamInviteRow
{
    public Guid Id { get; init; }
    public string Email { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTime ExpiresAt { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? AcceptedAt { get; init; }
}

public sealed class TeamMemberRow
{
    public Guid UserId { get; init; }
    public string Email { get; init; } = string.Empty;
    public string? Name { get; init; }
    public string Role { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
}

public sealed class AcceptInviteResult
{
    public Guid TenantId { get; init; }
    public Guid StoreId { get; init; }
    public string Role { get; init; } = string.Empty;
}