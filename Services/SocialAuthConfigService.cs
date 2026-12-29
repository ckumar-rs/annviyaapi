using System.Data;
using System.Text.Json;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Utils;

namespace ECommerce.Services;

public interface ISocialAuthConfigService
{
    const string ProviderGoogle = "google";
    const string ProviderApple = "apple";
    const string FeatureGoogle = "social_login_google";
    const string FeatureApple = "social_login_apple";
    const string SettingGoogleEnabled = "social_google_enabled";
    const string SettingAppleEnabled = "social_apple_enabled";

    Task<IReadOnlyList<SocialAuthConfigResponse>> ListAsync(string? scope = null, Guid? tenantId = null);
    Task<(bool Success, SocialAuthConfigResponse? Config, string? Error)> UpsertAsync(
        UpsertSocialAuthConfigRequest request, Guid actorUserId, bool isPlatformAdmin);
    Task<(bool Success, string? Error)> DeleteAsync(Guid id, Guid actorUserId, bool isPlatformAdmin);

    /// <summary>Tenant override → platform default (active + non-empty client id).</summary>
    Task<(string? ClientId, string CredentialsJson, string SourceScope)?> ResolveEffectiveAsync(
        Guid tenantId, string provider);

    Task<PublicAuthProvidersResponse> GetPublicProvidersAsync(Guid tenantId);
    Task<StoreSocialAuthSettingsResponse> GetStoreSettingsAsync(Guid tenantId);
    Task<(bool Success, StoreSocialAuthSettingsResponse? Settings, string? Error)> UpdateStoreEnableFlagsAsync(
        Guid tenantId, UpdateStoreSocialAuthSettingsRequest request, Guid actorUserId);
}

public class SocialAuthConfigService : ISocialAuthConfigService
{
    private readonly IDbConnection _db;
    private readonly IEntitlementService _entitlements;
    private readonly IAuditLogService _audit;
    private readonly ITenantContext _tenantContext;

    public SocialAuthConfigService(
        IDbConnection db,
        IEntitlementService entitlements,
        IAuditLogService audit,
        ITenantContext tenantContext)
    {
        _db = db;
        _entitlements = entitlements;
        _audit = audit;
        _tenantContext = tenantContext;
    }

    public async Task<IReadOnlyList<SocialAuthConfigResponse>> ListAsync(string? scope = null, Guid? tenantId = null)
    {
        var sql = @"
            SELECT id AS Id, scope AS Scope, tenant_id AS TenantId, provider AS Provider,
                   client_id AS ClientId, is_active AS IsActive,
                   (credentials_json IS NOT NULL AND credentials_json <> '{}' AND credentials_json <> '') AS HasCredentials,
                   created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM social_auth_configs
            WHERE (@Scope IS NULL OR scope = @Scope)
              AND (@TenantId IS NULL OR tenant_id = @TenantId)
            ORDER BY scope, provider";
        var rows = await _db.QueryAsync<SocialAuthConfigResponse>(sql, new
        {
            Scope = string.IsNullOrWhiteSpace(scope) ? null : scope.Trim().ToLowerInvariant(),
            TenantId = tenantId,
        });
        return rows.ToList();
    }

    public async Task<(bool Success, SocialAuthConfigResponse? Config, string? Error)> UpsertAsync(
        UpsertSocialAuthConfigRequest request, Guid actorUserId, bool isPlatformAdmin)
    {
        var provider = (request.Provider ?? string.Empty).Trim().ToLowerInvariant();
        if (provider is not (ISocialAuthConfigService.ProviderGoogle or ISocialAuthConfigService.ProviderApple))
        {
            return (false, null, "Provider must be google or apple.");
        }

        var scope = (request.Scope ?? "platform").Trim().ToLowerInvariant();
        if (scope is not ("platform" or "tenant"))
        {
            return (false, null, "Scope must be platform or tenant.");
        }

        var clientId = (request.ClientId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return (false, null, "Client ID is required.");
        }

        Guid? tenantId = null;
        if (scope == "platform")
        {
            if (!isPlatformAdmin)
            {
                return (false, null, "Only platform admins can manage platform social auth.");
            }

            tenantId = null;
        }
        else
        {
            tenantId = request.TenantId ?? TenantScope.TenantId(_tenantContext);
            if (tenantId == Guid.Empty)
            {
                return (false, null, "Tenant id is required for tenant-scoped config.");
            }

            if (!isPlatformAdmin)
            {
                var feature = FeatureKey(provider);
                try
                {
                    await _entitlements.EnsureAllowedAsync(tenantId.Value, feature);
                }
                catch (EntitlementDeniedException ex)
                {
                    return (false, null, ex.Message);
                }
            }
        }

        var existing = await _db.QueryFirstOrDefaultAsync<ExistingSocialRow>(@"
            SELECT id AS Id, credentials_json AS CredentialsJson, scope AS Scope
            FROM social_auth_configs
            WHERE scope = @Scope
              AND provider = @Provider
              AND ((@TenantId IS NULL AND tenant_id IS NULL) OR tenant_id = @TenantId)
            LIMIT 1",
            new { Scope = scope, Provider = provider, TenantId = tenantId });

        if (request.Id.HasValue && request.Id.Value != Guid.Empty && existing == null)
        {
            existing = await _db.QueryFirstOrDefaultAsync<ExistingSocialRow>(
                "SELECT id AS Id, credentials_json AS CredentialsJson, scope AS Scope FROM social_auth_configs WHERE id = @Id",
                new { Id = request.Id.Value });
            if (existing == null)
            {
                return (false, null, "Config not found.");
            }
        }

        if (existing != null && !isPlatformAdmin && existing.Scope == "platform")
        {
            return (false, null, "Store admins cannot edit platform social auth.");
        }

        var id = existing?.Id ?? Guid.NewGuid();
        var credentialsJson = MergeCredentials(existing?.CredentialsJson ?? "{}", request, provider);

        if (existing == null)
        {
            await _db.ExecuteAsync(@"
                INSERT INTO social_auth_configs
                    (id, scope, tenant_id, provider, client_id, credentials_json, is_active, created_at, updated_at)
                VALUES
                    (@Id, @Scope, @TenantId, @Provider, @ClientId, @CredentialsJson, @IsActive, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)",
                new
                {
                    Id = id,
                    Scope = scope,
                    TenantId = tenantId,
                    Provider = provider,
                    ClientId = clientId,
                    CredentialsJson = credentialsJson,
                    request.IsActive,
                });
        }
        else
        {
            await _db.ExecuteAsync(@"
                UPDATE social_auth_configs SET
                    client_id = @ClientId,
                    credentials_json = @CredentialsJson,
                    is_active = @IsActive,
                    updated_at = CURRENT_TIMESTAMP
                WHERE id = @Id",
                new
                {
                    Id = id,
                    ClientId = clientId,
                    CredentialsJson = credentialsJson,
                    request.IsActive,
                });
        }

        _audit.LogPlatformAction(actorUserId, "UpsertSocialAuthConfig", "SocialAuth", id.ToString(),
            new { scope, provider, tenantId, request.IsActive });

        var listed = await ListAsync(scope, tenantId);
        var config = listed.FirstOrDefault(c => c.Id == id)
                     ?? listed.FirstOrDefault(c => c.Provider == provider);
        return (true, config, null);
    }

    private sealed class ExistingSocialRow
    {
        public Guid Id { get; set; }
        public string CredentialsJson { get; set; } = "{}";
        public string Scope { get; set; } = "";
    }

    public async Task<(bool Success, string? Error)> DeleteAsync(Guid id, Guid actorUserId, bool isPlatformAdmin)
    {
        var row = await _db.QueryFirstOrDefaultAsync<(Guid Id, string Scope)>(
            "SELECT id AS Id, scope AS Scope FROM social_auth_configs WHERE id = @Id", new { Id = id });
        if (row.Id == Guid.Empty)
        {
            return (false, "Config not found.");
        }

        if (!isPlatformAdmin && row.Scope == "platform")
        {
            return (false, "Store admins cannot delete platform social auth.");
        }

        await _db.ExecuteAsync("DELETE FROM social_auth_configs WHERE id = @Id", new { Id = id });
        _audit.LogPlatformAction(actorUserId, "DeleteSocialAuthConfig", "SocialAuth", id.ToString());
        return (true, null);
    }

    public async Task<(string? ClientId, string CredentialsJson, string SourceScope)?> ResolveEffectiveAsync(
        Guid tenantId, string provider)
    {
        var p = provider.Trim().ToLowerInvariant();
        var tenant = await _db.QueryFirstOrDefaultAsync<ResolvedSocialRow>(@"
            SELECT client_id AS ClientId, COALESCE(credentials_json, '{}') AS CredentialsJson, is_active AS IsActive
            FROM social_auth_configs
            WHERE scope = 'tenant' AND tenant_id = @TenantId AND provider = @Provider
            LIMIT 1", new { TenantId = tenantId, Provider = p });

        if (tenant is { IsActive: true } && !string.IsNullOrWhiteSpace(tenant.ClientId))
        {
            return (tenant.ClientId.Trim(), tenant.CredentialsJson ?? "{}", "tenant");
        }

        var platform = await _db.QueryFirstOrDefaultAsync<ResolvedSocialRow>(@"
            SELECT client_id AS ClientId, COALESCE(credentials_json, '{}') AS CredentialsJson, is_active AS IsActive
            FROM social_auth_configs
            WHERE scope = 'platform' AND provider = @Provider
            LIMIT 1", new { Provider = p });

        if (platform is { IsActive: true } && !string.IsNullOrWhiteSpace(platform.ClientId))
        {
            return (platform.ClientId.Trim(), platform.CredentialsJson ?? "{}", "platform");
        }

        return null;
    }

    private sealed class ResolvedSocialRow
    {
        public string ClientId { get; set; } = "";
        public string CredentialsJson { get; set; } = "{}";
        public bool IsActive { get; set; }
    }

    public async Task<PublicAuthProvidersResponse> GetPublicProvidersAsync(Guid tenantId)
    {
        var google = await IsProviderPubliclyEnabledAsync(tenantId, ISocialAuthConfigService.ProviderGoogle);
        var apple = await IsProviderPubliclyEnabledAsync(tenantId, ISocialAuthConfigService.ProviderApple);
        return new PublicAuthProvidersResponse
        {
            GoogleEnabled = google.Enabled,
            AppleEnabled = apple.Enabled,
            GoogleClientId = google.ClientId,
            AppleClientId = apple.ClientId,
        };
    }

    public async Task<StoreSocialAuthSettingsResponse> GetStoreSettingsAsync(Guid tenantId)
    {
        var googleEntitled = await _entitlements.HasAsync(tenantId, ISocialAuthConfigService.FeatureGoogle);
        var appleEntitled = await _entitlements.HasAsync(tenantId, ISocialAuthConfigService.FeatureApple);
        var googleToggle = await GetBoolSettingAsync(tenantId, ISocialAuthConfigService.SettingGoogleEnabled);
        var appleToggle = await GetBoolSettingAsync(tenantId, ISocialAuthConfigService.SettingAppleEnabled);

        var effectiveGoogle = await ResolveEffectiveAsync(tenantId, ISocialAuthConfigService.ProviderGoogle);
        var effectiveApple = await ResolveEffectiveAsync(tenantId, ISocialAuthConfigService.ProviderApple);

        var tenantConfigs = await ListAsync("tenant", tenantId);
        var platformConfigs = await ListAsync("platform");

        return new StoreSocialAuthSettingsResponse
        {
            GoogleEntitled = googleEntitled,
            AppleEntitled = appleEntitled,
            GoogleEnabled = googleToggle,
            AppleEnabled = appleToggle,
            GoogleAvailable = googleEntitled && effectiveGoogle != null,
            AppleAvailable = appleEntitled && effectiveApple != null,
            EffectiveGoogleClientId = effectiveGoogle?.ClientId,
            EffectiveAppleClientId = effectiveApple?.ClientId,
            TenantGoogle = tenantConfigs.FirstOrDefault(c => c.Provider == ISocialAuthConfigService.ProviderGoogle),
            TenantApple = tenantConfigs.FirstOrDefault(c => c.Provider == ISocialAuthConfigService.ProviderApple),
            PlatformGoogleConfigured = platformConfigs.Any(c =>
                c.Provider == ISocialAuthConfigService.ProviderGoogle && c.IsActive && !string.IsNullOrWhiteSpace(c.ClientId)),
            PlatformAppleConfigured = platformConfigs.Any(c =>
                c.Provider == ISocialAuthConfigService.ProviderApple && c.IsActive && !string.IsNullOrWhiteSpace(c.ClientId)),
        };
    }

    public async Task<(bool Success, StoreSocialAuthSettingsResponse? Settings, string? Error)> UpdateStoreEnableFlagsAsync(
        Guid tenantId, UpdateStoreSocialAuthSettingsRequest request, Guid actorUserId)
    {
        if (request.GoogleEnabled)
        {
            try
            {
                await _entitlements.EnsureAllowedAsync(tenantId, ISocialAuthConfigService.FeatureGoogle);
            }
            catch (EntitlementDeniedException ex)
            {
                return (false, null, ex.Message);
            }

            if (await ResolveEffectiveAsync(tenantId, ISocialAuthConfigService.ProviderGoogle) == null)
            {
                return (false, null, "Google Client ID is not configured (platform default or store override).");
            }
        }

        if (request.AppleEnabled)
        {
            try
            {
                await _entitlements.EnsureAllowedAsync(tenantId, ISocialAuthConfigService.FeatureApple);
            }
            catch (EntitlementDeniedException ex)
            {
                return (false, null, ex.Message);
            }

            if (await ResolveEffectiveAsync(tenantId, ISocialAuthConfigService.ProviderApple) == null)
            {
                return (false, null, "Apple Client ID is not configured (platform default or store override).");
            }
        }

        await UpsertSettingAsync(tenantId, ISocialAuthConfigService.SettingGoogleEnabled, request.GoogleEnabled ? "true" : "false");
        await UpsertSettingAsync(tenantId, ISocialAuthConfigService.SettingAppleEnabled, request.AppleEnabled ? "true" : "false");
        _audit.LogPlatformAction(actorUserId, "UpdateStoreSocialAuthFlags", "StoreSettings", tenantId.ToString(),
            new { request.GoogleEnabled, request.AppleEnabled });

        return (true, await GetStoreSettingsAsync(tenantId), null);
    }

    private async Task<(bool Enabled, string? ClientId)> IsProviderPubliclyEnabledAsync(Guid tenantId, string provider)
    {
        var feature = FeatureKey(provider);
        if (!await _entitlements.HasAsync(tenantId, feature))
        {
            return (false, null);
        }

        var settingKey = provider == ISocialAuthConfigService.ProviderGoogle
            ? ISocialAuthConfigService.SettingGoogleEnabled
            : ISocialAuthConfigService.SettingAppleEnabled;
        if (!await GetBoolSettingAsync(tenantId, settingKey))
        {
            return (false, null);
        }

        var resolved = await ResolveEffectiveAsync(tenantId, provider);
        if (resolved == null || string.IsNullOrWhiteSpace(resolved.Value.ClientId))
        {
            return (false, null);
        }

        return (true, resolved.Value.ClientId);
    }

    private static string FeatureKey(string provider) =>
        provider == ISocialAuthConfigService.ProviderApple
            ? ISocialAuthConfigService.FeatureApple
            : ISocialAuthConfigService.FeatureGoogle;

    private async Task<bool> GetBoolSettingAsync(Guid tenantId, string key)
    {
        var value = await _db.QueryFirstOrDefaultAsync<string>(
            "SELECT value FROM store_settings WHERE key = @Key AND tenant_id = @TenantId",
            new { Key = key, TenantId = tenantId });
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (bool.TryParse(value, out var b)) return b;
        return value.Trim().ToLowerInvariant() is "1" or "yes" or "on";
    }

    private async Task UpsertSettingAsync(Guid tenantId, string key, string value)
    {
        await _db.ExecuteAsync(@"
            INSERT INTO store_settings (key, value, tenant_id, updated_at)
            VALUES (@Key, @Value, @TenantId, NOW())
            ON CONFLICT (tenant_id, key) DO UPDATE
            SET value = EXCLUDED.value, updated_at = NOW()",
            new { Key = key, Value = value, TenantId = tenantId });
    }

    private static string MergeCredentials(string existingJson, UpsertSocialAuthConfigRequest request, string provider)
    {
        Dictionary<string, string> map;
        try
        {
            map = JsonSerializer.Deserialize<Dictionary<string, string>>(existingJson)
                  ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        if (provider == ISocialAuthConfigService.ProviderGoogle)
        {
            if (!string.IsNullOrWhiteSpace(request.ClientSecret))
            {
                map["clientSecret"] = request.ClientSecret.Trim();
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(request.ClientSecret))
            {
                map["clientSecret"] = request.ClientSecret.Trim();
            }

            if (!string.IsNullOrWhiteSpace(request.TeamId))
            {
                map["teamId"] = request.TeamId.Trim();
            }

            if (!string.IsNullOrWhiteSpace(request.KeyId))
            {
                map["keyId"] = request.KeyId.Trim();
            }

            if (!string.IsNullOrWhiteSpace(request.PrivateKey))
            {
                map["privateKey"] = request.PrivateKey.Trim();
            }
        }

        return JsonSerializer.Serialize(map);
    }
}
