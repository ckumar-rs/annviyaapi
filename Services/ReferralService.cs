using System.Data;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ECommerce.Services;

public record ReferralMeResponse(string Code, string ShareUrl, int RewardsCount);

public interface IReferralService
{
    Task<ReferralMeResponse> GetOrCreateCodeAsync(Guid tenantId, Guid userId);
    Task<(bool Success, string? Error)> AttachReferrerAsync(Guid tenantId, Guid newUserId, string? referralCode);
    Task TryRewardReferrerOnFirstOrderAsync(Guid tenantId, Guid buyerUserId, Guid orderId);
}

public class ReferralService : IReferralService
{
    private readonly IDbConnection _db;
    private readonly IEmailService _email;
    private readonly IConfiguration _config;
    private readonly ILogger<ReferralService> _logger;
    private readonly IStoreSettingsService _storeSettings;

    public ReferralService(
        IDbConnection db,
        IEmailService email,
        IConfiguration config,
        ILogger<ReferralService> logger,
        IStoreSettingsService storeSettings)
    {
        _db = db;
        _email = email;
        _config = config;
        _logger = logger;
        _storeSettings = storeSettings;
    }

    public async Task<ReferralMeResponse> GetOrCreateCodeAsync(Guid tenantId, Guid userId)
    {
        var code = await _db.QuerySingleOrDefaultAsync<string?>(
            "SELECT referral_code FROM users WHERE id = @Id", new { Id = userId });
        if (string.IsNullOrWhiteSpace(code))
        {
            code = await AllocateCodeAsync(userId);
        }

        var rewards = await _db.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*) FROM referral_rewards
            WHERE tenant_id = @TenantId AND referrer_user_id = @UserId",
            new { TenantId = tenantId, UserId = userId });

        var frontend = (_config["FrontendUrl"] ?? "http://localhost:3000").TrimEnd('/');
        return new ReferralMeResponse(code!, $"{frontend}/r/{code}", rewards);
    }

    public async Task<(bool Success, string? Error)> AttachReferrerAsync(
        Guid tenantId, Guid newUserId, string? referralCode)
    {
        var code = (referralCode ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length < 4) return (true, null);

        var referrerId = await _db.QuerySingleOrDefaultAsync<Guid?>(@"
            SELECT id FROM users
            WHERE lower(referral_code) = lower(@Code) AND id <> @NewUserId",
            new { Code = code, NewUserId = newUserId });
        if (referrerId == null) return (false, "Invalid referral code.");

        await _db.ExecuteAsync(@"
            UPDATE users SET referred_by_user_id = @ReferrerId
            WHERE id = @NewUserId AND referred_by_user_id IS NULL",
            new { ReferrerId = referrerId.Value, NewUserId = newUserId });
        return (true, null);
    }

    public async Task TryRewardReferrerOnFirstOrderAsync(Guid tenantId, Guid buyerUserId, Guid orderId)
    {
        try
        {
            var referrerId = await _db.QuerySingleOrDefaultAsync<Guid?>(
                "SELECT referred_by_user_id FROM users WHERE id = @Id", new { Id = buyerUserId });
            if (referrerId == null) return;

            var priorOrders = await _db.ExecuteScalarAsync<int>(@"
                SELECT COUNT(*) FROM orders
                WHERE user_id = @UserId AND tenant_id = @TenantId AND id <> @OrderId
                  AND status NOT IN ('Cancelled', 'Pending')",
                new { UserId = buyerUserId, TenantId = tenantId, OrderId = orderId });
            if (priorOrders > 0) return;

            var already = await _db.ExecuteScalarAsync<bool>(@"
                SELECT EXISTS (
                    SELECT 1 FROM referral_rewards
                    WHERE tenant_id = @TenantId AND referred_user_id = @BuyerId
                )",
                new { TenantId = tenantId, BuyerId = buyerUserId });
            if (already) return;

            var creditCode = $"REF{RandomNumberGenerator.GetInt32(100000, 999999)}";
            await _db.ExecuteAsync(@"
                INSERT INTO coupons
                    (id, code, discount_type, discount_value, expiry_date, usage_limit, usage_count,
                     is_active, min_purchase_amount, max_discount_amount, tenant_id, created_at)
                VALUES
                    (@Id, @Code, 'FixedAmount', 10, CURRENT_TIMESTAMP + INTERVAL '90 days', 1, 0,
                     TRUE, 25, NULL, @TenantId, CURRENT_TIMESTAMP)",
                new { Id = Guid.NewGuid(), Code = creditCode, TenantId = tenantId });

            await _db.ExecuteAsync(@"
                INSERT INTO referral_rewards
                    (id, tenant_id, referrer_user_id, referred_user_id, order_id, credit_coupon_code, created_at)
                VALUES
                    (@Id, @TenantId, @ReferrerId, @BuyerId, @OrderId, @Code, CURRENT_TIMESTAMP)",
                new
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    ReferrerId = referrerId.Value,
                    BuyerId = buyerUserId,
                    OrderId = orderId,
                    Code = creditCode,
                });

            var referrer = await _db.QuerySingleOrDefaultAsync<(string Email, string Name)>(@"
                SELECT email AS Email, name AS Name FROM users WHERE id = @Id",
                new { Id = referrerId.Value });
            if (string.IsNullOrWhiteSpace(referrer.Email)) return;

            var currencyCfg = await _storeSettings.GetCurrencySettingsAsync();
            var region = ECommerce.Utils.StoreCurrencyFx.NormalizeRegion(currencyCfg.DefaultRegion);
            var credit = ECommerce.Utils.StoreCurrencyFx.Format(10m, region);
            var minCart = ECommerce.Utils.StoreCurrencyFx.Format(25m, region);
            await _email.SendEmailAsync(
                referrer.Email,
                "You earned a referral credit",
                $"Thanks for sharing! Use code {creditCode} for {credit} off (min {minCart}).",
                $"<p>Thanks for sharing!</p><p>Use code <strong>{creditCode}</strong> for <strong>{credit} off</strong> (min {minCart}).</p>");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Referral reward failed for buyer {BuyerId}", buyerUserId);
        }
    }

    private async Task<string> AllocateCodeAsync(Guid userId)
    {
        for (var i = 0; i < 8; i++)
        {
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToUpperInvariant();
            var n = await _db.ExecuteAsync(@"
                UPDATE users SET referral_code = @Code
                WHERE id = @Id AND (referral_code IS NULL OR referral_code = '')",
                new { Id = userId, Code = code });
            if (n > 0) return code;
            var existing = await _db.QuerySingleOrDefaultAsync<string?>(
                "SELECT referral_code FROM users WHERE id = @Id", new { Id = userId });
            if (!string.IsNullOrWhiteSpace(existing)) return existing;
        }
        throw new InvalidOperationException("Could not allocate referral code.");
    }
}
