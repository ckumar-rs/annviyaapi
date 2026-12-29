using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using ECommerce.DTOs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ECommerce.Services;

public interface IAbandonedCartService
{
    Task<AbandonedCartSettingsResponse> GetSettingsAsync(Guid tenantId);
    Task<(bool Success, AbandonedCartSettingsResponse? Settings, string? Error)> UpsertSettingsAsync(
        Guid tenantId, UpsertAbandonedCartSettingsRequest request, Guid actorUserId);
    Task<IReadOnlyList<AbandonedCartListItem>> ListAsync(Guid tenantId, int limit = 50);
    Task<(bool Success, string? Error)> CaptureAsync(Guid tenantId, Guid? storeId, Guid? userId, CaptureAbandonedCartRequest request);
    Task<AbandonedCartRecoverResponse?> GetByTokenAsync(string token);
    Task MarkRecoveredAsync(string token);
    Task<int> ProcessDueRemindersAsync(CancellationToken cancellationToken = default);
}

public class AbandonedCartService : IAbandonedCartService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly IDbConnection _db;
    private readonly IEntitlementService _entitlements;
    private readonly IEmailService _email;
    private readonly ISMSService _sms;
    private readonly IWelcomeOfferService _welcome;
    private readonly IAuditLogService _audit;
    private readonly IConfiguration _config;
    private readonly ILogger<AbandonedCartService> _logger;

    public AbandonedCartService(
        IDbConnection db,
        IEntitlementService entitlements,
        IEmailService email,
        ISMSService sms,
        IWelcomeOfferService welcome,
        IAuditLogService audit,
        IConfiguration config,
        ILogger<AbandonedCartService> logger)
    {
        _db = db;
        _entitlements = entitlements;
        _email = email;
        _sms = sms;
        _welcome = welcome;
        _audit = audit;
        _config = config;
        _logger = logger;
    }

    public async Task<AbandonedCartSettingsResponse> GetSettingsAsync(Guid tenantId)
    {
        var row = await _db.QuerySingleOrDefaultAsync<AbandonedCartSettingsResponse>(@"
            SELECT tenant_id AS TenantId, is_enabled AS IsEnabled, delay_minutes AS DelayMinutes,
                   COALESCE(step2_delay_minutes, 1440) AS Step2DelayMinutes,
                   COALESCE(step3_delay_minutes, 2880) AS Step3DelayMinutes,
                   COALESCE(incentive_min_cart_total, 75) AS IncentiveMinCartTotal,
                   email_subject AS EmailSubject, email_intro AS EmailIntro,
                   discount_coupon_code AS DiscountCouponCode
            FROM abandoned_cart_settings WHERE tenant_id = @TenantId",
            new { TenantId = tenantId });

        return row ?? new AbandonedCartSettingsResponse { TenantId = tenantId };
    }

    public async Task<(bool Success, AbandonedCartSettingsResponse? Settings, string? Error)> UpsertSettingsAsync(
        Guid tenantId, UpsertAbandonedCartSettingsRequest request, Guid actorUserId)
    {
        try
        {
            await _entitlements.EnsureAllowedAsync(tenantId, "abandoned_cart");
        }
        catch (EntitlementDeniedException ex)
        {
            return (false, null, ex.Message);
        }

        var step1 = Math.Clamp(request.DelayMinutes, 5, 10080);
        var step2 = Math.Max(request.Step2DelayMinutes, step1 + 30);
        var step3 = Math.Max(request.Step3DelayMinutes, step2 + 30);

        await _db.ExecuteAsync(@"
            INSERT INTO abandoned_cart_settings
                (tenant_id, is_enabled, delay_minutes, step2_delay_minutes, step3_delay_minutes,
                 incentive_min_cart_total, email_subject, email_intro, discount_coupon_code, updated_at)
            VALUES
                (@TenantId, @IsEnabled, @DelayMinutes, @Step2DelayMinutes, @Step3DelayMinutes,
                 @IncentiveMinCartTotal, @EmailSubject, @EmailIntro, @DiscountCouponCode, CURRENT_TIMESTAMP)
            ON CONFLICT (tenant_id) DO UPDATE SET
                is_enabled = EXCLUDED.is_enabled,
                delay_minutes = EXCLUDED.delay_minutes,
                step2_delay_minutes = EXCLUDED.step2_delay_minutes,
                step3_delay_minutes = EXCLUDED.step3_delay_minutes,
                incentive_min_cart_total = EXCLUDED.incentive_min_cart_total,
                email_subject = EXCLUDED.email_subject,
                email_intro = EXCLUDED.email_intro,
                discount_coupon_code = EXCLUDED.discount_coupon_code,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                TenantId = tenantId,
                request.IsEnabled,
                DelayMinutes = step1,
                Step2DelayMinutes = step2,
                Step3DelayMinutes = step3,
                IncentiveMinCartTotal = Math.Max(0, request.IncentiveMinCartTotal),
                EmailSubject = request.EmailSubject.Trim(),
                EmailIntro = request.EmailIntro.Trim(),
                DiscountCouponCode = string.IsNullOrWhiteSpace(request.DiscountCouponCode)
                    ? null
                    : request.DiscountCouponCode.Trim()
            });

        _audit.LogPlatformAction(actorUserId, "UpsertAbandonedCartSettings", "Tenant", tenantId.ToString(),
            new { request.IsEnabled, DelayMinutes = step1, Step2DelayMinutes = step2, Step3DelayMinutes = step3 });

        return (true, await GetSettingsAsync(tenantId), null);
    }

    public async Task<IReadOnlyList<AbandonedCartListItem>> ListAsync(Guid tenantId, int limit = 50)
    {
        var rows = (await _db.QueryAsync<(Guid Id, string Email, decimal CartTotal, string Currency, string Status,
            DateTime? ReminderSentAt, DateTime? RecoveredAt, DateTime CreatedAt, string ItemsJson)>(@"
            SELECT id, email, cart_total, currency, status, reminder_sent_at, recovered_at, created_at, items_json
            FROM abandoned_carts
            WHERE tenant_id = @TenantId
            ORDER BY created_at DESC
            LIMIT @Limit",
            new { TenantId = tenantId, Limit = limit })).ToList();

        return rows.Select(r =>
        {
            var count = 0;
            try
            {
                count = JsonSerializer.Deserialize<List<AbandonedCartLineDto>>(r.ItemsJson, JsonOpts)?.Count ?? 0;
            }
            catch { /* ignore */ }

            return new AbandonedCartListItem
            {
                Id = r.Id,
                Email = r.Email,
                CartTotal = r.CartTotal,
                Currency = r.Currency,
                Status = r.Status,
                ReminderSentAt = r.ReminderSentAt,
                RecoveredAt = r.RecoveredAt,
                CreatedAt = r.CreatedAt,
                ItemCount = count
            };
        }).ToList();
    }

    public async Task<(bool Success, string? Error)> CaptureAsync(
        Guid tenantId, Guid? storeId, Guid? userId, CaptureAbandonedCartRequest request)
    {
        if (!await _entitlements.HasAsync(tenantId, "abandoned_cart"))
        {
            return (true, null); // silently no-op on Free
        }

        var settings = await GetSettingsAsync(tenantId);
        if (!settings.IsEnabled)
        {
            return (true, null);
        }

        var email = request.Email.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email) || request.Items.Count == 0)
        {
            return (false, "Email and cart items are required.");
        }

        var total = request.Items.Sum(i => i.UnitPrice * i.Quantity);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var itemsJson = JsonSerializer.Serialize(request.Items, JsonOpts);

        // Collapse open carts for same email into one open row
        await _db.ExecuteAsync(@"
            UPDATE abandoned_carts SET status = 'Superseded', updated_at = CURRENT_TIMESTAMP
            WHERE tenant_id = @TenantId AND lower(email) = @Email AND status = 'Open'",
            new { TenantId = tenantId, Email = email });

        var phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        var smsConsent = request.SmsConsent && !string.IsNullOrWhiteSpace(phone);
        var waConsent = request.WhatsAppConsent && !string.IsNullOrWhiteSpace(phone);

        await _db.ExecuteAsync(@"
            INSERT INTO abandoned_carts
                (tenant_id, store_id, user_id, email, recovery_token, items_json, cart_total, currency,
                 status, reminder_step, incentive_offered, phone, sms_consent, whatsapp_consent,
                 created_at, updated_at)
            VALUES
                (@TenantId, @StoreId, @UserId, @Email, @Token, @ItemsJson, @Total, @Currency,
                 'Open', 0, FALSE, @Phone, @SmsConsent, @WhatsAppConsent,
                 CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)",
            new
            {
                TenantId = tenantId,
                StoreId = storeId,
                UserId = userId,
                Email = email,
                Token = token,
                ItemsJson = itemsJson,
                Total = total,
                Currency = string.IsNullOrWhiteSpace(request.Currency) ? "INR" : request.Currency.Trim().ToUpperInvariant(),
                Phone = phone,
                SmsConsent = smsConsent,
                WhatsAppConsent = waConsent,
            });

        try
        {
            await _welcome.TrySendFirstOrderWelcomeAsync(tenantId, email);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Welcome offer after cart capture failed");
        }

        return (true, null);
    }

    public async Task<AbandonedCartRecoverResponse?> GetByTokenAsync(string token)
    {
        var row = await _db.QuerySingleOrDefaultAsync<dynamic>(@"
            SELECT a.id, a.email, a.cart_total, a.currency, a.status, a.items_json, a.tenant_id,
                   a.incentive_offered, s.discount_coupon_code
            FROM abandoned_carts a
            LEFT JOIN abandoned_cart_settings s ON s.tenant_id = a.tenant_id
            WHERE a.recovery_token = @Token",
            new { Token = token?.Trim() });

        if (row == null) return null;

        var items = JsonSerializer.Deserialize<List<AbandonedCartLineDto>>((string)row.items_json, JsonOpts)
                    ?? new List<AbandonedCartLineDto>();

        var offered = (bool)(row.incentive_offered ?? false);
        string? coupon = offered ? (string?)row.discount_coupon_code : null;

        return new AbandonedCartRecoverResponse
        {
            Id = (Guid)row.id,
            Email = (string)row.email,
            CartTotal = (decimal)row.cart_total,
            Currency = (string)row.currency,
            Status = (string)row.status,
            DiscountCouponCode = coupon,
            Items = items
        };
    }

    public async Task MarkRecoveredAsync(string token)
    {
        await _db.ExecuteAsync(@"
            UPDATE abandoned_carts
            SET status = 'Recovered', recovered_at = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP
            WHERE recovery_token = @Token AND status IN ('Open', 'Reminded')",
            new { Token = token?.Trim() });
    }

    public async Task<int> ProcessDueRemindersAsync(CancellationToken cancellationToken = default)
    {
        // Bypass RLS for cross-tenant job
        await _db.ExecuteAsync("SELECT set_config('app.bypass_rls', 'on', false);");

        var due = (await _db.QueryAsync<DueCartRow>(@"
            SELECT a.id AS Id, a.tenant_id AS TenantId, a.email AS Email, a.recovery_token AS Token,
                   a.cart_total AS CartTotal, a.currency AS Currency, a.items_json AS ItemsJson,
                   COALESCE(a.reminder_step, 0) AS ReminderStep,
                   a.phone AS Phone,
                   COALESCE(a.sms_consent, FALSE) AS SmsConsent,
                   COALESCE(a.whatsapp_consent, FALSE) AS WhatsAppConsent,
                   s.email_subject AS Subject, s.email_intro AS Intro, s.discount_coupon_code AS CouponCode,
                   s.delay_minutes AS DelayMinutes,
                   COALESCE(s.step2_delay_minutes, 1440) AS Step2DelayMinutes,
                   COALESCE(s.step3_delay_minutes, 2880) AS Step3DelayMinutes,
                   COALESCE(s.incentive_min_cart_total, 75) AS IncentiveMinCartTotal
            FROM abandoned_carts a
            INNER JOIN abandoned_cart_settings s ON s.tenant_id = a.tenant_id AND s.is_enabled = TRUE
            WHERE a.status = 'Open'
              AND COALESCE(a.reminder_step, 0) < 3
              AND (
                    (COALESCE(a.reminder_step, 0) = 0
                     AND a.created_at <= CURRENT_TIMESTAMP - (s.delay_minutes || ' minutes')::interval)
                 OR (COALESCE(a.reminder_step, 0) = 1
                     AND a.created_at <= CURRENT_TIMESTAMP - (COALESCE(s.step2_delay_minutes, 1440) || ' minutes')::interval)
                 OR (COALESCE(a.reminder_step, 0) = 2
                     AND a.created_at <= CURRENT_TIMESTAMP - (COALESCE(s.step3_delay_minutes, 2880) || ' minutes')::interval)
              )
            ORDER BY a.created_at
            LIMIT 50")).ToList();

        var sent = 0;
        var frontend = (_config["FrontendUrl"] ?? "http://localhost:3000").TrimEnd('/');

        foreach (var cart in due)
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (!await _entitlements.HasAsync(cart.TenantId, "abandoned_cart")) continue;

            var nextStep = cart.ReminderStep + 1;
            if (nextStep < 1 || nextStep > 3) continue;

            try
            {
                var offerIncentive = nextStep == 3
                    && cart.CartTotal >= cart.IncentiveMinCartTotal
                    && !string.IsNullOrWhiteSpace(cart.CouponCode);

                var (subject, intro) = BuildStepCopy(cart.Subject, cart.Intro, nextStep, offerIncentive);
                var recoverUrl = $"{frontend}/cart/recover?token={cart.Token}";
                var html = BuildEmailHtml(
                    intro,
                    cart.CartTotal,
                    cart.Currency,
                    offerIncentive ? cart.CouponCode : null,
                    recoverUrl,
                    nextStep,
                    offerIncentive);
                await _email.SendEmailAsync(cart.Email, subject, StripHtml(html), html);

                if (!string.IsNullOrWhiteSpace(cart.Phone) && (cart.SmsConsent || cart.WhatsAppConsent))
                {
                    var smsBody = BuildSmsBody(nextStep, recoverUrl, offerIncentive ? cart.CouponCode : null, cart.WhatsAppConsent);
                    try
                    {
                        await _sms.SendSMSAsync(cart.Phone, smsBody);
                    }
                    catch (Exception smsEx)
                    {
                        _logger.LogWarning(smsEx, "Abandoned cart SMS failed for {Id}", cart.Id);
                    }
                }

                var finalStatus = nextStep >= 3 ? "Reminded" : "Open";
                await _db.ExecuteAsync(@"
                    UPDATE abandoned_carts
                    SET reminder_step = @Step,
                        reminder_sent_at = COALESCE(reminder_sent_at, CURRENT_TIMESTAMP),
                        last_reminder_at = CURRENT_TIMESTAMP,
                        incentive_offered = CASE WHEN @Incentive THEN TRUE ELSE incentive_offered END,
                        status = @Status,
                        updated_at = CURRENT_TIMESTAMP
                    WHERE id = @Id AND status = 'Open'",
                    new
                    {
                        cart.Id,
                        Step = nextStep,
                        Status = finalStatus,
                        Incentive = offerIncentive,
                    });
                sent++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Abandoned cart reminder failed for {Id} step {Step}", cart.Id, nextStep);
            }
        }

        await _db.ExecuteAsync("SELECT set_config('app.bypass_rls', 'off', false);");
        return sent;
    }

    private static (string Subject, string Intro) BuildStepCopy(
        string baseSubject, string baseIntro, int step, bool offerIncentive)
    {
        return step switch
        {
            1 => (baseSubject, baseIntro),
            2 => (
                "Your cart is still waiting",
                "Just a reminder — the items you picked are still saved. Complete checkout when you're ready."),
            3 when offerIncentive => (
                "Last chance — a little something for finishing your order",
                "We saved your cart. Use the recovery code below on this high-value cart before it expires."),
            3 => (
                "Last chance to finish your order",
                "Your cart is still here. Head back now before stock moves on."),
            _ => (baseSubject, baseIntro),
        };
    }

    private static string BuildEmailHtml(
        string intro,
        decimal total,
        string currency,
        string? coupon,
        string recoverUrl,
        int step,
        bool offerIncentive)
    {
        var couponBlock = string.IsNullOrWhiteSpace(coupon)
            ? ""
            : $"<p style=\"margin:16px 0\">Use code <strong>{System.Net.WebUtility.HtmlEncode(coupon)}</strong> at checkout"
              + (offerIncentive ? " (high-value cart incentive)." : ".")
              + "</p>";
        var stepLabel = step switch
        {
            1 => "Reminder 1 of 3",
            2 => "Reminder 2 of 3",
            _ => "Final reminder",
        };
        return $@"
<div style=""font-family:system-ui,sans-serif;max-width:560px;margin:0 auto;padding:24px"">
  <p style=""color:#64748b;font-size:12px;text-transform:uppercase;letter-spacing:0.04em"">{stepLabel}</p>
  <p>{System.Net.WebUtility.HtmlEncode(intro)}</p>
  <p>Cart total: <strong>{System.Net.WebUtility.HtmlEncode(currency)} {total:0.00}</strong></p>
  {couponBlock}
  <p><a href=""{recoverUrl}"" style=""display:inline-block;padding:12px 20px;background:#1A4334;color:#fff;text-decoration:none;border-radius:8px"">Return to cart</a></p>
</div>";
    }

    private static string BuildSmsBody(int step, string recoverUrl, string? coupon, bool whatsappTone)
    {
        var prefix = whatsappTone ? "WhatsApp cart alert: " : "Cart reminder: ";
        var stepBit = step switch
        {
            1 => "You left items in your cart. ",
            2 => "Still saved for you. ",
            _ => "Last chance to finish checkout. ",
        };
        var couponBit = string.IsNullOrWhiteSpace(coupon) ? "" : $"Code {coupon}. ";
        return $"{prefix}{stepBit}{couponBit}Return: {recoverUrl}";
    }

    private static string StripHtml(string html)
    {
        var sb = new StringBuilder(html.Length);
        var inside = false;
        foreach (var ch in html)
        {
            if (ch == '<') { inside = true; continue; }
            if (ch == '>') { inside = false; continue; }
            if (!inside) sb.Append(ch);
        }
        return sb.ToString();
    }

    private sealed class DueCartRow
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
        public string Email { get; set; } = "";
        public string Token { get; set; } = "";
        public decimal CartTotal { get; set; }
        public string Currency { get; set; } = "INR";
        public string ItemsJson { get; set; } = "[]";
        public int ReminderStep { get; set; }
        public string? Phone { get; set; }
        public bool SmsConsent { get; set; }
        public bool WhatsAppConsent { get; set; }
        public string Subject { get; set; } = "";
        public string Intro { get; set; } = "";
        public string? CouponCode { get; set; }
        public int DelayMinutes { get; set; }
        public int Step2DelayMinutes { get; set; }
        public int Step3DelayMinutes { get; set; }
        public decimal IncentiveMinCartTotal { get; set; }
    }
}
