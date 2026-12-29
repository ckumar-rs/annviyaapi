namespace ECommerce.DTOs;

public record RegisterRequest(
    string Email,
    string Password,
    string Name,
    string? PhoneNumber = null,
    string? CaptchaToken = null,
    string? ReferralCode = null);
public record LoginRequest(string Email, string Password);
public record RequestPasswordResetRequest(string Email);
public record VerifyPasswordResetRequest(string Token, string NewPassword);
public record UpdateProfileRequest(string? Name, string? Email, string? PhoneNumber);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public record AuthResponse
{
    public string Token { get; init; } = string.Empty;
    public UserResponse User { get; init; } = null!;
}

public record UserResponse
{
    public string Id { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public string? PhoneNumber { get; init; }
    /// <summary>JWT Admin — platform lifecycle APIs only.</summary>
    public bool CanManagePlatform { get; init; }
    /// <summary>JWT Admin on Default Tenant, or active Owner/Admin membership.</summary>
    public bool CanManageStore { get; init; }
    public string? MembershipRole { get; init; }
    public string? TenantId { get; init; }
    public string? StoreId { get; init; }
    public string? TenantName { get; init; }
    public string? StoreName { get; init; }
}

public record SwitchTenantRequest(Guid TenantId);

public record TenantMembershipResponse
{
    public string TenantId { get; init; } = string.Empty;
    public string StoreId { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public string? TenantName { get; init; }
    public string? StoreName { get; init; }
    public string? TenantSlug { get; init; }
    public string? StoreSlug { get; init; }
}
