namespace ECommerce.DTOs;

public class SocialAuthConfigResponse
{
    public Guid Id { get; set; }
    public string Scope { get; set; } = "platform";
    public Guid? TenantId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public bool HasCredentials { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class UpsertSocialAuthConfigRequest
{
    public Guid? Id { get; set; }
    /// <summary>platform | tenant</summary>
    public string Scope { get; set; } = "platform";
    public Guid? TenantId { get; set; }
    /// <summary>google | apple</summary>
    public string Provider { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    /// <summary>Google client secret, or Apple teamId/keyId/privateKey JSON fields.</summary>
    public string? ClientSecret { get; set; }
    public string? TeamId { get; set; }
    public string? KeyId { get; set; }
    public string? PrivateKey { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Public storefront meta — Client IDs only, never secrets.</summary>
public class PublicAuthProvidersResponse
{
    public bool GoogleEnabled { get; set; }
    public bool AppleEnabled { get; set; }
    public string? GoogleClientId { get; set; }
    public string? AppleClientId { get; set; }
}

/// <summary>Store-admin view of entitlements + enable flags + optional override.</summary>
public class StoreSocialAuthSettingsResponse
{
    public bool GoogleEntitled { get; set; }
    public bool AppleEntitled { get; set; }
    public bool GoogleEnabled { get; set; }
    public bool AppleEnabled { get; set; }
    public bool GoogleAvailable { get; set; }
    public bool AppleAvailable { get; set; }
    public string? EffectiveGoogleClientId { get; set; }
    public string? EffectiveAppleClientId { get; set; }
    public SocialAuthConfigResponse? TenantGoogle { get; set; }
    public SocialAuthConfigResponse? TenantApple { get; set; }
    public bool PlatformGoogleConfigured { get; set; }
    public bool PlatformAppleConfigured { get; set; }
}

public class UpdateStoreSocialAuthSettingsRequest
{
    public bool GoogleEnabled { get; set; }
    public bool AppleEnabled { get; set; }
}

public class SocialIdTokenRequest
{
    public string IdToken { get; set; } = string.Empty;
}
