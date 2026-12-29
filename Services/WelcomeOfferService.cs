using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;

namespace ECommerce.Services;

public interface IWelcomeOfferService
{
    Task<string?> TrySendFirstOrderWelcomeAsync(Guid tenantId, string email, string? name = null);
}

/// <summary>One-time WELCOME10 coupon email after first email capture or account create.</summary>
public class WelcomeOfferService : IWelcomeOfferService
{
    public const string DefaultCode = "WELCOME10";
    private readonly IDbConnection _db;
    private readonly IEmailService _email;
    private readonly ILogger<WelcomeOfferService> _logger;

    public WelcomeOfferService(IDbConnection db, IEmailService email, ILogger<WelcomeOfferService> logger)
    {
        _db = db;
        _email = email;
        _logger = logger;
    }

    public async Task<string?> TrySendFirstOrderWelcomeAsync(Guid tenantId, string email, string? name = null)
    {
        var trimmed = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(trimmed) || !trimmed.Contains('@')) return null;

        await EnsureWelcomeCouponAsync(tenantId);

        try
        {
            var inserted = await _db.ExecuteAsync(@"
                INSERT INTO welcome_offers_sent (tenant_id, email, coupon_code, sent_at)
                VALUES (@TenantId, @Email, @Code, CURRENT_TIMESTAMP)
                ON CONFLICT (tenant_id, email) DO NOTHING",
                new { TenantId = tenantId, Email = trimmed, Code = DefaultCode });
            if (inserted == 0) return null;

            var greeting = string.IsNullOrWhiteSpace(name) ? "Welcome" : $"Hi {name.Trim()}";
            var subject = "Your first-order welcome code";
            var body =
                $"{greeting}!\n\n" +
                $"Here's 10% off your first order. Use code {DefaultCode} at checkout.\n\n" +
                "Happy shopping!";
            var html =
                $"<p>{System.Net.WebUtility.HtmlEncode(greeting)}!</p>" +
                $"<p>Here's <strong>10% off</strong> your first order.</p>" +
                $"<p>Use code <strong>{DefaultCode}</strong> at checkout.</p>";
            await _email.SendEmailAsync(trimmed, subject, body, html);
            return DefaultCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Welcome offer failed for {Email}", trimmed);
            return null;
        }
    }

    private async Task EnsureWelcomeCouponAsync(Guid tenantId)
    {
        var exists = await _db.ExecuteScalarAsync<bool>(@"
            SELECT EXISTS (SELECT 1 FROM coupons WHERE UPPER(code) = @Code)",
            new { Code = DefaultCode });
        if (exists) return;

        try
        {
            await _db.ExecuteAsync(@"
                INSERT INTO coupons
                    (id, code, discount_type, discount_value, expiry_date, usage_limit, usage_count,
                     is_active, min_purchase_amount, max_discount_amount, tenant_id, created_at)
                VALUES
                    (@Id, @Code, 'Percentage', 10, NULL, NULL, 0, TRUE, 0, 25, @TenantId, CURRENT_TIMESTAMP)",
                new { Id = Guid.NewGuid(), Code = DefaultCode, TenantId = tenantId });
        }
        catch
        {
            // Concurrent create — ignore
        }
    }
}
