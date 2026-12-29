using System.Data;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Services.PaymentGateway;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ECommerce.Services;

public interface IPlatformBillingService
{
    Task<IReadOnlyList<PlatformPlanResponse>> ListPlansAsync(bool activeOnly = false);
    Task<(bool Success, PlatformPlanResponse? Plan, string? Error)> UpsertPlanAsync(UpsertPlatformPlanRequest request, Guid actorUserId);
    Task<IReadOnlyList<PlatformAddOnResponse>> ListAddOnsAsync(bool activeOnly = false);
    Task<(bool Success, PlatformAddOnResponse? AddOn, string? Error)> UpsertAddOnAsync(UpsertPlatformAddOnRequest request, Guid actorUserId);
    Task<IReadOnlyList<PlatformFeeConfigResponse>> ListFeeConfigsAsync();
    Task<(bool Success, PlatformFeeConfigResponse? Fee, string? Error)> UpsertFeeConfigAsync(UpsertPlatformFeeConfigRequest request, Guid actorUserId);
    Task<(bool Success, string? Error)> DeleteFeeConfigAsync(Guid feeId, Guid actorUserId);
    Task<IReadOnlyList<ConciergePackageResponse>> ListConciergeAsync(bool activeOnly = false);
    Task<(bool Success, ConciergePackageResponse? Package, string? Error)> UpsertConciergeAsync(UpsertConciergePackageRequest request, Guid actorUserId);
    Task<IReadOnlyList<PaymentGatewayProviderResponse>> ListProvidersAsync();
    Task<IReadOnlyList<PaymentGatewayConfigResponse>> ListGatewayConfigsAsync(string? scope = null, Guid? tenantId = null);
    Task<(bool Success, PaymentGatewayConfigResponse? Config, string? Error)> UpsertGatewayConfigAsync(UpsertPaymentGatewayConfigRequest request, Guid actorUserId);
    Task<(bool Success, string? Error)> DeleteGatewayConfigAsync(Guid configId, Guid actorUserId);
    Task<TenantSubscriptionResponse?> GetSubscriptionAsync(Guid tenantId);
    Task<(bool Success, string? Error)> AssignPlanAsync(Guid tenantId, AssignTenantPlanRequest request, Guid actorUserId);
    Task EnsureFreeSubscriptionAsync(Guid tenantId);
    Task<TenantBillingSummaryResponse> GetTenantBillingSummaryAsync(Guid tenantId);
    Task<(bool Success, BillingCheckoutResponse? Checkout, string? Error)> StartCheckoutAsync(Guid tenantId, BillingCheckoutRequest request, string? customerEmail);
    Task<(bool Success, BillingCheckoutResponse? Checkout, string? Error)> PayInvoiceAsync(Guid tenantId, Guid invoiceId, string? customerEmail, string? returnPath);
    Task<(bool Success, string? Error)> MarkInvoicePaidAsync(Guid invoiceId, string? providerPaymentId, Guid? actorUserId);
    Task<(bool Success, string? Error)> ApplyWebhookPaymentAsync(string providerId, GatewayWebhookResult result);
    Task AttachFreePlanInOnboardingAsync(Guid tenantId);
    Task<(bool Success, string? Error)> DeletePlanAsync(string planId, Guid actorUserId);
    Task<(bool Success, string? Error)> DeleteAddOnAsync(string addOnId, Guid actorUserId);
    Task<IReadOnlyList<PlatformInvoiceResponse>> ListInvoicesAsync(string? status = null, Guid? tenantId = null, int take = 100);
    Task<(bool Success, string? Error)> CancelInvoiceAsync(Guid invoiceId, Guid actorUserId);
    Task<(bool Success, string? Error)> RefundInvoiceAsync(Guid invoiceId, Guid actorUserId);
    Task<(bool Success, PlatformInvoiceResponse? Invoice, string? Html, string? Error)> GetInvoiceDetailAsync(Guid invoiceId);
    Task<IReadOnlyList<PlatformFeatureCatalogItem>> GetFeatureCatalogAsync(bool activeOnly = true);
    Task<(bool Success, PlatformFeatureCatalogItem? Item, string? Error)> UpsertFeatureCatalogAsync(
        UpsertPlatformFeatureCatalogRequest request, Guid actorUserId);
    Task<(bool Success, string? Error)> DeleteFeatureCatalogAsync(string featureKey, Guid actorUserId);
    Task<IReadOnlyList<PlatformUsageRow>> ListUsageAsync();
    Task<IReadOnlyList<PlatformCollectionsRow>> ListCollectionsAsync(int take = 100);
    Task<int> ProcessRenewalsAsync(CancellationToken cancellationToken = default);
    Task<int> ProcessGraceSuspensionsAsync(CancellationToken cancellationToken = default);
    Task AccruePlatformFeeAsync(Guid tenantId, Guid orderId, decimal gmvAmount, string? currency = null);
    Task<int> CreateFeeInvoicesFromLedgerAsync(CancellationToken cancellationToken = default);
    Task<(bool Success, string? Error)> SendInvoicePaymentReminderAsync(Guid invoiceId, Guid actorUserId);
}

public class PlatformBillingService : IPlatformBillingService
{
    private readonly IDbConnection _db;
    private readonly IAuditLogService _audit;
    private readonly IPaymentGatewayFactory _gatewayFactory;
    private readonly IConfiguration _configuration;
    private readonly IPlatformSettingsService _settings;
    private readonly IEmailService _email;
    private readonly ILogger<PlatformBillingService> _logger;

    public PlatformBillingService(
        IDbConnection db,
        IAuditLogService audit,
        IPaymentGatewayFactory gatewayFactory,
        IConfiguration configuration,
        IPlatformSettingsService settings,
        IEmailService email,
        ILogger<PlatformBillingService> logger)
    {
        _db = db;
        _audit = audit;
        _gatewayFactory = gatewayFactory;
        _configuration = configuration;
        _settings = settings;
        _email = email;
        _logger = logger;
    }

    public async Task AttachFreePlanInOnboardingAsync(Guid tenantId) =>
        await EnsureFreeSubscriptionAsync(tenantId);

    public async Task EnsureFreeSubscriptionAsync(Guid tenantId)
    {
        // New tenants default to Starter (PendingPlan) until they pay/activate.
        await _db.ExecuteAsync(@"
            INSERT INTO tenant_subscriptions (tenant_id, plan_id, status, billing_interval, current_period_start, current_period_end, created_at)
            VALUES (@TenantId, 'starter', 'PendingPlan', 'monthly', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP + INTERVAL '30 days', CURRENT_TIMESTAMP)
            ON CONFLICT (tenant_id) DO NOTHING",
            new { TenantId = tenantId });
    }

    public async Task MarkOnboardingPlanSelectedAsync(Guid tenantId)
    {
        await _db.ExecuteAsync(@"
            INSERT INTO onboarding_progress (tenant_id, step, updated_at)
            VALUES (@TenantId, 'PlanSelected', CURRENT_TIMESTAMP)
            ON CONFLICT (tenant_id) DO UPDATE SET
                step = CASE
                    WHEN onboarding_progress.step IN ('Published', 'ReadyToPublish', 'BrandingConfigured', 'BusinessCompleted', 'PlanSelected')
                        THEN onboarding_progress.step
                    ELSE 'PlanSelected'
                END,
                updated_at = CURRENT_TIMESTAMP",
            new { TenantId = tenantId });
    }

    public async Task<IReadOnlyList<PlatformPlanResponse>> ListPlansAsync(bool activeOnly = false)
    {
        var plans = (await _db.QueryAsync<PlatformPlanResponse>(@"
            SELECT id AS Id, name AS Name, description AS Description,
                   monthly_price AS MonthlyPrice, yearly_price AS YearlyPrice,
                   currency AS Currency, sort_order AS SortOrder, is_active AS IsActive
            FROM platform_plans
            WHERE (@ActiveOnly = FALSE OR is_active = TRUE)
            ORDER BY sort_order, name",
            new { ActiveOnly = activeOnly })).ToList();

        var entitlements = (await _db.QueryAsync<(string PlanId, string FeatureKey, int? LimitValue, bool IsEnabled)>(@"
            SELECT plan_id, feature_key, limit_value, is_enabled FROM platform_plan_entitlements")).ToList();

        var catalog = await LoadFeatureCatalogMapAsync();

        foreach (var plan in plans)
        {
            plan.Entitlements = entitlements
                .Where(e => e.PlanId == plan.Id)
                .Select(e => new PlanEntitlementResponse
                {
                    FeatureKey = e.FeatureKey,
                    LimitValue = e.LimitValue,
                    IsEnabled = e.IsEnabled
                }).ToList();
            EnrichEntitlements(plan.Entitlements, catalog);
        }

        return plans;
    }

    public async Task<(bool Success, PlatformPlanResponse? Plan, string? Error)> UpsertPlanAsync(
        UpsertPlatformPlanRequest request, Guid actorUserId)
    {
        var id = request.Id?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrWhiteSpace(id) || id.Length < 2)
        {
            return (false, null, "Plan id is required.");
        }

        await _db.ExecuteAsync(@"
            INSERT INTO platform_plans (id, name, description, monthly_price, yearly_price, currency, sort_order, is_active, created_at, updated_at)
            VALUES (@Id, @Name, @Description, @MonthlyPrice, @YearlyPrice, @Currency, @SortOrder, @IsActive, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT (id) DO UPDATE SET
                name = EXCLUDED.name,
                description = EXCLUDED.description,
                monthly_price = EXCLUDED.monthly_price,
                yearly_price = EXCLUDED.yearly_price,
                currency = EXCLUDED.currency,
                sort_order = EXCLUDED.sort_order,
                is_active = EXCLUDED.is_active,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                Id = id,
                Name = request.Name.Trim(),
                request.Description,
                request.MonthlyPrice,
                request.YearlyPrice,
                Currency = string.IsNullOrWhiteSpace(request.Currency) ? "INR" : request.Currency.Trim().ToUpperInvariant(),
                request.SortOrder,
                request.IsActive
            });

        if (request.Entitlements != null)
        {
            await _db.ExecuteAsync("DELETE FROM platform_plan_entitlements WHERE plan_id = @Id", new { Id = id });
            foreach (var ent in request.Entitlements.Where(e => !string.IsNullOrWhiteSpace(e.FeatureKey)))
            {
                await _db.ExecuteAsync(@"
                    INSERT INTO platform_plan_entitlements (plan_id, feature_key, limit_value, is_enabled)
                    VALUES (@PlanId, @FeatureKey, @LimitValue, @IsEnabled)
                    ON CONFLICT (plan_id, feature_key) DO UPDATE SET
                        limit_value = EXCLUDED.limit_value,
                        is_enabled = EXCLUDED.is_enabled",
                    new
                    {
                        PlanId = id,
                        FeatureKey = ent.FeatureKey.Trim(),
                        ent.LimitValue,
                        ent.IsEnabled
                    });
            }
        }

        _audit.LogPlatformAction(actorUserId, "UpsertPlan", "Plan", id, new { request.Name, request.IsActive });
        var plan = (await ListPlansAsync()).First(p => p.Id == id);
        return (true, plan, null);
    }

    public async Task<IReadOnlyList<PlatformAddOnResponse>> ListAddOnsAsync(bool activeOnly = false) =>
        (await _db.QueryAsync<PlatformAddOnResponse>(@"
            SELECT id AS Id, name AS Name, description AS Description, monthly_price AS MonthlyPrice,
                   currency AS Currency, feature_key AS FeatureKey, is_active AS IsActive
            FROM platform_add_ons
            WHERE (@ActiveOnly = FALSE OR is_active = TRUE)
            ORDER BY name",
            new { ActiveOnly = activeOnly })).ToList();

    public async Task<(bool Success, PlatformAddOnResponse? AddOn, string? Error)> UpsertAddOnAsync(
        UpsertPlatformAddOnRequest request, Guid actorUserId)
    {
        var id = request.Id?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrWhiteSpace(id)) return (false, null, "Add-on id is required.");

        await _db.ExecuteAsync(@"
            INSERT INTO platform_add_ons (id, name, description, monthly_price, currency, feature_key, is_active, created_at, updated_at)
            VALUES (@Id, @Name, @Description, @MonthlyPrice, @Currency, @FeatureKey, @IsActive, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT (id) DO UPDATE SET
                name = EXCLUDED.name,
                description = EXCLUDED.description,
                monthly_price = EXCLUDED.monthly_price,
                currency = EXCLUDED.currency,
                feature_key = EXCLUDED.feature_key,
                is_active = EXCLUDED.is_active,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                Id = id,
                Name = request.Name.Trim(),
                request.Description,
                request.MonthlyPrice,
                Currency = string.IsNullOrWhiteSpace(request.Currency) ? "INR" : request.Currency.Trim().ToUpperInvariant(),
                FeatureKey = string.IsNullOrWhiteSpace(request.FeatureKey) ? null : request.FeatureKey.Trim(),
                request.IsActive
            });

        _audit.LogPlatformAction(actorUserId, "UpsertAddOn", "AddOn", id);
        var addOn = (await ListAddOnsAsync()).First(a => a.Id == id);
        return (true, addOn, null);
    }

    public async Task<IReadOnlyList<PlatformFeeConfigResponse>> ListFeeConfigsAsync() =>
        (await _db.QueryAsync<PlatformFeeConfigResponse>(@"
            SELECT id AS Id, plan_id AS PlanId, fee_type AS FeeType, percent AS Percent,
                   flat_amount AS FlatAmount, currency AS Currency, is_active AS IsActive
            FROM platform_fee_configs
            ORDER BY plan_id NULLS FIRST")).ToList();

    public async Task<(bool Success, PlatformFeeConfigResponse? Fee, string? Error)> UpsertFeeConfigAsync(
        UpsertPlatformFeeConfigRequest request, Guid actorUserId)
    {
        var id = request.Id ?? Guid.NewGuid();
        await _db.ExecuteAsync(@"
            INSERT INTO platform_fee_configs (id, plan_id, fee_type, percent, flat_amount, currency, is_active, created_at, updated_at)
            VALUES (@Id, @PlanId, @FeeType, @Percent, @FlatAmount, @Currency, @IsActive, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT (id) DO UPDATE SET
                plan_id = EXCLUDED.plan_id,
                fee_type = EXCLUDED.fee_type,
                percent = EXCLUDED.percent,
                flat_amount = EXCLUDED.flat_amount,
                currency = EXCLUDED.currency,
                is_active = EXCLUDED.is_active,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                Id = id,
                PlanId = string.IsNullOrWhiteSpace(request.PlanId) ? null : request.PlanId.Trim().ToLowerInvariant(),
                FeeType = request.FeeType.Trim(),
                request.Percent,
                request.FlatAmount,
                Currency = string.IsNullOrWhiteSpace(request.Currency) ? "INR" : request.Currency.Trim().ToUpperInvariant(),
                request.IsActive
            });

        _audit.LogPlatformAction(actorUserId, "UpsertFeeConfig", "FeeConfig", id.ToString());
        var fee = (await ListFeeConfigsAsync()).First(f => f.Id == id);
        return (true, fee, null);
    }

    public async Task<(bool Success, string? Error)> DeleteFeeConfigAsync(Guid feeId, Guid actorUserId)
    {
        var n = await _db.ExecuteAsync("DELETE FROM platform_fee_configs WHERE id = @Id", new { Id = feeId });
        if (n == 0) return (false, "Fee config not found.");
        _audit.LogPlatformAction(actorUserId, "DeleteFeeConfig", "FeeConfig", feeId.ToString());
        return (true, null);
    }

    public async Task<IReadOnlyList<ConciergePackageResponse>> ListConciergeAsync(bool activeOnly = false) =>
        (await _db.QueryAsync<ConciergePackageResponse>(@"
            SELECT id AS Id, name AS Name, description AS Description, price AS Price,
                   currency AS Currency, is_active AS IsActive
            FROM platform_concierge_packages
            WHERE (@ActiveOnly = FALSE OR is_active = TRUE)
            ORDER BY price",
            new { ActiveOnly = activeOnly })).ToList();

    public async Task<(bool Success, ConciergePackageResponse? Package, string? Error)> UpsertConciergeAsync(
        UpsertConciergePackageRequest request, Guid actorUserId)
    {
        var id = request.Id?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrWhiteSpace(id)) return (false, null, "Package id is required.");

        await _db.ExecuteAsync(@"
            INSERT INTO platform_concierge_packages (id, name, description, price, currency, is_active, created_at, updated_at)
            VALUES (@Id, @Name, @Description, @Price, @Currency, @IsActive, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT (id) DO UPDATE SET
                name = EXCLUDED.name,
                description = EXCLUDED.description,
                price = EXCLUDED.price,
                currency = EXCLUDED.currency,
                is_active = EXCLUDED.is_active,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                Id = id,
                Name = request.Name.Trim(),
                request.Description,
                request.Price,
                Currency = string.IsNullOrWhiteSpace(request.Currency) ? "INR" : request.Currency.Trim().ToUpperInvariant(),
                request.IsActive
            });

        _audit.LogPlatformAction(actorUserId, "UpsertConcierge", "Concierge", id);
        var pkg = (await ListConciergeAsync()).First(p => p.Id == id);
        return (true, pkg, null);
    }

    public async Task<IReadOnlyList<PaymentGatewayProviderResponse>> ListProvidersAsync() =>
        (await _db.QueryAsync<PaymentGatewayProviderResponse>(@"
            SELECT id AS Id, name AS Name, is_active AS IsActive, sort_order AS SortOrder
            FROM payment_gateway_providers
            WHERE is_active = TRUE
            ORDER BY sort_order")).ToList();

    public async Task<IReadOnlyList<PaymentGatewayConfigResponse>> ListGatewayConfigsAsync(
        string? scope = null, Guid? tenantId = null) =>
        (await _db.QueryAsync<PaymentGatewayConfigResponse>(@"
            SELECT id AS Id, scope AS Scope, tenant_id AS TenantId, provider_id AS ProviderId,
                   publishable_key AS PublishableKey,
                   (credentials_json IS NOT NULL AND credentials_json <> '{}' AND credentials_json <> '') AS HasSecret,
                   is_active AS IsActive, is_default AS IsDefault, created_at AS CreatedAt
            FROM payment_gateway_configs
            WHERE (@Scope IS NULL OR scope = @Scope)
              AND (@TenantId IS NULL OR tenant_id = @TenantId OR (scope = 'platform' AND @TenantId IS NULL))
            ORDER BY scope, is_default DESC, created_at DESC",
            new { Scope = scope, TenantId = tenantId })).ToList();

    public async Task<(bool Success, PaymentGatewayConfigResponse? Config, string? Error)> UpsertGatewayConfigAsync(
        UpsertPaymentGatewayConfigRequest request, Guid actorUserId)
    {
        var scope = request.Scope?.Trim().ToLowerInvariant() ?? "platform";
        if (scope is not ("platform" or "tenant"))
        {
            return (false, null, "Scope must be platform or tenant.");
        }

        var providerId = request.ProviderId?.Trim().ToLowerInvariant() ?? "";
        var providerExists = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM payment_gateway_providers WHERE id = @Id AND is_active = TRUE",
            new { Id = providerId });
        if (providerExists == 0)
        {
            return (false, null, "Unknown payment provider.");
        }

        if (scope == "tenant" && !request.TenantId.HasValue)
        {
            return (false, null, "TenantId is required for tenant scope.");
        }

        if (scope == "platform")
        {
            request.TenantId = null;
        }

        Guid id;
        string? existingJson = null;
        if (request.Id.HasValue)
        {
            id = request.Id.Value;
            existingJson = await _db.ExecuteScalarAsync<string?>(
                "SELECT credentials_json FROM payment_gateway_configs WHERE id = @Id", new { Id = id });
        }
        else
        {
            var existingId = scope == "platform"
                ? await _db.ExecuteScalarAsync<Guid?>(
                    "SELECT id FROM payment_gateway_configs WHERE scope = 'platform' AND provider_id = @ProviderId LIMIT 1",
                    new { ProviderId = providerId })
                : await _db.ExecuteScalarAsync<Guid?>(
                    "SELECT id FROM payment_gateway_configs WHERE scope = 'tenant' AND tenant_id = @TenantId AND provider_id = @ProviderId LIMIT 1",
                    new { request.TenantId, ProviderId = providerId });

            if (existingId.HasValue)
            {
                id = existingId.Value;
                existingJson = await _db.ExecuteScalarAsync<string?>(
                    "SELECT credentials_json FROM payment_gateway_configs WHERE id = @Id", new { Id = id });
            }
            else
            {
                id = Guid.NewGuid();
            }
        }

        string credentialsJson;
        if (!string.IsNullOrWhiteSpace(request.SecretKey) || !string.IsNullOrWhiteSpace(request.WebhookSecret) || !string.IsNullOrWhiteSpace(request.KeyId))
        {
            var existing = PaymentGatewayCredentialParser.FromConfig(id, providerId, request.PublishableKey, existingJson);
            credentialsJson = PaymentGatewayCredentialParser.ToCredentialsJson(
                request.SecretKey ?? existing.SecretKey,
                request.WebhookSecret ?? existing.WebhookSecret,
                request.KeyId ?? existing.KeyId);
        }
        else if (!string.IsNullOrWhiteSpace(existingJson))
        {
            credentialsJson = existingJson;
        }
        else
        {
            credentialsJson = "{}";
        }

        if (request.IsDefault)
        {
            if (scope == "platform")
            {
                await _db.ExecuteAsync(
                    "UPDATE payment_gateway_configs SET is_default = FALSE WHERE scope = 'platform'");
            }
            else
            {
                await _db.ExecuteAsync(
                    "UPDATE payment_gateway_configs SET is_default = FALSE WHERE scope = 'tenant' AND tenant_id = @TenantId",
                    new { request.TenantId });
            }
        }

        await _db.ExecuteAsync(@"
            INSERT INTO payment_gateway_configs
                (id, scope, tenant_id, provider_id, credentials_json, publishable_key, is_active, is_default, created_at, updated_at)
            VALUES
                (@Id, @Scope, @TenantId, @ProviderId, @CredentialsJson, @PublishableKey, @IsActive, @IsDefault, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT (id) DO UPDATE SET
                scope = EXCLUDED.scope,
                tenant_id = EXCLUDED.tenant_id,
                provider_id = EXCLUDED.provider_id,
                credentials_json = EXCLUDED.credentials_json,
                publishable_key = EXCLUDED.publishable_key,
                is_active = EXCLUDED.is_active,
                is_default = EXCLUDED.is_default,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                Id = id,
                Scope = scope,
                request.TenantId,
                ProviderId = providerId,
                CredentialsJson = credentialsJson,
                request.PublishableKey,
                request.IsActive,
                request.IsDefault
            });

        _audit.LogPlatformAction(actorUserId, "UpsertGatewayConfig", "PaymentGateway", id.ToString(),
            new { providerId, scope, request.IsDefault });

        var config = (await ListGatewayConfigsAsync()).First(c => c.Id == id);
        return (true, config, null);
    }

    public async Task<(bool Success, string? Error)> DeleteGatewayConfigAsync(Guid configId, Guid actorUserId)
    {
        var n = await _db.ExecuteAsync("DELETE FROM payment_gateway_configs WHERE id = @Id", new { Id = configId });
        if (n == 0) return (false, "Gateway config not found.");
        _audit.LogPlatformAction(actorUserId, "DeleteGatewayConfig", "PaymentGateway", configId.ToString());
        return (true, null);
    }

    public async Task<TenantSubscriptionResponse?> GetSubscriptionAsync(Guid tenantId)
    {
        var sub = await _db.QuerySingleOrDefaultAsync<TenantSubscriptionResponse>(@"
            SELECT s.id AS Id, s.tenant_id AS TenantId, s.plan_id AS PlanId, p.name AS PlanName,
                   s.status AS Status, s.billing_interval AS BillingInterval,
                   s.current_period_start AS CurrentPeriodStart, s.current_period_end AS CurrentPeriodEnd,
                   s.payment_provider AS PaymentProvider
            FROM tenant_subscriptions s
            JOIN platform_plans p ON p.id = s.plan_id
            WHERE s.tenant_id = @TenantId",
            new { TenantId = tenantId });

        if (sub == null) return null;

        sub.Entitlements = (await _db.QueryAsync<PlanEntitlementResponse>(@"
            SELECT feature_key AS FeatureKey, limit_value AS LimitValue, is_enabled AS IsEnabled
            FROM platform_plan_entitlements WHERE plan_id = @PlanId",
            new { sub.PlanId })).ToList();

        var catalog = await LoadFeatureCatalogMapAsync();
        EnrichEntitlements(sub.Entitlements, catalog);
        await AttachEntitlementUsageAsync(tenantId, sub.Entitlements);

        sub.ActiveAddOns = (await _db.QueryAsync<PlatformAddOnResponse>(@"
            SELECT a.id AS Id, a.name AS Name, a.description AS Description, a.monthly_price AS MonthlyPrice,
                   a.currency AS Currency, a.feature_key AS FeatureKey, a.is_active AS IsActive
            FROM tenant_add_on_subscriptions tas
            JOIN platform_add_ons a ON a.id = tas.add_on_id
            WHERE tas.tenant_id = @TenantId AND tas.status = 'Active'",
            new { TenantId = tenantId })).ToList();

        return sub;
    }

    public async Task<(bool Success, string? Error)> AssignPlanAsync(
        Guid tenantId, AssignTenantPlanRequest request, Guid actorUserId)
    {
        var planId = request.PlanId?.Trim().ToLowerInvariant() ?? "";
        var exists = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM platform_plans WHERE id = @Id AND is_active = TRUE", new { Id = planId });
        if (exists == 0) return (false, "Plan not found.");

        var status = string.IsNullOrWhiteSpace(request.Status) ? "Active" : request.Status.Trim();
        var interval = NormalizeInterval(request.BillingInterval);
        var periodSql = PeriodEndIntervalSql(interval);

        await _db.ExecuteAsync($@"
            INSERT INTO tenant_subscriptions (tenant_id, plan_id, status, billing_interval, current_period_start, current_period_end, created_at, updated_at)
            VALUES (@TenantId, @PlanId, @Status, @Interval, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP + {periodSql}, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT (tenant_id) DO UPDATE SET
                plan_id = EXCLUDED.plan_id,
                status = EXCLUDED.status,
                billing_interval = EXCLUDED.billing_interval,
                current_period_start = CURRENT_TIMESTAMP,
                current_period_end = CURRENT_TIMESTAMP + {periodSql},
                updated_at = CURRENT_TIMESTAMP",
            new { TenantId = tenantId, PlanId = planId, Status = status, Interval = interval });

        if (string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "Trialing", StringComparison.OrdinalIgnoreCase))
        {
            await MarkOnboardingPlanSelectedAsync(tenantId);
            await ReactivateTenantIfSuspendedAsync(tenantId);
        }

        _audit.LogPlatformAction(actorUserId, "AssignPlan", "Tenant", tenantId.ToString(), new { planId, status, interval });
        return (true, null);
    }

    public async Task<TenantBillingSummaryResponse> GetTenantBillingSummaryAsync(Guid tenantId)
    {
        await EnsureFreeSubscriptionAsync(tenantId);
        var sub = await GetSubscriptionAsync(tenantId) ?? new TenantSubscriptionResponse { TenantId = tenantId, PlanId = "starter", PlanName = "Starter" };
        var resolved = await _gatewayFactory.ResolveAsync(tenantId);

        var invoices = (await _db.QueryAsync<PlatformInvoiceResponse>(@"
            SELECT id AS Id, tenant_id AS TenantId, invoice_type AS InvoiceType, reference_id AS ReferenceId,
                   amount AS Amount, currency AS Currency, status AS Status, payment_provider AS PaymentProvider,
                   provider_payment_id AS ProviderPaymentId, checkout_url AS CheckoutUrl,
                   billing_interval AS BillingInterval,
                   paid_at AS PaidAt, created_at AS CreatedAt
            FROM platform_invoices
            WHERE tenant_id = @TenantId
            ORDER BY created_at DESC
            LIMIT 50",
            new { TenantId = tenantId })).ToList();

        var payable = invoices.FirstOrDefault(i =>
            string.Equals(i.Status, "Pending", StringComparison.OrdinalIgnoreCase)
            || string.Equals(i.Status, "Open", StringComparison.OrdinalIgnoreCase)
            || string.Equals(i.Status, "Unpaid", StringComparison.OrdinalIgnoreCase));

        var feePending = await _db.ExecuteScalarAsync<decimal>(@"
            SELECT COALESCE(SUM(fee_amount), 0) FROM tenant_fee_ledger
            WHERE tenant_id = @TenantId AND status = 'Pending'",
            new { TenantId = tenantId });

        return new TenantBillingSummaryResponse
        {
            Subscription = sub,
            AvailablePlans = (await ListPlansAsync(activeOnly: true)).ToList(),
            AvailableAddOns = (await ListAddOnsAsync(activeOnly: true)).ToList(),
            ConciergePackages = (await ListConciergeAsync(activeOnly: true)).ToList(),
            Invoices = invoices,
            PayableInvoice = payable,
            FeeAccruedPending = feePending,
            ActiveProviderId = resolved?.Credentials.ProviderId,
            PublishableKey = resolved?.Credentials.PublishableKey ?? resolved?.Credentials.KeyId
        };
    }

    public async Task<(bool Success, BillingCheckoutResponse? Checkout, string? Error)> StartCheckoutAsync(
        Guid tenantId, BillingCheckoutRequest request, string? customerEmail)
    {
        var kind = request.Kind?.Trim() ?? "";
        var refId = request.ReferenceId?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(refId))
        {
            return (false, null, "Kind and ReferenceId are required.");
        }

        decimal amount;
        string currency;
        string description;
        string? billingInterval = null;

        if (string.Equals(kind, "Plan", StringComparison.OrdinalIgnoreCase))
        {
            var plan = (await ListPlansAsync(activeOnly: true)).FirstOrDefault(p => p.Id == refId.ToLowerInvariant());
            if (plan == null) return (false, null, "Plan not found.");
            billingInterval = NormalizeInterval(request.BillingInterval);
            var yearly = billingInterval == "yearly";
            amount = yearly ? plan.YearlyPrice : plan.MonthlyPrice;
            currency = plan.Currency;
            description = $"StorePilot {plan.Name} ({billingInterval})";
            if (amount <= 0)
            {
                await AssignPlanAsync(tenantId, new AssignTenantPlanRequest
                {
                    PlanId = plan.Id,
                    BillingInterval = billingInterval,
                    Status = "Active"
                }, Guid.Empty);
                await MarkOnboardingPlanSelectedAsync(tenantId);
                return (true, new BillingCheckoutResponse
                {
                    InvoiceId = Guid.Empty,
                    Provider = "none",
                    Amount = 0,
                    Currency = currency
                }, null);
            }
        }
        else if (string.Equals(kind, "AddOn", StringComparison.OrdinalIgnoreCase))
        {
            var addOn = (await ListAddOnsAsync(activeOnly: true)).FirstOrDefault(a => a.Id == refId.ToLowerInvariant());
            if (addOn == null) return (false, null, "Add-on not found.");
            amount = addOn.MonthlyPrice;
            currency = addOn.Currency;
            description = $"Add-on: {addOn.Name}";
            billingInterval = "monthly";
        }
        else if (string.Equals(kind, "Concierge", StringComparison.OrdinalIgnoreCase))
        {
            var pkg = (await ListConciergeAsync(activeOnly: true)).FirstOrDefault(c => c.Id == refId.ToLowerInvariant());
            if (pkg == null) return (false, null, "Concierge package not found.");
            amount = pkg.Price;
            currency = pkg.Currency;
            description = $"Concierge: {pkg.Name}";
        }
        else
        {
            return (false, null, "Kind must be Plan, AddOn, or Concierge.");
        }

        var resolved = await _gatewayFactory.ResolveAsync(tenantId);
        if (resolved == null)
        {
            return (false, null, "No payment gateway configured. Ask a platform admin to set Razorpay or Stripe under Gateways.");
        }

        var (gateway, credentials) = resolved.Value;
        var invoiceId = Guid.NewGuid();
        var frontend = (_configuration["FrontendUrl"] ?? "").TrimEnd('/');
        var returnPath = NormalizeReturnPath(request.ReturnPath, defaultPath: "/admin/billing");

        var checkout = await gateway.CreateOneTimePaymentAsync(
            credentials,
            new GatewayCheckoutRequest
            {
                Amount = amount,
                Currency = currency,
                Description = description,
                ReferenceId = invoiceId.ToString(),
                CustomerEmail = customerEmail,
                SuccessUrl = $"{frontend}{returnPath}?paid=1&invoice={invoiceId}",
                CancelUrl = $"{frontend}{returnPath}?cancelled=1",
                Metadata = new Dictionary<string, string>
                {
                    ["invoiceId"] = invoiceId.ToString(),
                    ["tenantId"] = tenantId.ToString(),
                    ["kind"] = kind,
                    ["referenceId"] = refId.ToLowerInvariant(),
                    ["billingInterval"] = billingInterval ?? ""
                }
            });

        await _db.ExecuteAsync(@"
            INSERT INTO platform_invoices
                (id, tenant_id, invoice_type, reference_id, amount, currency, status, payment_provider,
                 provider_payment_id, provider_order_id, checkout_url, billing_interval, created_at)
            VALUES
                (@Id, @TenantId, @InvoiceType, @ReferenceId, @Amount, @Currency, 'Pending', @Provider,
                 @ProviderPaymentId, @ProviderOrderId, @CheckoutUrl, @BillingInterval, CURRENT_TIMESTAMP)",
            new
            {
                Id = invoiceId,
                TenantId = tenantId,
                InvoiceType = kind,
                ReferenceId = refId.ToLowerInvariant(),
                Amount = amount,
                Currency = currency,
                Provider = gateway.ProviderId,
                ProviderPaymentId = checkout.ProviderPaymentId,
                ProviderOrderId = checkout.ProviderOrderId,
                checkout.CheckoutUrl,
                BillingInterval = billingInterval
            });

        if (string.Equals(kind, "Plan", StringComparison.OrdinalIgnoreCase))
        {
            await _db.ExecuteAsync(@"
                UPDATE tenant_subscriptions SET status = 'PendingPayment', updated_at = CURRENT_TIMESTAMP
                WHERE tenant_id = @TenantId",
                new { TenantId = tenantId });
        }
        else if (string.Equals(kind, "Concierge", StringComparison.OrdinalIgnoreCase))
        {
            await _db.ExecuteAsync(@"
                INSERT INTO tenant_concierge_orders (tenant_id, package_id, amount, currency, payment_status, created_at)
                VALUES (@TenantId, @PackageId, @Amount, @Currency, 'Pending', CURRENT_TIMESTAMP)",
                new { TenantId = tenantId, PackageId = refId.ToLowerInvariant(), Amount = amount, Currency = currency });
        }

        return (true, new BillingCheckoutResponse
        {
            InvoiceId = invoiceId,
            Provider = gateway.ProviderId,
            CheckoutUrl = checkout.CheckoutUrl,
            ProviderOrderId = checkout.ProviderOrderId,
            ClientSecret = checkout.ClientSecret,
            PublishableKey = checkout.PublishableKey ?? credentials.PublishableKey ?? credentials.KeyId,
            Amount = amount,
            Currency = currency
        }, null);
    }

    public async Task<(bool Success, BillingCheckoutResponse? Checkout, string? Error)> PayInvoiceAsync(
        Guid tenantId, Guid invoiceId, string? customerEmail, string? returnPath)
    {
        var invoice = await _db.QuerySingleOrDefaultAsync<PlatformInvoiceResponse>(@"
            SELECT id AS Id, tenant_id AS TenantId, invoice_type AS InvoiceType, reference_id AS ReferenceId,
                   amount AS Amount, currency AS Currency, status AS Status,
                   billing_interval AS BillingInterval
            FROM platform_invoices WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = invoiceId, TenantId = tenantId });

        if (invoice == null) return (false, null, "Invoice not found.");
        if (!IsPayableStatus(invoice.Status))
        {
            return (false, null, $"Invoice is {invoice.Status} and cannot be paid.");
        }

        if (invoice.Amount <= 0)
        {
            await MarkInvoicePaidAsync(invoiceId, null, null);
            return (true, new BillingCheckoutResponse
            {
                InvoiceId = invoiceId,
                Provider = "none",
                Amount = 0,
                Currency = invoice.Currency
            }, null);
        }

        var resolved = await _gatewayFactory.ResolveAsync(tenantId);
        if (resolved == null)
        {
            return (false, null, "No payment gateway configured.");
        }

        var (gateway, credentials) = resolved.Value;
        var frontend = (_configuration["FrontendUrl"] ?? "").TrimEnd('/');
        var path = NormalizeReturnPath(returnPath, defaultPath: "/admin/billing");
        var description = $"StorePilot {invoice.InvoiceType} ({invoice.ReferenceId})";

        var checkout = await gateway.CreateOneTimePaymentAsync(
            credentials,
            new GatewayCheckoutRequest
            {
                Amount = invoice.Amount,
                Currency = invoice.Currency,
                Description = description,
                ReferenceId = invoiceId.ToString(),
                CustomerEmail = customerEmail,
                SuccessUrl = $"{frontend}{path}?paid=1&invoice={invoiceId}",
                CancelUrl = $"{frontend}{path}?cancelled=1",
                Metadata = new Dictionary<string, string>
                {
                    ["invoiceId"] = invoiceId.ToString(),
                    ["tenantId"] = tenantId.ToString(),
                    ["kind"] = invoice.InvoiceType,
                    ["referenceId"] = invoice.ReferenceId ?? ""
                }
            });

        await _db.ExecuteAsync(@"
            UPDATE platform_invoices
            SET payment_provider = @Provider,
                provider_payment_id = @ProviderPaymentId,
                provider_order_id = @ProviderOrderId,
                checkout_url = @CheckoutUrl,
                updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id",
            new
            {
                Id = invoiceId,
                Provider = gateway.ProviderId,
                ProviderPaymentId = checkout.ProviderPaymentId,
                ProviderOrderId = checkout.ProviderOrderId,
                checkout.CheckoutUrl
            });

        return (true, new BillingCheckoutResponse
        {
            InvoiceId = invoiceId,
            Provider = gateway.ProviderId,
            CheckoutUrl = checkout.CheckoutUrl,
            ProviderOrderId = checkout.ProviderOrderId,
            ClientSecret = checkout.ClientSecret,
            PublishableKey = checkout.PublishableKey ?? credentials.PublishableKey ?? credentials.KeyId,
            Amount = invoice.Amount,
            Currency = invoice.Currency
        }, null);
    }

    public async Task<(bool Success, string? Error)> MarkInvoicePaidAsync(
        Guid invoiceId, string? providerPaymentId, Guid? actorUserId)
    {
        var invoice = await _db.QuerySingleOrDefaultAsync<PlatformInvoiceResponse>(@"
            SELECT id AS Id, tenant_id AS TenantId, invoice_type AS InvoiceType, reference_id AS ReferenceId,
                   amount AS Amount, currency AS Currency, status AS Status,
                   billing_interval AS BillingInterval
            FROM platform_invoices WHERE id = @Id",
            new { Id = invoiceId });

        if (invoice == null) return (false, "Invoice not found.");
        if (string.Equals(invoice.Status, "Paid", StringComparison.OrdinalIgnoreCase))
        {
            return (true, null);
        }

        await _db.ExecuteAsync(@"
            UPDATE platform_invoices
            SET status = 'Paid', provider_payment_id = COALESCE(@ProviderPaymentId, provider_payment_id),
                paid_at = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id",
            new { Id = invoiceId, ProviderPaymentId = providerPaymentId });

        await FulfillPaidInvoiceAsync(invoice);

        if (actorUserId.HasValue && actorUserId.Value != Guid.Empty)
        {
            _audit.LogPlatformAction(actorUserId.Value, "MarkInvoicePaid", "Invoice", invoiceId.ToString());
        }

        return (true, null);
    }

    public async Task<(bool Success, string? Error)> ApplyWebhookPaymentAsync(
        string providerId, GatewayWebhookResult result)
    {
        if (!result.Paid) return (true, null);

        Guid? invoiceId = null;
        if (Guid.TryParse(result.InvoiceId, out var parsed))
        {
            invoiceId = parsed;
        }
        else if (!string.IsNullOrWhiteSpace(result.ProviderOrderId))
        {
            invoiceId = await _db.ExecuteScalarAsync<Guid?>(
                "SELECT id FROM platform_invoices WHERE provider_order_id = @OrderId LIMIT 1",
                new { OrderId = result.ProviderOrderId });
        }

        if (!invoiceId.HasValue)
        {
            return (false, "Invoice not found for webhook.");
        }

        return await MarkInvoicePaidAsync(invoiceId.Value, result.ProviderPaymentId, null);
    }

    private async Task FulfillPaidInvoiceAsync(PlatformInvoiceResponse invoice)
    {
        if (string.Equals(invoice.InvoiceType, "Plan", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(invoice.ReferenceId))
        {
            var interval = NormalizeInterval(invoice.BillingInterval);
            if (string.IsNullOrWhiteSpace(invoice.BillingInterval))
            {
                interval = await _db.ExecuteScalarAsync<string?>(
                    "SELECT billing_interval FROM tenant_subscriptions WHERE tenant_id = @TenantId",
                    new { invoice.TenantId }) ?? "monthly";
                interval = NormalizeInterval(interval);
            }

            await AssignPlanAsync(invoice.TenantId, new AssignTenantPlanRequest
            {
                PlanId = invoice.ReferenceId,
                BillingInterval = interval,
                Status = "Active"
            }, Guid.Empty);
            await MarkOnboardingPlanSelectedAsync(invoice.TenantId);
        }
        else if (string.Equals(invoice.InvoiceType, "AddOn", StringComparison.OrdinalIgnoreCase)
                 && !string.IsNullOrWhiteSpace(invoice.ReferenceId))
        {
            await _db.ExecuteAsync(@"
                INSERT INTO tenant_add_on_subscriptions (tenant_id, add_on_id, status, created_at, updated_at)
                VALUES (@TenantId, @AddOnId, 'Active', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
                ON CONFLICT (tenant_id, add_on_id) DO UPDATE SET
                    status = 'Active', updated_at = CURRENT_TIMESTAMP",
                new { invoice.TenantId, AddOnId = invoice.ReferenceId });
        }
        else if (string.Equals(invoice.InvoiceType, "Concierge", StringComparison.OrdinalIgnoreCase)
                 && !string.IsNullOrWhiteSpace(invoice.ReferenceId))
        {
            await _db.ExecuteAsync(@"
                UPDATE tenant_concierge_orders
                SET payment_status = 'Paid', updated_at = CURRENT_TIMESTAMP
                WHERE tenant_id = @TenantId AND package_id = @PackageId AND payment_status = 'Pending'",
                new { invoice.TenantId, PackageId = invoice.ReferenceId });
        }
        else if (string.Equals(invoice.InvoiceType, "PlatformFee", StringComparison.OrdinalIgnoreCase))
        {
            await _db.ExecuteAsync(@"
                UPDATE tenant_fee_ledger
                SET status = 'Collected', updated_at = CURRENT_TIMESTAMP
                WHERE invoice_id = @InvoiceId AND status IN ('Pending', 'Invoiced')",
                new { InvoiceId = invoice.Id });
        }
    }

    public async Task<IReadOnlyList<PlatformCollectionsRow>> ListCollectionsAsync(int take = 100)
    {
        take = Math.Clamp(take, 1, 500);
        var rows = await _db.QueryAsync<PlatformCollectionsRow>(@"
            SELECT t.id AS TenantId, t.name AS TenantName, st.name AS StoreName,
                   COALESCE(s.status, '') AS SubscriptionStatus,
                   t.status AS TenantStatus,
                   i.id AS InvoiceId, i.invoice_type AS InvoiceType,
                   i.amount AS Amount, i.currency AS Currency, i.status AS InvoiceStatus,
                   i.created_at AS InvoiceCreatedAt, s.current_period_end AS CurrentPeriodEnd
            FROM platform_invoices i
            JOIN tenants t ON t.id = i.tenant_id
            LEFT JOIN tenant_subscriptions s ON s.tenant_id = t.id
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = t.id ORDER BY created_at LIMIT 1
            ) st ON TRUE
            WHERE i.status IN ('Pending', 'Open', 'Unpaid')
            ORDER BY i.created_at ASC
            LIMIT @Take",
            new { Take = take });
        return rows.ToList();
    }

    public async Task<int> ProcessRenewalsAsync(CancellationToken cancellationToken = default)
    {
        var due = (await _db.QueryAsync<(Guid TenantId, string PlanId, string BillingInterval, decimal MonthlyPrice, decimal YearlyPrice, string Currency, string PlanName)>(@"
            SELECT s.tenant_id AS TenantId, s.plan_id AS PlanId,
                   COALESCE(s.billing_interval, 'monthly') AS BillingInterval,
                   p.monthly_price AS MonthlyPrice, p.yearly_price AS YearlyPrice,
                   p.currency AS Currency, p.name AS PlanName
            FROM tenant_subscriptions s
            JOIN platform_plans p ON p.id = s.plan_id
            WHERE s.status = 'Active'
              AND COALESCE(p.monthly_price, 0) > 0
              AND s.current_period_end IS NOT NULL
              AND s.current_period_end <= CURRENT_TIMESTAMP
              AND NOT EXISTS (
                  SELECT 1 FROM platform_invoices i
                  WHERE i.tenant_id = s.tenant_id
                    AND i.invoice_type = 'Plan'
                    AND i.status IN ('Pending', 'Open', 'Unpaid')
              )")).ToList();

        var dunningEnabled = await _settings.GetBoolAsync(
            PlatformSettingsService.BillingDunningEmailEnabled, defaultValue: true);
        var created = 0;

        foreach (var row in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var interval = NormalizeInterval(row.BillingInterval);
            var amount = interval == "yearly" ? row.YearlyPrice : row.MonthlyPrice;
            if (amount <= 0) continue;

            var invoiceId = Guid.NewGuid();
            await _db.ExecuteAsync(@"
                INSERT INTO platform_invoices
                    (id, tenant_id, invoice_type, reference_id, amount, currency, status, billing_interval, created_at)
                VALUES
                    (@Id, @TenantId, 'Plan', @PlanId, @Amount, @Currency, 'Pending', @Interval, CURRENT_TIMESTAMP)",
                new
                {
                    Id = invoiceId,
                    row.TenantId,
                    PlanId = row.PlanId,
                    Amount = amount,
                    row.Currency,
                    Interval = interval
                });

            await _db.ExecuteAsync(@"
                UPDATE tenant_subscriptions
                SET status = 'PastDue', updated_at = CURRENT_TIMESTAMP
                WHERE tenant_id = @TenantId",
                new { row.TenantId });

            created++;

            if (dunningEnabled)
            {
                try
                {
                    var email = await GetOwnerEmailAsync(row.TenantId);
                    if (!string.IsNullOrWhiteSpace(email))
                    {
                        await _email.SendEmailAsync(
                            email,
                            $"Action required: renew {row.PlanName}",
                            $"Your StorePilot {row.PlanName} subscription period ended. " +
                            $"Please pay {row.Currency} {amount:0.00} at /admin/billing to keep your store active.");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Dunning email failed for tenant {TenantId}", row.TenantId);
                }
            }
        }

        return created;
    }

    public async Task<int> ProcessGraceSuspensionsAsync(CancellationToken cancellationToken = default)
    {
        var graceRaw = await _settings.GetAsync(PlatformSettingsService.BillingGraceDays);
        var graceDays = int.TryParse(graceRaw, out var d) ? Math.Clamp(d, 1, 90) : 7;

        var tenants = (await _db.QueryAsync<Guid>(@"
            SELECT DISTINCT i.tenant_id
            FROM platform_invoices i
            JOIN tenant_subscriptions s ON s.tenant_id = i.tenant_id
            JOIN tenants t ON t.id = i.tenant_id
            WHERE i.invoice_type = 'Plan'
              AND i.status IN ('Pending', 'Open', 'Unpaid')
              AND i.created_at <= CURRENT_TIMESTAMP - (@GraceDays || ' days')::interval
              AND s.status = 'PastDue'
              AND t.status <> 'Suspended'",
            new { GraceDays = graceDays.ToString() })).ToList();

        var n = 0;
        foreach (var tenantId in tenants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SuspendTenantForBillingAsync(tenantId);
            n++;
        }

        return n;
    }

    public async Task AccruePlatformFeeAsync(Guid tenantId, Guid orderId, decimal gmvAmount, string? currency = null)
    {
        if (tenantId == Guid.Empty || orderId == Guid.Empty || gmvAmount <= 0)
        {
            return;
        }

        var exists = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM tenant_fee_ledger WHERE order_id = @OrderId",
            new { OrderId = orderId });
        if (exists > 0) return;

        var planId = await _db.ExecuteScalarAsync<string?>(
            "SELECT plan_id FROM tenant_subscriptions WHERE tenant_id = @TenantId",
            new { TenantId = tenantId }) ?? "starter";

        var fee = await _db.QueryFirstOrDefaultAsync<(decimal? Percent, decimal? Flat, string Currency)>(@"
            SELECT percent AS Percent, flat_amount AS Flat, currency AS Currency
            FROM platform_fee_configs
            WHERE is_active = TRUE
              AND (plan_id IS NULL OR plan_id = @PlanId)
            ORDER BY CASE WHEN plan_id = @PlanId THEN 0 ELSE 1 END
            LIMIT 1",
            new { PlanId = planId });

        var percent = fee.Percent ?? 0m;
        var flat = fee.Flat ?? 0m;
        if (percent <= 0 && flat <= 0) return;

        var feeAmount = Math.Round(gmvAmount * (percent / 100m) + flat, 2, MidpointRounding.AwayFromZero);
        if (feeAmount <= 0) return;

        var cur = string.IsNullOrWhiteSpace(currency) ? (fee.Currency ?? "INR") : currency;
        var day = DateTime.UtcNow.Date;

        await _db.ExecuteAsync(@"
            INSERT INTO tenant_fee_ledger
                (tenant_id, period_start, period_end, gmv_amount, fee_amount, currency, status, order_id, created_at)
            VALUES
                (@TenantId, @Day, @Day, @Gmv, @Fee, @Currency, 'Pending', @OrderId, CURRENT_TIMESTAMP)",
            new
            {
                TenantId = tenantId,
                Day = day,
                Gmv = gmvAmount,
                Fee = feeAmount,
                Currency = cur,
                OrderId = orderId
            });
    }

    public async Task<int> CreateFeeInvoicesFromLedgerAsync(CancellationToken cancellationToken = default)
    {
        var groups = (await _db.QueryAsync<(Guid TenantId, decimal FeeSum, string Currency)>(@"
            SELECT tenant_id AS TenantId, SUM(fee_amount) AS FeeSum, MAX(currency) AS Currency
            FROM tenant_fee_ledger
            WHERE status = 'Pending' AND invoice_id IS NULL
            GROUP BY tenant_id
            HAVING SUM(fee_amount) > 0")).ToList();

        var created = 0;
        foreach (var g in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var invoiceId = Guid.NewGuid();
            await _db.ExecuteAsync(@"
                INSERT INTO platform_invoices
                    (id, tenant_id, invoice_type, reference_id, amount, currency, status, created_at)
                VALUES
                    (@Id, @TenantId, 'PlatformFee', 'gmv-fees', @Amount, @Currency, 'Pending', CURRENT_TIMESTAMP)",
                new
                {
                    Id = invoiceId,
                    g.TenantId,
                    Amount = g.FeeSum,
                    g.Currency
                });

            await _db.ExecuteAsync(@"
                UPDATE tenant_fee_ledger
                SET status = 'Invoiced', invoice_id = @InvoiceId, updated_at = CURRENT_TIMESTAMP
                WHERE tenant_id = @TenantId AND status = 'Pending' AND invoice_id IS NULL",
                new { InvoiceId = invoiceId, g.TenantId });
            created++;
        }

        return created;
    }

    private async Task SuspendTenantForBillingAsync(Guid tenantId)
    {
        await _db.ExecuteAsync(@"
            UPDATE tenants SET status = 'Suspended', updated_at = CURRENT_TIMESTAMP WHERE id = @Id",
            new { Id = tenantId });
        await _db.ExecuteAsync(@"
            UPDATE store_domains SET status = 'Suspended', updated_at = CURRENT_TIMESTAMP
            WHERE tenant_id = @Id AND status = 'Active'",
            new { Id = tenantId });
        _audit.LogPlatformAction(Guid.Empty, "BillingGraceSuspend", "Tenant", tenantId.ToString());
    }

    private async Task ReactivateTenantIfSuspendedAsync(Guid tenantId)
    {
        var status = await _db.ExecuteScalarAsync<string?>(
            "SELECT status FROM tenants WHERE id = @Id", new { Id = tenantId });
        if (!string.Equals(status, "Suspended", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await _db.ExecuteAsync(@"
            UPDATE tenants SET status = 'Active', updated_at = CURRENT_TIMESTAMP WHERE id = @Id",
            new { Id = tenantId });
        await _db.ExecuteAsync(@"
            UPDATE store_domains SET status = 'Active', updated_at = CURRENT_TIMESTAMP
            WHERE tenant_id = @Id AND verification_status = 'Verified' AND status = 'Suspended'",
            new { Id = tenantId });
    }

    private sealed class InvoiceReminderRow
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
        public string InvoiceType { get; set; } = "";
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "INR";
        public string Status { get; set; } = "";
    }

    public async Task<(bool Success, string? Error)> SendInvoicePaymentReminderAsync(Guid invoiceId, Guid actorUserId)
    {
        var inv = await _db.QueryFirstOrDefaultAsync<InvoiceReminderRow>(@"
            SELECT id AS Id, tenant_id AS TenantId, invoice_type AS InvoiceType,
                   amount AS Amount, currency AS Currency, status AS Status
            FROM platform_invoices WHERE id = @Id",
            new { Id = invoiceId });
        if (inv == null)
        {
            return (false, "Invoice not found.");
        }

        if (!IsPayableStatus(inv.Status))
        {
            return (false, "Invoice is not unpaid.");
        }

        var email = await GetOwnerEmailAsync(inv.TenantId);
        if (string.IsNullOrWhiteSpace(email))
        {
            email = await _db.ExecuteScalarAsync<string?>(@"
                SELECT email FROM tenant_invites
                WHERE tenant_id = @TenantId AND status = 'Pending'
                ORDER BY created_at DESC LIMIT 1",
                new { inv.TenantId });
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            return (false, "No owner email on file for this tenant.");
        }

        await _email.SendEmailAsync(
            email,
            $"Payment reminder: {inv.InvoiceType} invoice",
            $"This is a reminder that your StorePilot {inv.InvoiceType} invoice for " +
            $"{inv.Currency} {inv.Amount:0.00} is {inv.Status}. " +
            "Please pay at /admin/billing to keep your store in good standing.");

        _audit.LogPlatformAction(actorUserId, "SendInvoiceReminder", "Invoice", invoiceId.ToString(), new
        {
            inv.TenantId,
            email
        });

        return (true, null);
    }

    private async Task<string?> GetOwnerEmailAsync(Guid tenantId) =>
        await _db.ExecuteScalarAsync<string?>(@"
            SELECT u.email
            FROM tenant_memberships m
            JOIN users u ON u.id = m.user_id
            WHERE m.tenant_id = @TenantId AND m.status = 'Active' AND m.role = 'Owner'
            ORDER BY m.created_at
            LIMIT 1",
            new { TenantId = tenantId });

    private static string NormalizeInterval(string? interval) =>
        string.Equals(interval?.Trim(), "yearly", StringComparison.OrdinalIgnoreCase) ? "yearly" : "monthly";

    private static string PeriodEndIntervalSql(string interval) =>
        interval == "yearly" ? "INTERVAL '1 year'" : "INTERVAL '1 month'";

    private static bool IsPayableStatus(string? status) =>
        string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, "Open", StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, "Unpaid", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeReturnPath(string? returnPath, string defaultPath)
    {
        var path = (returnPath ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(path) || !path.StartsWith('/') || path.StartsWith("//") || path.Contains("://", StringComparison.Ordinal))
        {
            return defaultPath;
        }

        var q = path.IndexOf('?', StringComparison.Ordinal);
        if (q >= 0) path = path[..q];
        return string.IsNullOrEmpty(path) ? defaultPath : path;
    }

    public async Task<IReadOnlyList<PlatformFeatureCatalogItem>> GetFeatureCatalogAsync(bool activeOnly = true)
    {
        var rows = await _db.QueryAsync<PlatformFeatureCatalogItem>(@"
            SELECT feature_key AS FeatureKey, label AS Label, kind AS Kind,
                   sort_order AS SortOrder, is_active AS IsActive
            FROM platform_feature_catalog
            WHERE (@ActiveOnly = FALSE OR is_active = TRUE)
            ORDER BY sort_order, label",
            new { ActiveOnly = activeOnly });
        return rows.ToList();
    }

    public async Task<(bool Success, PlatformFeatureCatalogItem? Item, string? Error)> UpsertFeatureCatalogAsync(
        UpsertPlatformFeatureCatalogRequest request, Guid actorUserId)
    {
        var key = request.FeatureKey?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrWhiteSpace(key)) return (false, null, "Feature key is required.");
        var kind = string.Equals(request.Kind, "limit", StringComparison.OrdinalIgnoreCase) ? "limit" : "boolean";
        var label = string.IsNullOrWhiteSpace(request.Label) ? key : request.Label.Trim();

        await _db.ExecuteAsync(@"
            INSERT INTO platform_feature_catalog (feature_key, label, kind, sort_order, is_active, updated_at)
            VALUES (@FeatureKey, @Label, @Kind, @SortOrder, @IsActive, CURRENT_TIMESTAMP)
            ON CONFLICT (feature_key) DO UPDATE SET
                label = EXCLUDED.label,
                kind = EXCLUDED.kind,
                sort_order = EXCLUDED.sort_order,
                is_active = EXCLUDED.is_active,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                FeatureKey = key,
                Label = label,
                Kind = kind,
                request.SortOrder,
                request.IsActive
            });

        _audit.LogPlatformAction(actorUserId, "UpsertFeatureCatalog", "FeatureCatalog", key,
            new { label, kind, request.IsActive });

        var item = (await GetFeatureCatalogAsync(activeOnly: false)).First(x => x.FeatureKey == key);
        return (true, item, null);
    }

    public async Task<(bool Success, string? Error)> DeleteFeatureCatalogAsync(string featureKey, Guid actorUserId)
    {
        var key = featureKey?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrWhiteSpace(key)) return (false, "Feature key is required.");

        var inUse = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM platform_plan_entitlements WHERE feature_key = @Key", new { Key = key });
        if (inUse > 0)
        {
            return (false, "Feature is used by plan entitlements. Remove those first or deactivate instead.");
        }

        var deleted = await _db.ExecuteAsync(
            "DELETE FROM platform_feature_catalog WHERE feature_key = @Key", new { Key = key });
        if (deleted == 0) return (false, "Feature not found.");
        _audit.LogPlatformAction(actorUserId, "DeleteFeatureCatalog", "FeatureCatalog", key);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> DeletePlanAsync(string planId, Guid actorUserId)
    {
        var id = planId?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(id)) return (false, "Plan id is required.");

        var subCount = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM tenant_subscriptions WHERE plan_id = @Id", new { Id = id });
        if (subCount > 0)
        {
            return (false, $"Plan is assigned to {subCount} subscription(s). Reassign tenants first.");
        }

        var feeCount = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM platform_fee_configs WHERE plan_id = @Id", new { Id = id });
        if (feeCount > 0)
        {
            return (false, "Plan has fee configs. Delete or reassign fees first.");
        }

        await _db.ExecuteAsync("DELETE FROM platform_plan_entitlements WHERE plan_id = @Id", new { Id = id });
        var deleted = await _db.ExecuteAsync("DELETE FROM platform_plans WHERE id = @Id", new { Id = id });
        if (deleted == 0) return (false, "Plan not found.");

        _audit.LogPlatformAction(actorUserId, "DeletePlan", "Plan", id);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> DeleteAddOnAsync(string addOnId, Guid actorUserId)
    {
        var id = addOnId?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(id)) return (false, "Add-on id is required.");

        var subCount = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM tenant_add_on_subscriptions WHERE add_on_id = @Id", new { Id = id });
        if (subCount > 0)
        {
            return (false, $"Add-on is subscribed by {subCount} tenant(s). Remove subscriptions first.");
        }

        var deleted = await _db.ExecuteAsync("DELETE FROM platform_add_ons WHERE id = @Id", new { Id = id });
        if (deleted == 0) return (false, "Add-on not found.");

        _audit.LogPlatformAction(actorUserId, "DeleteAddOn", "AddOn", id);
        return (true, null);
    }

    public async Task<IReadOnlyList<PlatformInvoiceResponse>> ListInvoicesAsync(
        string? status = null, Guid? tenantId = null, int take = 100)
    {
        take = Math.Clamp(take, 1, 500);
        var rows = await _db.QueryAsync<PlatformInvoiceResponse>(@"
            SELECT i.id AS Id, i.tenant_id AS TenantId, t.name AS TenantName,
                   i.invoice_type AS InvoiceType, i.reference_id AS ReferenceId,
                   i.amount AS Amount, i.currency AS Currency, i.status AS Status,
                   i.payment_provider AS PaymentProvider, i.provider_payment_id AS ProviderPaymentId,
                   i.checkout_url AS CheckoutUrl, i.paid_at AS PaidAt, i.created_at AS CreatedAt
            FROM platform_invoices i
            LEFT JOIN tenants t ON t.id = i.tenant_id
            WHERE (@Status IS NULL OR i.status ILIKE @Status)
              AND (@TenantId IS NULL OR i.tenant_id = @TenantId)
            ORDER BY i.created_at DESC
            LIMIT @Take",
            new
            {
                Status = string.IsNullOrWhiteSpace(status) ? null : status.Trim(),
                TenantId = tenantId,
                Take = take
            });
        return rows.ToList();
    }

    public async Task<(bool Success, string? Error)> CancelInvoiceAsync(Guid invoiceId, Guid actorUserId)
    {
        var status = await _db.ExecuteScalarAsync<string?>(
            "SELECT status FROM platform_invoices WHERE id = @Id", new { Id = invoiceId });
        if (status == null) return (false, "Invoice not found.");
        if (string.Equals(status, "Paid", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Paid invoices cannot be cancelled. Use refund instead.");
        }

        if (string.Equals(status, "Cancelled", StringComparison.OrdinalIgnoreCase))
        {
            return (true, null);
        }

        await _db.ExecuteAsync(@"
            UPDATE platform_invoices
            SET status = 'Cancelled', updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id",
            new { Id = invoiceId });
        _audit.LogPlatformAction(actorUserId, "CancelInvoice", "Invoice", invoiceId.ToString());
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> RefundInvoiceAsync(Guid invoiceId, Guid actorUserId)
    {
        var status = await _db.ExecuteScalarAsync<string?>(
            "SELECT status FROM platform_invoices WHERE id = @Id", new { Id = invoiceId });
        if (status == null) return (false, "Invoice not found.");
        if (!string.Equals(status, "Paid", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(status, "Refunded", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Only paid invoices can be marked refunded.");
        }

        await _db.ExecuteAsync(@"
            UPDATE platform_invoices
            SET status = 'Refunded', updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id",
            new { Id = invoiceId });
        _audit.LogPlatformAction(actorUserId, "RefundInvoice", "Invoice", invoiceId.ToString());
        return (true, null);
    }

    public async Task<(bool Success, PlatformInvoiceResponse? Invoice, string? Html, string? Error)> GetInvoiceDetailAsync(
        Guid invoiceId)
    {
        var invoice = await _db.QueryFirstOrDefaultAsync<PlatformInvoiceResponse>(@"
            SELECT i.id AS Id, i.tenant_id AS TenantId, t.name AS TenantName,
                   i.invoice_type AS InvoiceType, i.reference_id AS ReferenceId,
                   i.amount AS Amount, i.currency AS Currency, i.status AS Status,
                   i.payment_provider AS PaymentProvider, i.provider_payment_id AS ProviderPaymentId,
                   i.checkout_url AS CheckoutUrl, i.paid_at AS PaidAt, i.created_at AS CreatedAt
            FROM platform_invoices i
            LEFT JOIN tenants t ON t.id = i.tenant_id
            WHERE i.id = @Id",
            new { Id = invoiceId });

        if (invoice == null) return (false, null, null, "Invoice not found.");

        var tenantLabel = System.Net.WebUtility.HtmlEncode(invoice.TenantName ?? invoice.TenantId.ToString());
        var paidLabel = invoice.PaidAt.HasValue ? invoice.PaidAt.Value.ToString("u") : "-";
        var html =
            "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><title>Invoice " + invoice.Id + "</title>" +
            "<style>body{font-family:system-ui,sans-serif;padding:24px;color:#111}" +
            "h1{font-size:20px}table{border-collapse:collapse;width:100%;margin-top:16px}" +
            "td,th{border:1px solid #ddd;padding:8px;text-align:left}</style></head><body>" +
            "<h1>StorePilot invoice</h1>" +
            "<p>Tenant: " + tenantLabel + "</p><table>" +
            "<tr><th>Id</th><td>" + invoice.Id + "</td></tr>" +
            "<tr><th>Type</th><td>" + System.Net.WebUtility.HtmlEncode(invoice.InvoiceType) + "</td></tr>" +
            "<tr><th>Reference</th><td>" + System.Net.WebUtility.HtmlEncode(invoice.ReferenceId ?? "-") + "</td></tr>" +
            "<tr><th>Amount</th><td>" + invoice.Currency + " " + invoice.Amount.ToString("0.00") + "</td></tr>" +
            "<tr><th>Status</th><td>" + System.Net.WebUtility.HtmlEncode(invoice.Status) + "</td></tr>" +
            "<tr><th>Created</th><td>" + invoice.CreatedAt.ToString("u") + "</td></tr>" +
            "<tr><th>Paid</th><td>" + paidLabel + "</td></tr>" +
            "</table></body></html>";

        return (true, invoice, html, null);
    }

    public async Task<IReadOnlyList<PlatformUsageRow>> ListUsageAsync()
    {
        var rows = (await _db.QueryAsync<PlatformUsageRow>(@"
            SELECT t.id AS TenantId,
                   t.name AS TenantName,
                   s.name AS StoreName,
                   COALESCE(sub.plan_id, 'starter') AS PlanId,
                   COALESCE(pl.name, 'Free') AS PlanName,
                   (SELECT COUNT(*)::int FROM products p WHERE p.tenant_id = t.id AND COALESCE(p.is_active, TRUE) = TRUE) AS ProductCount,
                   (SELECT e.limit_value FROM platform_plan_entitlements e
                     WHERE e.plan_id = COALESCE(sub.plan_id, 'starter') AND e.feature_key = 'max_products' LIMIT 1) AS MaxProducts,
                   (SELECT COUNT(*)::int FROM store_domains d WHERE d.tenant_id = t.id AND COALESCE(d.status, '') <> 'Deleted') AS DomainCount,
                   (SELECT e.limit_value FROM platform_plan_entitlements e
                     WHERE e.plan_id = COALESCE(sub.plan_id, 'starter') AND e.feature_key = 'custom_domain' LIMIT 1) AS MaxDomains,
                   (CASE WHEN s.theme_id IS NOT NULL AND s.theme_id <> '' THEN 1 ELSE 0 END) AS ThemeCount,
                   (SELECT e.limit_value FROM platform_plan_entitlements e
                     WHERE e.plan_id = COALESCE(sub.plan_id, 'starter') AND e.feature_key = 'max_themes' LIMIT 1) AS MaxThemes,
                   (SELECT COUNT(*)::int FROM tenant_memberships m
                     WHERE m.tenant_id = t.id AND m.status = 'Active') AS SeatCount,
                   (SELECT e.limit_value FROM platform_plan_entitlements e
                     WHERE e.plan_id = COALESCE(sub.plan_id, 'starter') AND e.feature_key = 'extra_seats' LIMIT 1) AS MaxSeats,
                   (SELECT COUNT(*)::int FROM sms_send_log s
                     WHERE s.tenant_id = t.id
                       AND s.status = 'Sent'
                       AND s.created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days') AS SmsSent30d,
                   (SELECT e.limit_value FROM platform_plan_entitlements e
                     WHERE e.plan_id = COALESCE(sub.plan_id, 'starter') AND e.feature_key = 'sms_credits' LIMIT 1) AS SmsCreditsLimit,
                   COALESCE((
                       SELECT SUM(fl.fee_amount) FROM tenant_fee_ledger fl
                       WHERE fl.tenant_id = t.id
                         AND fl.period_end >= (CURRENT_DATE - INTERVAL '30 days')
                   ), 0) AS FeeAccrued30d,
                   (SELECT COUNT(*)::int FROM platform_invoices inv
                     WHERE inv.tenant_id = t.id AND inv.status IN ('Pending', 'Open', 'Unpaid')) AS UnpaidInvoiceCount
            FROM tenants t
            LEFT JOIN LATERAL (
                SELECT name, theme_id FROM stores WHERE tenant_id = t.id ORDER BY created_at LIMIT 1
            ) s ON TRUE
            LEFT JOIN tenant_subscriptions sub ON sub.tenant_id = t.id
            LEFT JOIN platform_plans pl ON pl.id = sub.plan_id
            ORDER BY t.name")).ToList();

        foreach (var row in rows)
        {
            row.OverLimit = IsOver(row.ProductCount, row.MaxProducts)
                || IsOver(row.DomainCount, row.MaxDomains)
                || IsOver(row.ThemeCount, row.MaxThemes)
                || IsOver(row.SeatCount, row.MaxSeats)
                || IsOver(row.SmsSent30d, row.SmsCreditsLimit);
            row.NearLimit = !row.OverLimit && (
                IsNear(row.ProductCount, row.MaxProducts)
                || IsNear(row.DomainCount, row.MaxDomains)
                || IsNear(row.ThemeCount, row.MaxThemes)
                || IsNear(row.SeatCount, row.MaxSeats)
                || IsNear(row.SmsSent30d, row.SmsCreditsLimit)
                || row.UnpaidInvoiceCount > 0);
        }

        return rows;
    }

    private static bool IsOver(int used, int? limit) =>
        limit.HasValue && limit.Value > 0 && used > limit.Value;

    private static bool IsNear(int used, int? limit) =>
        limit.HasValue && limit.Value > 0 && used >= (int)Math.Ceiling(limit.Value * 0.8);

    private static readonly HashSet<string> LimitFeatureKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "max_products", "max_themes", "custom_domain", "extra_seats", "sms_credits"
    };

    private async Task<Dictionary<string, PlatformFeatureCatalogItem>> LoadFeatureCatalogMapAsync()
    {
        var rows = await GetFeatureCatalogAsync(activeOnly: false);
        return rows.ToDictionary(r => r.FeatureKey, r => r, StringComparer.OrdinalIgnoreCase);
    }

    private static void EnrichEntitlements(
        List<PlanEntitlementResponse> entitlements,
        IReadOnlyDictionary<string, PlatformFeatureCatalogItem> catalog)
    {
        foreach (var e in entitlements)
        {
            if (catalog.TryGetValue(e.FeatureKey, out var item))
            {
                e.Label = string.IsNullOrWhiteSpace(item.Label) ? HumanizeFeatureKey(e.FeatureKey) : item.Label;
                e.Kind = string.Equals(item.Kind, "limit", StringComparison.OrdinalIgnoreCase) ? "limit" : "boolean";
                e.SortOrder = item.SortOrder;
            }
            else
            {
                e.Label = HumanizeFeatureKey(e.FeatureKey);
                e.Kind = LimitFeatureKeys.Contains(e.FeatureKey) ? "limit" : "boolean";
                e.SortOrder = 999;
            }
        }

        entitlements.Sort((a, b) =>
        {
            var cmp = a.SortOrder.CompareTo(b.SortOrder);
            return cmp != 0 ? cmp : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static string HumanizeFeatureKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return key;
        var parts = key.Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Length == 0) continue;
            parts[i] = char.ToUpperInvariant(p[0]) + (p.Length > 1 ? p[1..].ToLowerInvariant() : "");
        }
        return string.Join(' ', parts);
    }

    private async Task AttachEntitlementUsageAsync(Guid tenantId, List<PlanEntitlementResponse> entitlements)
    {
        if (entitlements.Count == 0) return;

        var usage = await _db.QuerySingleOrDefaultAsync<(
            int ProductCount, int DomainCount, int ThemeCount, int SeatCount, int SmsSent30d)>(@"
            SELECT
                (SELECT COUNT(*)::int FROM products p WHERE p.tenant_id = @TenantId AND COALESCE(p.is_active, TRUE) = TRUE) AS ProductCount,
                (SELECT COUNT(*)::int FROM store_domains d WHERE d.tenant_id = @TenantId AND COALESCE(d.status, '') <> 'Deleted') AS DomainCount,
                COALESCE((SELECT CASE WHEN s.theme_id IS NOT NULL AND s.theme_id <> '' THEN 1 ELSE 0 END
                   FROM stores s WHERE s.tenant_id = @TenantId ORDER BY s.created_at LIMIT 1), 0) AS ThemeCount,
                (SELECT COUNT(*)::int FROM tenant_memberships m
                   WHERE m.tenant_id = @TenantId AND m.status = 'Active') AS SeatCount,
                (SELECT COUNT(*)::int FROM sms_send_log s
                   WHERE s.tenant_id = @TenantId
                     AND s.status = 'Sent'
                     AND s.created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days') AS SmsSent30d",
            new { TenantId = tenantId });

        foreach (var e in entitlements)
        {
            if (!string.Equals(e.Kind, "limit", StringComparison.OrdinalIgnoreCase)) continue;
            e.Used = e.FeatureKey.ToLowerInvariant() switch
            {
                "max_products" => usage.ProductCount,
                "custom_domain" => usage.DomainCount,
                "max_themes" => usage.ThemeCount,
                "extra_seats" => usage.SeatCount,
                "sms_credits" => usage.SmsSent30d,
                _ => null
            };
        }
    }
}
