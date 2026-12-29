using System.Data;
using System.Text.Json;
using Dapper;
using ECommerce.Utils;

namespace ECommerce.Services;

public class SMSService : ISMSService
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<SMSService> _logger;
    private readonly HttpClient _httpClient;
    private readonly IPlatformSettingsService _settings;
    private readonly IDbConnection _db;
    private readonly ITenantContext _tenantContext;
    private readonly IEntitlementService _entitlements;
    private readonly IStoreSettingsService _storeSettings;

    public SMSService(
        IConfiguration configuration,
        ILogger<SMSService> logger,
        IHttpClientFactory httpClientFactory,
        IPlatformSettingsService settings,
        IDbConnection db,
        ITenantContext tenantContext,
        IEntitlementService entitlements,
        IStoreSettingsService storeSettings)
    {
        _configuration = configuration;
        _logger = logger;
        _httpClient = httpClientFactory.CreateClient();
        _httpClient.BaseAddress = new Uri("https://api.gupshup.io/");
        _settings = settings;
        _db = db;
        _tenantContext = tenantContext;
        _entitlements = entitlements;
        _storeSettings = storeSettings;
    }

    public Task SendSMSAsync(string to, string message) =>
        SendSMSAsync(to, message, _tenantContext.TenantId);

    public async Task SendSMSAsync(string to, string message, Guid? tenantId)
    {
        var destination = (to ?? "").Trim();
        if (string.IsNullOrWhiteSpace(destination))
        {
            await LogSendAsync(tenantId, destination, "Failed", "Empty destination");
            return;
        }

        try
        {
            var apiKey = await _settings.GetAsync(PlatformSettingsService.SmsGupshupApiKey)
                ?? _configuration["SMS:GupshupApiKey"];
            var appName = await _settings.GetAsync(PlatformSettingsService.SmsGupshupAppName)
                ?? _configuration["SMS:GupshupAppName"];

            if (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(appName))
            {
                _logger.LogWarning("Gupshup not configured; SMS not sent to {To}", destination);
                await LogSendAsync(tenantId, destination, "Skipped", "Provider not configured");
                return;
            }

            if (tenantId.HasValue && tenantId.Value != Guid.Empty)
            {
                var enabled = await _entitlements.HasAsync(tenantId.Value, "sms_credits");
                if (!enabled)
                {
                    await LogSendAsync(tenantId, destination, "Denied", "Plan does not include sms_credits");
                    _logger.LogWarning("SMS denied for tenant {TenantId}: feature not entitled", tenantId);
                    return;
                }

                var used = await _db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*)::int FROM sms_send_log
                    WHERE tenant_id = @TenantId
                      AND status = 'Sent'
                      AND created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days'",
                    new { TenantId = tenantId.Value });
                try
                {
                    await _entitlements.EnsureWithinLimitAsync(tenantId.Value, "sms_credits", used);
                }
                catch (EntitlementDeniedException ex)
                {
                    await LogSendAsync(tenantId, destination, "Denied", ex.Message);
                    _logger.LogWarning("SMS credit limit reached for tenant {TenantId}", tenantId);
                    return;
                }
            }

            _httpClient.DefaultRequestHeaders.Clear();
            _httpClient.DefaultRequestHeaders.Add("apikey", apiKey);

            var formData = new List<KeyValuePair<string, string>>
            {
                new("channel", "sms"),
                new("source", appName),
                new("destination", destination),
                new("message", JsonSerializer.Serialize(new { type = "text", text = message }))
            };

            var response = await _httpClient.PostAsync("sm/api/v1/msg", new FormUrlEncodedContent(formData));

            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation("SMS sent successfully to {To}", destination);
                await LogSendAsync(tenantId, destination, "Sent", null);
            }
            else
            {
                var errorContent = await response.Content.ReadAsStringAsync();
                _logger.LogError("Failed to send SMS to {To}. Status: {Status}, Error: {Error}",
                    destination, response.StatusCode, errorContent);
                await LogSendAsync(tenantId, destination, "Failed", errorContent);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending SMS to {To}", destination);
            await LogSendAsync(tenantId, destination, "Failed", ex.Message);
        }
    }

    public async Task SendOTPAsync(string to, string otp)
    {
        var message = $"Your verification code is {otp}. Valid for 10 minutes. Do not share this code with anyone.";
        await SendSMSAsync(to, message);
    }

    public async Task SendOrderConfirmationAsync(string to, string orderCode, decimal total)
    {
        var code = OrderCodeRules.Display(orderCode);
        var cfg = await _storeSettings.GetCurrencySettingsAsync();
        var region = StoreCurrencyFx.NormalizeRegion(cfg.DefaultRegion);
        var message = $"Order confirmed! {code} — Total {StoreCurrencyFx.Format(total, region)}. Thank you!";
        await SendSMSAsync(to, message);
    }

    public async Task SendOrderStatusUpdateAsync(string to, string orderCode, string status)
    {
        var statusMessages = new Dictionary<string, string>
        {
            { "Paid", "Your payment for order #{0} has been confirmed." },
            { "Packed", "Your order #{0} has been packed and is ready for shipment." },
            { "Shipped", "Great news! Your order #{0} has been shipped. Track it using the tracking number provided." },
            { "Delivered", "Your order #{0} has been delivered! We hope you enjoy your purchase." },
            { "Cancelled", "Your order #{0} has been cancelled. Contact support if you have questions." }
        };

        var messageTemplate = statusMessages.ContainsKey(status)
            ? statusMessages[status]
            : "Your order #{0} status has been updated to {1}.";

        var code = OrderCodeRules.Display(orderCode);
        var message = string.Format(messageTemplate, code, status);
        await SendSMSAsync(to, message);
    }

    public async Task SendOrderNotificationAsync(string to, string orderCode)
    {
        var code = OrderCodeRules.Display(orderCode);
        var message = $"Your order {code} is confirmed and being processed. Thank you!";
        await SendSMSAsync(to, message);
    }

    private async Task LogSendAsync(Guid? tenantId, string destination, string status, string? error)
    {
        try
        {
            var masked = MaskDestination(destination);
            await _db.ExecuteAsync(@"
                INSERT INTO sms_send_log (id, tenant_id, destination, status, provider, error, created_at)
                VALUES (@Id, @TenantId, @Destination, @Status, 'gupshup', @Error, CURRENT_TIMESTAMP)",
                new
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId is { } tid && tid != Guid.Empty ? tid : (Guid?)null,
                    Destination = masked,
                    Status = status,
                    Error = error
                });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write sms_send_log");
        }
    }

    private static string MaskDestination(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination)) return "";
        var d = destination.Trim();
        if (d.Length <= 4) return "****";
        return new string('*', Math.Max(0, d.Length - 4)) + d[^4..];
    }
}
