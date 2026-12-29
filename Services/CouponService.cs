using ECommerce.Data;
using ECommerce.Utils;
using System.Data;
using Dapper;

namespace ECommerce.Services;

public class CouponService : ICouponService
{
    private readonly IDbConnection _connection;
    private readonly ITenantContext _tenantContext;
    private readonly IStoreSettingsService _storeSettings;

    private Guid TenantId => TenantScope.TenantId(_tenantContext);

    public CouponService(IDbConnection connection, ITenantContext tenantContext, IStoreSettingsService storeSettings)
    {
        _connection = connection;
        _tenantContext = tenantContext;
        _storeSettings = storeSettings;
    }

    public async Task<decimal> ApplyCouponAsync(string code, decimal total)
    {
        var coupon = await _connection.QueryFirstOrDefaultAsync<Models.Coupon>(
            @"SELECT 
                id AS Id,
                code AS Code,
                discount_type AS DiscountType,
                discount_value AS DiscountValue,
                expiry_date AS ExpiryDate,
                starts_at AS StartsAt,
                usage_limit AS UsageLimit,
                usage_count AS UsageCount,
                is_active AS IsActive,
                min_purchase_amount AS MinPurchaseAmount,
                max_discount_amount AS MaxDiscountAmount,
                created_at AS CreatedAt
              FROM coupons WHERE code = @Code AND is_active = TRUE AND tenant_id = @TenantId",
            new { Code = code.ToUpper(), TenantId });

        if (coupon == null)
        {
            throw new CouponNotFoundException();
        }

        if (coupon.StartsAt.HasValue && coupon.StartsAt.Value > DateTime.UtcNow)
        {
            throw new CouponExpiredException();
        }

        if (coupon.ExpiryDate.HasValue && coupon.ExpiryDate.Value < DateTime.UtcNow)
        {
            throw new CouponExpiredException();
        }

        if (coupon.UsageLimit.HasValue && coupon.UsageCount >= coupon.UsageLimit.Value)
        {
            throw new CouponUsageLimitException();
        }

        if (total < coupon.MinPurchaseAmount)
        {
            var currencyCfg = await _storeSettings.GetCurrencySettingsAsync();
            throw new MinPurchaseAmountException(
                coupon.MinPurchaseAmount,
                StoreCurrencyFx.Format(coupon.MinPurchaseAmount, currencyCfg.DefaultRegion));
        }

        decimal discount = 0;
        if (coupon.DiscountType == Models.DiscountType.Percentage)
        {
            discount = total * (coupon.DiscountValue / 100);
            
            // Apply max discount limit if set
            if (coupon.MaxDiscountAmount.HasValue && discount > coupon.MaxDiscountAmount.Value)
            {
                discount = coupon.MaxDiscountAmount.Value;
            }
        }
        else
        {
            discount = coupon.DiscountValue;
        }

        return Math.Max(0, total - discount);
    }

    public async Task<bool> ValidateCouponAsync(string code)
    {
        var coupon = await _connection.QueryFirstOrDefaultAsync<Models.Coupon>(
            @"SELECT 
                id AS Id,
                code AS Code,
                discount_type AS DiscountType,
                discount_value AS DiscountValue,
                expiry_date AS ExpiryDate,
                starts_at AS StartsAt,
                usage_limit AS UsageLimit,
                usage_count AS UsageCount,
                is_active AS IsActive,
                min_purchase_amount AS MinPurchaseAmount,
                max_discount_amount AS MaxDiscountAmount,
                created_at AS CreatedAt
              FROM coupons WHERE code = @Code AND is_active = TRUE AND tenant_id = @TenantId",
            new { Code = code.ToUpper(), TenantId });

        if (coupon == null)
        {
            return false;
        }

        if (coupon.StartsAt.HasValue && coupon.StartsAt.Value > DateTime.UtcNow)
        {
            return false;
        }

        if (coupon.ExpiryDate.HasValue && coupon.ExpiryDate.Value < DateTime.UtcNow)
        {
            return false;
        }

        if (coupon.UsageLimit.HasValue && coupon.UsageCount >= coupon.UsageLimit.Value)
        {
            return false;
        }

        return true;
    }
}