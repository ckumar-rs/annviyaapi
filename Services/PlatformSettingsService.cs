using System.Data;
using Dapper;
using ECommerce.DTOs;

namespace ECommerce.Services;

public interface IPlatformSettingsService
{
    Task<string?> GetAsync(string key);
    Task SetAsync(string key, string value);
    Task<PlatformNotificationSettingsResponse> GetNotificationSettingsAsync();
    Task<PlatformNotificationSettingsResponse> UpsertNotificationSettingsAsync(
        UpsertPlatformNotificationSettingsRequest request,
        Guid actorUserId);
    Task<bool> GetBoolAsync(string key, bool defaultValue = false);
}

public class PlatformSettingsService : IPlatformSettingsService
{
    public const string EmailResendApiKey = "Email:ResendApiKey";
    public const string EmailFromEmail = "Email:FromEmail";
    public const string EmailFromName = "Email:FromName";
    public const string SmsGupshupApiKey = "SMS:GupshupApiKey";
    public const string SmsGupshupAppName = "SMS:GupshupAppName";
    public const string TlsAutoMarkReady = "Tls:AutoMarkReadyAfterDnsVerify";
    public const string TlsWebhookSecret = "Tls:WebhookSecret";
    public const string AuditRetentionDays = "Platform:AuditRetentionDays";
    public const string ImpersonationTtlMinutes = "Platform:ImpersonationTtlMinutes";
    public const string BillingGraceDays = "Billing:GraceDays";
    public const string BillingDunningEmailEnabled = "Billing:DunningEmailEnabled";
    public const string SupportSlaHours = "Support:SlaHours";
    public const string SupportSlaNote = "Support:SlaNote";
    public const string MaintenanceMode = "Platform:MaintenanceMode";
    public const string PlatformBanner = "Platform:Banner";

    private static readonly HashSet<string> SecretKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        EmailResendApiKey,
        SmsGupshupApiKey,
        TlsWebhookSecret
    };

    private readonly IDbConnection _db;
    private readonly IConfiguration _configuration;
    private readonly IAuditLogService _audit;
    private readonly IPlatformSecretProtector _protector;

    public PlatformSettingsService(
        IDbConnection db,
        IConfiguration configuration,
        IAuditLogService audit,
        IPlatformSecretProtector protector)
    {
        _db = db;
        _configuration = configuration;
        _audit = audit;
        _protector = protector;
    }

    public async Task<string?> GetAsync(string key)
    {
        var fromDb = await _db.QueryFirstOrDefaultAsync<string?>(
            "SELECT value FROM platform_settings WHERE key = @Key",
            new { Key = key });
        if (!string.IsNullOrWhiteSpace(fromDb))
        {
            return SecretKeys.Contains(key) ? _protector.Unprotect(fromDb) : fromDb;
        }

        return _configuration[key];
    }

    public async Task SetAsync(string key, string value)
    {
        var toStore = value ?? "";
        if (SecretKeys.Contains(key) && !string.IsNullOrEmpty(toStore))
        {
            toStore = _protector.Protect(toStore);
        }

        await _db.ExecuteAsync(@"
            INSERT INTO platform_settings (key, value, updated_at)
            VALUES (@Key, @Value, CURRENT_TIMESTAMP)
            ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = CURRENT_TIMESTAMP",
            new { Key = key, Value = toStore });
    }

    public async Task<bool> GetBoolAsync(string key, bool defaultValue = false)
    {
        var raw = await GetAsync(key);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        return raw.Equals("true", StringComparison.OrdinalIgnoreCase)
            || raw == "1"
            || raw.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<PlatformNotificationSettingsResponse> GetNotificationSettingsAsync()
    {
        var resend = await GetAsync(EmailResendApiKey) ?? "";
        var fromEmail = await GetAsync(EmailFromEmail) ?? _configuration["Email:FromEmail"] ?? "";
        var fromName = await GetAsync(EmailFromName) ?? _configuration["Email:FromName"] ?? "";
        var smsKey = await GetAsync(SmsGupshupApiKey) ?? "";
        var smsApp = await GetAsync(SmsGupshupAppName) ?? "";
        var autoTls = await GetBoolAsync(TlsAutoMarkReady, defaultValue: true);
        var webhook = await GetAsync(TlsWebhookSecret) ?? "";
        var retentionRaw = await GetAsync(AuditRetentionDays);
        var retention = int.TryParse(retentionRaw, out var days) ? days : 90;
        var ttlRaw = await GetAsync(ImpersonationTtlMinutes);
        var ttl = int.TryParse(ttlRaw, out var minutes) ? minutes : 60;
        var graceRaw = await GetAsync(BillingGraceDays);
        var grace = int.TryParse(graceRaw, out var graceDays) ? graceDays : 7;
        var dunning = await GetBoolAsync(BillingDunningEmailEnabled, defaultValue: true);
        var slaRaw = await GetAsync(SupportSlaHours);
        var slaHours = int.TryParse(slaRaw, out var slaH) ? slaH : 24;
        var slaNote = await GetAsync(SupportSlaNote) ?? "";
        var maintenance = await GetBoolAsync(MaintenanceMode, defaultValue: false);
        var banner = await GetAsync(PlatformBanner) ?? "";

        return new PlatformNotificationSettingsResponse
        {
            ResendApiKeyMasked = MaskSecret(resend),
            HasResendApiKey = !string.IsNullOrWhiteSpace(resend),
            FromEmail = fromEmail,
            FromName = fromName,
            GupshupApiKeyMasked = MaskSecret(smsKey),
            HasGupshupApiKey = !string.IsNullOrWhiteSpace(smsKey),
            GupshupAppName = smsApp,
            AutoMarkTlsReadyAfterDnsVerify = autoTls,
            HasTlsWebhookSecret = !string.IsNullOrWhiteSpace(webhook),
            TlsWebhookSecretMasked = MaskSecret(webhook),
            AuditRetentionDays = retention,
            ImpersonationTtlMinutes = Math.Clamp(ttl, 5, 24 * 60),
            BillingGraceDays = Math.Clamp(grace, 1, 90),
            BillingDunningEmailEnabled = dunning,
            SupportSlaHours = Math.Clamp(slaHours, 1, 168),
            SupportSlaNote = slaNote,
            MaintenanceMode = maintenance,
            PlatformBanner = banner,
            SecretsEncryptedAtRest = true
        };
    }

    public async Task<PlatformNotificationSettingsResponse> UpsertNotificationSettingsAsync(
        UpsertPlatformNotificationSettingsRequest request,
        Guid actorUserId)
    {
        if (!string.IsNullOrWhiteSpace(request.ResendApiKey) && !LooksMasked(request.ResendApiKey))
        {
            await SetAsync(EmailResendApiKey, request.ResendApiKey.Trim());
        }

        if (request.FromEmail != null)
        {
            await SetAsync(EmailFromEmail, request.FromEmail.Trim());
        }

        if (request.FromName != null)
        {
            await SetAsync(EmailFromName, request.FromName.Trim());
        }

        if (!string.IsNullOrWhiteSpace(request.GupshupApiKey) && !LooksMasked(request.GupshupApiKey))
        {
            await SetAsync(SmsGupshupApiKey, request.GupshupApiKey.Trim());
        }

        if (request.GupshupAppName != null)
        {
            await SetAsync(SmsGupshupAppName, request.GupshupAppName.Trim());
        }

        if (request.AutoMarkTlsReadyAfterDnsVerify.HasValue)
        {
            await SetAsync(TlsAutoMarkReady, request.AutoMarkTlsReadyAfterDnsVerify.Value ? "true" : "false");
        }

        if (!string.IsNullOrWhiteSpace(request.TlsWebhookSecret) && !LooksMasked(request.TlsWebhookSecret))
        {
            await SetAsync(TlsWebhookSecret, request.TlsWebhookSecret.Trim());
        }

        if (request.AuditRetentionDays.HasValue)
        {
            await SetAsync(AuditRetentionDays, Math.Clamp(request.AuditRetentionDays.Value, 7, 3650).ToString());
        }

        if (request.ImpersonationTtlMinutes.HasValue)
        {
            await SetAsync(ImpersonationTtlMinutes, Math.Clamp(request.ImpersonationTtlMinutes.Value, 5, 24 * 60).ToString());
        }

        if (request.BillingGraceDays.HasValue)
        {
            await SetAsync(BillingGraceDays, Math.Clamp(request.BillingGraceDays.Value, 1, 90).ToString());
        }

        if (request.BillingDunningEmailEnabled.HasValue)
        {
            await SetAsync(BillingDunningEmailEnabled, request.BillingDunningEmailEnabled.Value ? "true" : "false");
        }

        if (request.SupportSlaHours.HasValue)
        {
            await SetAsync(SupportSlaHours, Math.Clamp(request.SupportSlaHours.Value, 1, 168).ToString());
        }

        if (request.SupportSlaNote != null)
        {
            await SetAsync(SupportSlaNote, request.SupportSlaNote.Trim());
        }

        if (request.MaintenanceMode.HasValue)
        {
            await SetAsync(MaintenanceMode, request.MaintenanceMode.Value ? "true" : "false");
        }

        if (request.PlatformBanner != null)
        {
            var banner = request.PlatformBanner.Trim();
            if (banner.Length > 500) banner = banner[..500];
            await SetAsync(PlatformBanner, banner);
        }

        _audit.LogPlatformAction(actorUserId, "UpsertNotificationSettings", "PlatformSettings", null,
            new
            {
                request.FromEmail,
                request.FromName,
                request.GupshupAppName,
                request.AutoMarkTlsReadyAfterDnsVerify,
                request.AuditRetentionDays,
                request.ImpersonationTtlMinutes,
                request.BillingGraceDays,
                request.BillingDunningEmailEnabled,
                request.SupportSlaHours,
                request.MaintenanceMode,
                BannerSet = request.PlatformBanner != null,
                ResendUpdated = !string.IsNullOrWhiteSpace(request.ResendApiKey) && !LooksMasked(request.ResendApiKey!),
                SmsKeyUpdated = !string.IsNullOrWhiteSpace(request.GupshupApiKey) && !LooksMasked(request.GupshupApiKey!),
                TlsWebhookUpdated = !string.IsNullOrWhiteSpace(request.TlsWebhookSecret) && !LooksMasked(request.TlsWebhookSecret!)
            });

        return await GetNotificationSettingsAsync();
    }

    private static bool LooksMasked(string value) =>
        value.Contains('•', StringComparison.Ordinal) || value.Contains('*', StringComparison.Ordinal);

    private static string MaskSecret(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var trimmed = value.Trim();
        if (trimmed.Length <= 4)
        {
            return "••••";
        }

        return "••••" + trimmed[^Math.Min(4, trimmed.Length)..];
    }
}
