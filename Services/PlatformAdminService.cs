using System.Data;
using System.Text.RegularExpressions;
using Dapper;
using ECommerce.DTOs;

namespace ECommerce.Services;

public class PlatformAdminService : IPlatformAdminService
{
    private static readonly Regex SlugRegex = new("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.Compiled);
    private static readonly HashSet<string> ReservedSlugs = new(StringComparer.OrdinalIgnoreCase)
    {
        "www", "api", "admin", "app", "storepilot", "default", "mail", "ftp", "localhost", "platform"
    };

    private readonly IDbConnection _db;
    private readonly IAuditLogService _audit;
    private readonly ITeamService _team;
    private readonly IConfiguration _config;
    private readonly StackExchange.Redis.IConnectionMultiplexer _redis;
    private readonly IPlatformSettingsService _settings;

    public PlatformAdminService(
        IDbConnection db,
        IAuditLogService audit,
        ITeamService team,
        IConfiguration config,
        StackExchange.Redis.IConnectionMultiplexer redis,
        IPlatformSettingsService settings)
    {
        _db = db;
        _audit = audit;
        _team = team;
        _config = config;
        _redis = redis;
        _settings = settings;
    }

    public async Task<List<PlatformTenantResponse>> ListTenantsAsync()
    {
        var rows = await _db.QueryAsync<PlatformTenantResponse>(@"
            SELECT t.id AS Id, t.name AS Name, t.slug AS Slug, t.status AS Status,
                   t.created_at AS CreatedAt,
                   p.step AS OnboardingStep,
                   s.name AS StoreName,
                   d.hostname AS PrimaryHostname,
                   sub.plan_id AS PlanId,
                   pl.name AS PlanName,
                   sub.status AS SubscriptionStatus,
                   COALESCE(ord.order_count, 0) AS OrderCount,
                   COALESCE(ord.gmv_30d, 0) AS Gmv30d,
                   COALESCE(tk.open_count, 0) AS OpenTicketCount
            FROM tenants t
            LEFT JOIN onboarding_progress p ON p.tenant_id = t.id
            LEFT JOIN tenant_subscriptions sub ON sub.tenant_id = t.id
            LEFT JOIN platform_plans pl ON pl.id = sub.plan_id
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = t.id ORDER BY created_at LIMIT 1
            ) s ON TRUE
            LEFT JOIN LATERAL (
                SELECT hostname FROM store_domains
                WHERE tenant_id = t.id AND is_primary = TRUE AND status = 'Active'
                LIMIT 1
            ) d ON TRUE
            LEFT JOIN LATERAL (
                SELECT COUNT(*)::int AS order_count,
                       COALESCE(SUM(CASE WHEN o.created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days'
                                              AND o.status <> 'Cancelled'
                                         THEN o.total_amount ELSE 0 END), 0) AS gmv_30d
                FROM orders o
                WHERE o.tenant_id = t.id
            ) ord ON TRUE
            LEFT JOIN LATERAL (
                SELECT COUNT(*)::int AS open_count
                FROM platform_support_tickets pst
                WHERE pst.tenant_id = t.id AND pst.status IN ('Open', 'InProgress')
            ) tk ON TRUE
            ORDER BY t.created_at DESC");

        return rows.ToList();
    }

    public async Task<(bool Success, string? Error)> SetTenantStatusAsync(Guid tenantId, string status)
    {
        var normalized = status?.Trim();
        if (normalized is not ("Active" or "Suspended" or "Pending" or "Provisioning" or "Archived"))
        {
            return (false, "Status must be Active, Suspended, Pending, Provisioning, or Archived.");
        }

        var updated = await _db.ExecuteAsync(@"
            UPDATE tenants SET status = @Status, updated_at = CURRENT_TIMESTAMP WHERE id = @Id",
            new { Id = tenantId, Status = normalized });

        if (updated == 0)
        {
            return (false, "Tenant not found.");
        }

        if (normalized is "Suspended" or "Archived")
        {
            await _db.ExecuteAsync(@"
                UPDATE store_domains SET status = 'Suspended', updated_at = CURRENT_TIMESTAMP
                WHERE tenant_id = @Id AND status = 'Active'",
                new { Id = tenantId });
        }
        else if (normalized == "Active")
        {
            await _db.ExecuteAsync(@"
                UPDATE store_domains SET status = 'Active', updated_at = CURRENT_TIMESTAMP
                WHERE tenant_id = @Id AND verification_status = 'Verified' AND status = 'Suspended'",
                new { Id = tenantId });
        }

        return (true, null);
    }

    public async Task<(bool Success, PlatformTenantResponse? Tenant, string? Error)> UpdateTenantAsync(
        Guid tenantId,
        UpdatePlatformTenantRequest request,
        Guid actorUserId)
    {
        var businessName = (request.BusinessName ?? "").Trim();
        if (businessName.Length < 2)
        {
            return (false, null, "Business name must be at least 2 characters.");
        }

        var storeName = string.IsNullOrWhiteSpace(request.StoreName)
            ? null
            : request.StoreName.Trim();

        var exists = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM tenants WHERE id = @Id", new { Id = tenantId });
        if (exists == 0)
        {
            return (false, null, "Tenant not found.");
        }

        await _db.ExecuteAsync(@"
            UPDATE tenants SET name = @Name, updated_at = CURRENT_TIMESTAMP WHERE id = @Id",
            new { Id = tenantId, Name = businessName });

        if (!string.IsNullOrWhiteSpace(storeName))
        {
            var storeId = await _db.ExecuteScalarAsync<Guid?>(@"
                SELECT id FROM stores WHERE tenant_id = @TenantId ORDER BY created_at LIMIT 1",
                new { TenantId = tenantId });
            if (storeId.HasValue)
            {
                await _db.ExecuteAsync(@"
                    UPDATE stores SET name = @Name, updated_at = CURRENT_TIMESTAMP WHERE id = @Id",
                    new { Id = storeId.Value, Name = storeName });
            }
        }

        _audit.LogPlatformAction(actorUserId, "UpdateTenant", "Tenant", tenantId.ToString(),
            new { businessName, storeName });

        var tenants = await ListTenantsAsync();
        var tenant = tenants.FirstOrDefault(t => t.Id == tenantId);
        return (true, tenant, null);
    }

    public void AuditStatusChange(Guid actorUserId, Guid tenantId, string status) =>
        _audit.LogPlatformAction(actorUserId, "SetTenantStatus", "Tenant", tenantId.ToString(), new { status });

    public async Task<(bool Success, PlatformProvisionTenantResponse? Result, string? Error)> ProvisionTenantWithOwnerInviteAsync(
        PlatformProvisionTenantRequest request,
        Guid actorUserId)
    {
        var slug = NormalizeSlug(request.StoreSlug);
        if (!IsValidSlug(slug))
        {
            return (false, null, "Store slug must be lowercase letters, numbers, and hyphens (3–40 chars).");
        }

        if (ReservedSlugs.Contains(slug))
        {
            return (false, null, "That store slug is reserved.");
        }

        var ownerEmail = request.OwnerEmail.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(ownerEmail) || !ownerEmail.Contains('@'))
        {
            return (false, null, "Owner email is required.");
        }

        var taken = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM stores WHERE lower(slug) = @Slug", new { Slug = slug });
        if (taken > 0)
        {
            return (false, null, "That store slug is already taken.");
        }

        var tenantId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var domainId = Guid.NewGuid();
        var baseDomain = (_config["Platform:BaseDomain"] ?? "localhost").Trim().ToLowerInvariant();
        var hostname = baseDomain is "localhost" or "127.0.0.1"
            ? $"{slug}.localhost"
            : $"{slug}.{baseDomain}";

        var theme = ThemeService.BuiltInThemes[0];
        var businessName = request.BusinessName.Trim();
        var storeName = request.StoreName.Trim();

        await _db.ExecuteAsync("SELECT set_config('app.bypass_rls', 'on', false);");
        try
        {
            await _db.ExecuteAsync(@"
                INSERT INTO tenants (id, name, slug, status, created_at)
                VALUES (@TenantId, @BusinessName, @Slug, 'Provisioning', CURRENT_TIMESTAMP);

                INSERT INTO stores (id, tenant_id, name, slug, status, theme_id, primary_color, secondary_color, created_at)
                VALUES (@StoreId, @TenantId, @StoreName, @Slug, 'Draft', @ThemeId, @PrimaryColor, @SecondaryColor, CURRENT_TIMESTAMP);

                INSERT INTO store_domains (id, store_id, tenant_id, hostname, domain_type, verification_status, is_primary, status, tls_status, verified_at, created_at)
                VALUES (@DomainId, @StoreId, @TenantId, @Hostname, 'PlatformSubdomain', 'Verified', TRUE, 'Active', 'NotRequired', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);

                INSERT INTO onboarding_progress (tenant_id, step, updated_at)
                VALUES (@TenantId, 'StoreCreated', CURRENT_TIMESTAMP)
                ON CONFLICT (tenant_id) DO UPDATE SET step = EXCLUDED.step, updated_at = CURRENT_TIMESTAMP;

                UPDATE tenants SET status = 'Active', updated_at = CURRENT_TIMESTAMP WHERE id = @TenantId;

                INSERT INTO tenant_subscriptions (tenant_id, plan_id, status, billing_interval, current_period_start, current_period_end, created_at)
                VALUES (@TenantId, 'starter', 'PendingPlan', 'monthly', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP + INTERVAL '30 days', CURRENT_TIMESTAMP)
                ON CONFLICT (tenant_id) DO NOTHING;
                ",
                new
                {
                    TenantId = tenantId,
                    StoreId = storeId,
                    DomainId = domainId,
                    BusinessName = businessName,
                    StoreName = storeName,
                    Slug = slug,
                    Hostname = hostname,
                    ThemeId = theme.Id,
                    PrimaryColor = theme.PrimaryColor,
                    SecondaryColor = theme.SecondaryColor
                });
        }
        finally
        {
            await _db.ExecuteAsync("SELECT set_config('app.bypass_rls', 'off', false);");
        }

        var (inviteOk, invite, inviteError) = await _team.CreateInviteAsync(
            tenantId, ownerEmail, "Owner", actorUserId);
        if (!inviteOk || invite == null)
        {
            return (false, null, inviteError ?? "Store created but owner invite failed.");
        }

        // Prefer an onboarding-oriented link; accept still goes through /invite/{token}.
        var onboardingUrl = invite.InviteLink;

        _audit.LogPlatformAction(actorUserId, "ProvisionTenant", "Tenant", tenantId.ToString(), new
        {
            storeId,
            slug,
            ownerEmail,
            emailSent = invite.EmailSent
        });

        return (true, new PlatformProvisionTenantResponse
        {
            TenantId = tenantId,
            StoreId = storeId,
            StoreSlug = slug,
            Hostname = hostname,
            OwnerEmail = ownerEmail,
            InviteLink = invite.InviteLink,
            OnboardingUrl = onboardingUrl,
            EmailSent = invite.EmailSent
        }, null);
    }

    public async Task<(bool Success, PlatformResendInviteResponse? Result, string? Error)> ResendOwnerInviteAsync(
        Guid tenantId,
        Guid actorUserId)
    {
        var tenant = await _db.QueryFirstOrDefaultAsync<(Guid Id, string Name)>(
            "SELECT id AS Id, name AS Name FROM tenants WHERE id = @Id",
            new { Id = tenantId });
        if (tenant.Id == Guid.Empty)
        {
            return (false, null, "Tenant not found.");
        }

        // Prefer pending Owner invite email, else first Owner/Admin membership email.
        var email = await _db.QueryFirstOrDefaultAsync<string>(@"
            SELECT email FROM tenant_invites
            WHERE tenant_id = @TenantId AND status = 'Pending' AND role IN ('Owner', 'Admin')
            ORDER BY CASE WHEN role = 'Owner' THEN 0 ELSE 1 END, created_at DESC
            LIMIT 1",
            new { TenantId = tenantId });

        if (string.IsNullOrWhiteSpace(email))
        {
            email = await _db.QueryFirstOrDefaultAsync<string>(@"
                SELECT u.email
                FROM tenant_memberships m
                JOIN users u ON u.id = m.user_id
                WHERE m.tenant_id = @TenantId AND m.status = 'Active' AND m.role IN ('Owner', 'Admin')
                ORDER BY CASE WHEN m.role = 'Owner' THEN 0 ELSE 1 END, m.created_at
                LIMIT 1",
                new { TenantId = tenantId });
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            return (false, null, "No owner email found for this tenant. Create a new invite from store team.");
        }

        // If already an active member, don't re-invite — tell ops to use Open store / password reset.
        var alreadyMember = await _db.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*) FROM tenant_memberships m
            JOIN users u ON u.id = m.user_id
            WHERE m.tenant_id = @TenantId AND m.status = 'Active' AND lower(u.email) = lower(@Email)",
            new { TenantId = tenantId, Email = email });
        if (alreadyMember > 0)
        {
            return (false, null, "Owner already joined. Use Open store for support access, or reset their password.");
        }

        var pendingIds = (await _db.QueryAsync<Guid>(@"
            SELECT id FROM tenant_invites
            WHERE tenant_id = @TenantId AND lower(email) = lower(@Email) AND status = 'Pending'",
            new { TenantId = tenantId, Email = email })).ToList();
        foreach (var inviteId in pendingIds)
        {
            await _team.RevokeInviteAsync(tenantId, inviteId);
        }

        var (ok, invite, error) = await _team.CreateInviteAsync(tenantId, email, "Owner", actorUserId);
        if (!ok || invite == null)
        {
            return (false, null, error ?? "Failed to create invite.");
        }

        _audit.LogPlatformAction(actorUserId, "ResendOwnerInvite", "Tenant", tenantId.ToString(), new
        {
            email,
            emailSent = invite.EmailSent
        });

        return (true, new PlatformResendInviteResponse
        {
            TenantId = tenantId,
            OwnerEmail = email,
            InviteLink = invite.InviteLink,
            OnboardingUrl = invite.InviteLink,
            EmailSent = invite.EmailSent
        }, null);
    }

    private sealed class OpsStuckRow
    {
        public Guid TenantId { get; set; }
        public string TenantName { get; set; } = "";
        public string? StoreName { get; set; }
        public string Step { get; set; } = "";
        public DateTime? CreatedAt { get; set; }
    }

    private sealed class OpsTlsRow
    {
        public Guid DomainId { get; set; }
        public Guid TenantId { get; set; }
        public string TenantName { get; set; } = "";
        public string? StoreName { get; set; }
        public string Hostname { get; set; } = "";
        public DateTime? CreatedAt { get; set; }
    }

    private sealed class OpsInvoiceRow
    {
        public Guid InvoiceId { get; set; }
        public Guid TenantId { get; set; }
        public string TenantName { get; set; } = "";
        public string? StoreName { get; set; }
        public string InvoiceType { get; set; } = "";
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "INR";
        public string Status { get; set; } = "";
        public DateTime? CreatedAt { get; set; }
    }

    private sealed class OpsLimitRow
    {
        public Guid TenantId { get; set; }
        public string TenantName { get; set; } = "";
        public string? StoreName { get; set; }
        public int Used { get; set; }
        public int Lim { get; set; }
        public bool OverLimit { get; set; }
    }

    private sealed class OpsTicketRow
    {
        public Guid TicketId { get; set; }
        public Guid TenantId { get; set; }
        public string TenantName { get; set; } = "";
        public string? StoreName { get; set; }
        public string Subject { get; set; } = "";
        public string Priority { get; set; } = "";
        public string Status { get; set; } = "";
        public DateTime? CreatedAt { get; set; }
    }

    private sealed class OpsSuspendedRow
    {
        public Guid TenantId { get; set; }
        public string TenantName { get; set; } = "";
        public string? StoreName { get; set; }
        public DateTime? CreatedAt { get; set; }
    }

    public async Task<PlatformOpsInboxResponse> GetOpsInboxAsync()
    {
        var items = new List<PlatformOpsItem>();

        var stuck = await _db.QueryAsync<OpsStuckRow>(@"
            SELECT t.id AS TenantId, t.name AS TenantName, s.name AS StoreName,
                   COALESCE(p.step, 'Unknown') AS Step, t.created_at AS CreatedAt
            FROM tenants t
            LEFT JOIN onboarding_progress p ON p.tenant_id = t.id
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = t.id ORDER BY created_at LIMIT 1
            ) s ON TRUE
            WHERE t.status <> 'Suspended'
              AND COALESCE(p.step, '') NOT IN ('Published', 'Live', 'Complete')
            ORDER BY t.created_at ASC
            LIMIT 50");
        foreach (var row in stuck)
        {
            items.Add(BuildOpsItem(
                "StuckOnboarding", "medium",
                $"Onboarding: {row.Step}",
                "Merchant has not published yet.",
                row.TenantId, row.TenantName, row.StoreName, null,
                $"/platform/tenants/{row.TenantId}", row.CreatedAt));
        }

        var tls = await _db.QueryAsync<OpsTlsRow>(@"
            SELECT d.id AS DomainId, d.tenant_id AS TenantId, t.name AS TenantName,
                   st.name AS StoreName, d.hostname AS Hostname, d.created_at AS CreatedAt
            FROM store_domains d
            JOIN tenants t ON t.id = d.tenant_id
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = d.tenant_id ORDER BY created_at LIMIT 1
            ) st ON TRUE
            WHERE d.tls_status = 'Pending'
              AND d.tenant_id IS NOT NULL
            ORDER BY d.created_at ASC
            LIMIT 50");
        foreach (var row in tls)
        {
            items.Add(BuildOpsItem(
                "PendingTls", "high",
                $"TLS pending · {row.Hostname}",
                "Custom domain awaiting certificate.",
                row.TenantId, row.TenantName, row.StoreName, row.DomainId,
                "/platform/domains", row.CreatedAt));
        }

        var unpaid = await _db.QueryAsync<OpsInvoiceRow>(@"
            SELECT i.id AS InvoiceId, i.tenant_id AS TenantId, t.name AS TenantName,
                   st.name AS StoreName, i.invoice_type AS InvoiceType,
                   i.amount AS Amount, i.currency AS Currency, i.status AS Status,
                   i.created_at AS CreatedAt
            FROM platform_invoices i
            JOIN tenants t ON t.id = i.tenant_id
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = i.tenant_id ORDER BY created_at LIMIT 1
            ) st ON TRUE
            WHERE i.status IN ('Pending', 'Open', 'Unpaid')
            ORDER BY i.created_at ASC
            LIMIT 50");
        foreach (var row in unpaid)
        {
            items.Add(BuildOpsItem(
                "UnpaidInvoice", "high",
                $"{row.InvoiceType} · {row.Currency} {row.Amount}",
                $"Invoice {row.Status}",
                row.TenantId, row.TenantName, row.StoreName, row.InvoiceId,
                "/platform/invoices", row.CreatedAt));
        }

        var limits = await _db.QueryAsync<OpsLimitRow>(@"
            SELECT t.id AS TenantId, t.name AS TenantName, st.name AS StoreName,
                   x.used AS Used, x.lim AS Lim,
                   CASE WHEN x.used >= x.lim THEN TRUE ELSE FALSE END AS OverLimit
            FROM (
              SELECT t.id,
                     (SELECT COUNT(*)::int FROM products p WHERE p.tenant_id = t.id AND COALESCE(p.is_active, TRUE)) AS used,
                     (SELECT e.limit_value FROM platform_plan_entitlements e
                       WHERE e.plan_id = COALESCE(sub.plan_id, 'starter') AND e.feature_key = 'max_products' LIMIT 1) AS lim
              FROM tenants t
              LEFT JOIN tenant_subscriptions sub ON sub.tenant_id = t.id
            ) x
            JOIN tenants t ON t.id = x.id
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = t.id ORDER BY created_at LIMIT 1
            ) st ON TRUE
            WHERE x.lim IS NOT NULL AND x.lim > 0 AND x.used >= CEIL(x.lim * 0.8)
            ORDER BY (x.used::float / NULLIF(x.lim, 0)) DESC
            LIMIT 50");
        foreach (var row in limits)
        {
            var kind = row.OverLimit ? "OverLimit" : "NearLimit";
            items.Add(BuildOpsItem(
                kind, row.OverLimit ? "high" : "medium",
                row.OverLimit ? "Over product limit" : "Near product limit",
                $"{row.Used} / {row.Lim} products",
                row.TenantId, row.TenantName, row.StoreName, null,
                "/platform/usage", null));
        }

        var tickets = await _db.QueryAsync<OpsTicketRow>(@"
            SELECT pst.id AS TicketId, pst.tenant_id AS TenantId, t.name AS TenantName,
                   st.name AS StoreName, pst.subject AS Subject, pst.priority AS Priority,
                   pst.status AS Status, pst.created_at AS CreatedAt
            FROM platform_support_tickets pst
            JOIN tenants t ON t.id = pst.tenant_id
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = pst.tenant_id ORDER BY created_at LIMIT 1
            ) st ON TRUE
            WHERE pst.status IN ('Open', 'InProgress')
              AND pst.priority IN ('High', 'Urgent')
            ORDER BY CASE pst.priority WHEN 'Urgent' THEN 0 ELSE 1 END, pst.created_at ASC
            LIMIT 50");
        foreach (var row in tickets)
        {
            items.Add(BuildOpsItem(
                "UrgentTicket",
                string.Equals(row.Priority, "Urgent", StringComparison.OrdinalIgnoreCase) ? "high" : "medium",
                row.Subject,
                $"{row.Priority} · {row.Status}",
                row.TenantId, row.TenantName, row.StoreName, row.TicketId,
                $"/platform/support?tenantId={row.TenantId}", row.CreatedAt));
        }

        var suspended = await _db.QueryAsync<OpsSuspendedRow>(@"
            SELECT t.id AS TenantId, t.name AS TenantName, s.name AS StoreName, t.updated_at AS CreatedAt
            FROM tenants t
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = t.id ORDER BY created_at LIMIT 1
            ) s ON TRUE
            WHERE t.status = 'Suspended'
            ORDER BY t.updated_at DESC NULLS LAST
            LIMIT 30");
        foreach (var row in suspended)
        {
            items.Add(BuildOpsItem(
                "Suspended", "low",
                "Tenant suspended",
                "Storefront domains may be offline.",
                row.TenantId, row.TenantName, row.StoreName, null,
                $"/platform/tenants/{row.TenantId}", row.CreatedAt));
        }

        var dismissed = await LoadActiveOpsDismissKeysAsync();
        if (dismissed.Count > 0)
        {
            items = items.Where(i => !dismissed.Contains(i.ItemKey)).ToList();
        }

        var severityRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["high"] = 0,
            ["medium"] = 1,
            ["low"] = 2
        };
        items = items
            .OrderBy(i => severityRank.GetValueOrDefault(i.Severity, 9))
            .ThenBy(i => i.CreatedAt ?? DateTime.MaxValue)
            .ToList();

        return new PlatformOpsInboxResponse
        {
            TotalCount = items.Count,
            HighCount = items.Count(i => string.Equals(i.Severity, "high", StringComparison.OrdinalIgnoreCase)),
            Items = items
        };
    }

    private static PlatformOpsItem BuildOpsItem(
        string kind,
        string severity,
        string title,
        string detail,
        Guid? tenantId,
        string? tenantName,
        string? storeName,
        Guid? entityId,
        string href,
        DateTime? createdAt) =>
        new()
        {
            Kind = kind,
            ItemKey = OpsItemKey(kind, tenantId, entityId),
            Severity = severity,
            Title = title,
            Detail = detail,
            TenantId = tenantId,
            TenantName = tenantName,
            StoreName = storeName,
            EntityId = entityId,
            Href = href,
            CreatedAt = createdAt
        };

    private static string OpsItemKey(string kind, Guid? tenantId, Guid? entityId) =>
        $"{kind}:{(entityId ?? tenantId)?.ToString() ?? "none"}";

    private async Task<HashSet<string>> LoadActiveOpsDismissKeysAsync()
    {
        try
        {
            var keys = await _db.QueryAsync<string>(@"
                SELECT item_key FROM platform_ops_item_state
                WHERE snooze_until IS NOT NULL AND snooze_until > CURRENT_TIMESTAMP");
            return keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public async Task<(bool Success, string? Error)> DismissOpsItemAsync(
        PlatformOpsDismissRequest request,
        Guid actorUserId,
        bool ack)
    {
        var kind = (request.Kind ?? "").Trim();
        if (string.IsNullOrWhiteSpace(kind))
        {
            return (false, "Kind is required.");
        }

        if (!request.TenantId.HasValue && !request.EntityId.HasValue)
        {
            return (false, "TenantId or EntityId is required.");
        }

        var hours = request.Hours ?? (ack ? 168 : 24);
        if (hours < 1 || hours > 720) hours = ack ? 168 : 24;

        var itemKey = OpsItemKey(kind, request.TenantId, request.EntityId);
        var status = ack ? "Acked" : "Snoozed";
        var id = Guid.NewGuid();

        await _db.ExecuteAsync(@"
            INSERT INTO platform_ops_item_state
                (id, item_key, kind, tenant_id, entity_id, status, snooze_until, actor_user_id, created_at, updated_at)
            VALUES
                (@Id, @ItemKey, @Kind, @TenantId, @EntityId, @Status,
                 CURRENT_TIMESTAMP + (@Hours * INTERVAL '1 hour'), @Actor, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT (item_key) DO UPDATE SET
                status = EXCLUDED.status,
                snooze_until = EXCLUDED.snooze_until,
                actor_user_id = EXCLUDED.actor_user_id,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                Id = id,
                ItemKey = itemKey,
                Kind = kind,
                TenantId = request.TenantId,
                EntityId = request.EntityId,
                Status = status,
                Hours = hours,
                Actor = actorUserId == Guid.Empty ? (Guid?)null : actorUserId
            });

        _audit.LogPlatformAction(actorUserId, ack ? "AckOpsItem" : "SnoozeOpsItem", "OpsItem", itemKey,
            new { kind, request.TenantId, request.EntityId, hours });

        return (true, null);
    }

    public async Task<List<PlatformTenantTimelineEvent>> GetTenantTimelineAsync(Guid tenantId, int take = 50)
    {
        take = Math.Clamp(take, 1, 200);
        var events = new List<PlatformTenantTimelineEvent>();
        var tenantKey = tenantId.ToString();

        try
        {
            var audits = await _db.QueryAsync<PlatformTenantTimelineEvent>(@"
                SELECT 'Audit' AS Kind, a.action AS Title,
                       COALESCE(a.entity_type || COALESCE(' · ' || a.entity_id, ''), '') AS Detail,
                       a.created_at AS At, u.email AS ActorEmail
                FROM platform_audit_logs a
                LEFT JOIN users u ON u.id = a.actor_user_id
                WHERE (a.entity_type = 'Tenant' AND a.entity_id = @TenantKey)
                   OR (a.details_json ILIKE '%' || @TenantKey || '%')
                ORDER BY a.created_at DESC
                LIMIT @Take",
                new { TenantKey = tenantKey, Take = take });
            events.AddRange(audits);
        }
        catch { /* ignore audit errors */ }

        var notes = await _db.QueryAsync<PlatformTenantTimelineEvent>(@"
            SELECT 'Note' AS Kind, 'Internal note' AS Title,
                   LEFT(n.body, 180) AS Detail, n.created_at AS At, u.email AS ActorEmail
            FROM tenant_ops_notes n
            LEFT JOIN users u ON u.id = n.author_user_id
            WHERE n.tenant_id = @TenantId
            ORDER BY n.created_at DESC
            LIMIT @Take",
            new { TenantId = tenantId, Take = take });
        events.AddRange(notes);

        var tickets = await _db.QueryAsync<PlatformTenantTimelineEvent>(@"
            SELECT 'Ticket' AS Kind, pst.subject AS Title,
                   (pst.priority || ' · ' || pst.status) AS Detail,
                   pst.created_at AS At, pst.requester_email AS ActorEmail
            FROM platform_support_tickets pst
            WHERE pst.tenant_id = @TenantId
            ORDER BY pst.created_at DESC
            LIMIT @Take",
            new { TenantId = tenantId, Take = take });
        events.AddRange(tickets);

        try
        {
            var invoices = await _db.QueryAsync<PlatformTenantTimelineEvent>(@"
                SELECT 'Invoice' AS Kind,
                       (invoice_type || ' · ' || currency || ' ' || amount::text) AS Title,
                       status AS Detail, created_at AS At, NULL::text AS ActorEmail
                FROM platform_invoices
                WHERE tenant_id = @TenantId
                ORDER BY created_at DESC
                LIMIT @Take",
                new { TenantId = tenantId, Take = take });
            events.AddRange(invoices);
        }
        catch { /* ignore */ }

        return events
            .OrderByDescending(e => e.At)
            .Take(take)
            .ToList();
    }

    public async Task<PlatformOverviewResponse> GetOverviewAsync()
    {
        var overview = await _db.QuerySingleAsync<PlatformOverviewResponse>(@"
            SELECT
                (SELECT COUNT(*)::int FROM tenants) AS TenantCount,
                (SELECT COUNT(*)::int FROM tenants WHERE status = 'Active') AS ActiveTenantCount,
                (SELECT COUNT(*)::int FROM tenants WHERE status = 'Suspended') AS SuspendedTenantCount,
                (SELECT COUNT(*)::int FROM orders
                  WHERE created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days'
                    AND status <> 'Cancelled') AS OrderCount30d,
                (SELECT COALESCE(SUM(total_amount), 0) FROM orders
                  WHERE created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days'
                    AND status <> 'Cancelled') AS Gmv30d,
                (SELECT COALESCE(SUM(fee_amount), 0) FROM tenant_fee_ledger
                  WHERE period_end >= (CURRENT_DATE - INTERVAL '30 days')) AS PlatformFeeAccrued30d,
                (SELECT COUNT(*)::int FROM platform_support_tickets
                  WHERE status IN ('Open', 'InProgress')) AS OpenTicketCount,
                (SELECT COUNT(*)::int FROM store_domains WHERE tls_status = 'Pending') AS PendingTlsDomainCount,
                (SELECT COUNT(*)::int FROM platform_invoices
                  WHERE status IN ('Pending', 'Open', 'Unpaid')) AS UnpaidInvoiceCount
        ");

        overview.TopTenantsByGmv = (await _db.QueryAsync<PlatformTenantRevenueRow>(@"
            SELECT t.id AS TenantId,
                   t.name AS TenantName,
                   s.name AS StoreName,
                   pl.name AS PlanName,
                   COALESCE(SUM(o.total_amount), 0) AS Gmv30d,
                   COUNT(o.id)::int AS OrderCount30d,
                   COALESCE((
                       SELECT SUM(fl.fee_amount) FROM tenant_fee_ledger fl
                       WHERE fl.tenant_id = t.id
                         AND fl.period_end >= (CURRENT_DATE - INTERVAL '30 days')
                   ), 0) AS FeeAccrued30d
            FROM tenants t
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = t.id ORDER BY created_at LIMIT 1
            ) s ON TRUE
            LEFT JOIN tenant_subscriptions sub ON sub.tenant_id = t.id
            LEFT JOIN platform_plans pl ON pl.id = sub.plan_id
            LEFT JOIN orders o ON o.tenant_id = t.id
              AND o.created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days'
              AND o.status <> 'Cancelled'
            GROUP BY t.id, t.name, s.name, pl.name
            ORDER BY Gmv30d DESC
            LIMIT 8")).ToList();

        overview.NearLimitTenantCount = await _db.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*)::int FROM (
              SELECT t.id,
                     (SELECT COUNT(*)::int FROM products p WHERE p.tenant_id = t.id AND COALESCE(p.is_active, TRUE)) AS used,
                     (SELECT e.limit_value FROM platform_plan_entitlements e
                       WHERE e.plan_id = COALESCE(sub.plan_id, 'starter') AND e.feature_key = 'max_products' LIMIT 1) AS lim
              FROM tenants t
              LEFT JOIN tenant_subscriptions sub ON sub.tenant_id = t.id
            ) x
            WHERE lim IS NOT NULL AND lim > 0 AND used >= CEIL(lim * 0.8)");

        overview.OnboardingFunnel = (await _db.QueryAsync<PlatformOnboardingFunnelStep>(@"
            SELECT COALESCE(NULLIF(p.step, ''), 'Unknown') AS Step, COUNT(*)::int AS Count
            FROM tenants t
            LEFT JOIN onboarding_progress p ON p.tenant_id = t.id
            WHERE t.status <> 'Suspended'
            GROUP BY COALESCE(NULLIF(p.step, ''), 'Unknown')
            ORDER BY Count DESC")).ToList();

        try
        {
            overview.RecentAudit = (await _db.QueryAsync<PlatformAuditLogSnippet>(@"
                SELECT a.id AS Id, a.action AS Action, a.entity_type AS EntityType,
                       a.entity_id AS EntityId, u.email AS ActorEmail, a.created_at AS CreatedAt
                FROM platform_audit_logs a
                LEFT JOIN users u ON u.id = a.actor_user_id
                ORDER BY a.created_at DESC
                LIMIT 3")).ToList();
        }
        catch
        {
            overview.RecentAudit = new List<PlatformAuditLogSnippet>();
        }

        return overview;
    }

    public async Task<PlatformHealthResponse> GetHealthAsync()
    {
        var checks = new List<PlatformHealthCheck>();

        try
        {
            var one = await _db.ExecuteScalarAsync<int>("SELECT 1");
            checks.Add(new PlatformHealthCheck
            {
                Name = "Postgres",
                Status = one == 1 ? "ok" : "error",
                Detail = one == 1 ? "Connected" : "Unexpected response"
            });
        }
        catch (Exception ex)
        {
            checks.Add(new PlatformHealthCheck { Name = "Postgres", Status = "error", Detail = ex.Message });
        }

        try
        {
            var db = _redis.GetDatabase();
            var latency = await db.PingAsync();
            checks.Add(new PlatformHealthCheck
            {
                Name = "Redis",
                Status = "ok",
                Detail = $"Ping {latency.TotalMilliseconds:0}ms"
            });
        }
        catch (Exception ex)
        {
            checks.Add(new PlatformHealthCheck { Name = "Redis", Status = "error", Detail = ex.Message });
        }

        var emailOk = !string.IsNullOrWhiteSpace(await _settings.GetAsync(PlatformSettingsService.EmailResendApiKey));
        checks.Add(new PlatformHealthCheck
        {
            Name = "Email (Resend)",
            Status = emailOk ? "ok" : "warn",
            Detail = emailOk ? "API key configured" : "No Resend API key — invites/dunning may fail"
        });

        var gatewayCount = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*)::int FROM payment_gateway_configs WHERE is_active = TRUE");
        checks.Add(new PlatformHealthCheck
        {
            Name = "Payment gateways",
            Status = gatewayCount > 0 ? "ok" : "warn",
            Detail = gatewayCount > 0 ? $"{gatewayCount} active config(s)" : "No active gateway configured"
        });

        var maintenance = await _settings.GetBoolAsync(PlatformSettingsService.MaintenanceMode);
        checks.Add(new PlatformHealthCheck
        {
            Name = "Maintenance mode",
            Status = maintenance ? "warn" : "ok",
            Detail = maintenance ? "ON — storefronts show maintenance banner" : "Off"
        });

        var overall = checks.Any(c => c.Status == "error")
            ? "error"
            : checks.Any(c => c.Status == "warn") ? "warn" : "ok";

        return new PlatformHealthResponse
        {
            Overall = overall,
            CheckedAt = DateTime.UtcNow,
            Checks = checks
        };
    }

    private const string TenantNoteSelectSql = @"
            SELECT n.id AS Id, n.tenant_id AS TenantId, n.body AS Body,
                   n.author_user_id AS AuthorUserId, u.email AS AuthorEmail,
                   n.created_at AS CreatedAt, n.updated_at AS UpdatedAt
            FROM tenant_ops_notes n
            LEFT JOIN users u ON u.id = n.author_user_id";

    public async Task<List<PlatformTenantNoteResponse>> ListTenantNotesAsync(Guid tenantId)
    {
        var rows = await _db.QueryAsync<PlatformTenantNoteResponse>(
            TenantNoteSelectSql + @"
            WHERE n.tenant_id = @TenantId
            ORDER BY n.created_at DESC
            LIMIT 100",
            new { TenantId = tenantId });
        return rows.ToList();
    }

    public async Task<(bool Success, PlatformTenantNoteResponse? Note, string? Error)> AddTenantNoteAsync(
        Guid tenantId,
        string body,
        Guid actorUserId)
    {
        var text = NormalizeNoteBody(body);
        if (text == null)
        {
            return (false, null, "Note must be at least 2 characters.");
        }

        var exists = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM tenants WHERE id = @Id", new { Id = tenantId });
        if (exists == 0)
        {
            return (false, null, "Tenant not found.");
        }

        var id = Guid.NewGuid();
        await _db.ExecuteAsync(@"
            INSERT INTO tenant_ops_notes (id, tenant_id, author_user_id, body, created_at)
            VALUES (@Id, @TenantId, @Author, @Body, CURRENT_TIMESTAMP)",
            new { Id = id, TenantId = tenantId, Author = actorUserId == Guid.Empty ? (Guid?)null : actorUserId, Body = text });

        _audit.LogPlatformAction(actorUserId, "AddTenantNote", "Tenant", tenantId.ToString(), new { noteId = id });

        var note = await _db.QueryFirstAsync<PlatformTenantNoteResponse>(
            TenantNoteSelectSql + " WHERE n.id = @Id",
            new { Id = id });

        return (true, note, null);
    }

    public async Task<(bool Success, PlatformTenantNoteResponse? Note, string? Error)> UpdateTenantNoteAsync(
        Guid tenantId,
        Guid noteId,
        string body,
        Guid actorUserId)
    {
        var text = NormalizeNoteBody(body);
        if (text == null)
        {
            return (false, null, "Note must be at least 2 characters.");
        }

        var updated = await _db.ExecuteAsync(@"
            UPDATE tenant_ops_notes
            SET body = @Body, updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = noteId, TenantId = tenantId, Body = text });

        if (updated == 0)
        {
            return (false, null, "Note not found.");
        }

        _audit.LogPlatformAction(actorUserId, "UpdateTenantNote", "Tenant", tenantId.ToString(),
            new { noteId });

        var note = await _db.QueryFirstAsync<PlatformTenantNoteResponse>(
            TenantNoteSelectSql + " WHERE n.id = @Id",
            new { Id = noteId });

        return (true, note, null);
    }

    public async Task<(bool Success, string? Error)> DeleteTenantNoteAsync(
        Guid tenantId,
        Guid noteId,
        Guid actorUserId)
    {
        var deleted = await _db.ExecuteAsync(@"
            DELETE FROM tenant_ops_notes WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = noteId, TenantId = tenantId });

        if (deleted == 0)
        {
            return (false, "Note not found.");
        }

        _audit.LogPlatformAction(actorUserId, "DeleteTenantNote", "Tenant", tenantId.ToString(),
            new { noteId });
        return (true, null);
    }

    private static string? NormalizeNoteBody(string? body)
    {
        var text = (body ?? "").Trim();
        if (text.Length < 2) return null;
        return text.Length > 4000 ? text[..4000] : text;
    }

    public async Task<PlatformRevenueResponse> GetRevenueAsync()
    {
        var revenue = await _db.QuerySingleAsync<PlatformRevenueResponse>(@"
            SELECT
                (SELECT COALESCE(SUM(total_amount), 0) FROM orders
                  WHERE created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days'
                    AND status <> 'Cancelled') AS Gmv30d,
                (SELECT COALESCE(SUM(total_amount), 0) FROM orders
                  WHERE status <> 'Cancelled') AS GmvAllTime,
                (SELECT COUNT(*)::int FROM orders
                  WHERE created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days'
                    AND status <> 'Cancelled') AS OrderCount30d,
                (SELECT COUNT(*)::int FROM orders WHERE status <> 'Cancelled') AS OrderCountAllTime,
                (SELECT COALESCE(SUM(pl.monthly_price), 0)
                   FROM tenant_subscriptions sub
                   JOIN platform_plans pl ON pl.id = sub.plan_id
                  WHERE sub.status = 'Active') AS SubscriptionMrr,
                (SELECT COALESCE(SUM(fee_amount), 0) FROM tenant_fee_ledger
                  WHERE period_end >= (CURRENT_DATE - INTERVAL '30 days')) AS PlatformFeeAccrued30d,
                'INR' AS Currency
        ");

        revenue.DailyGmv = (await _db.QueryAsync<PlatformDailyRevenuePoint>(@"
            SELECT date_trunc('day', created_at) AS Day,
                   COALESCE(SUM(total_amount), 0) AS Gmv,
                   COUNT(*)::int AS OrderCount
            FROM orders
            WHERE created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days'
              AND status <> 'Cancelled'
            GROUP BY 1
            ORDER BY 1")).ToList();

        revenue.ByTenant = (await _db.QueryAsync<PlatformTenantRevenueRow>(@"
            SELECT t.id AS TenantId,
                   t.name AS TenantName,
                   s.name AS StoreName,
                   pl.name AS PlanName,
                   COALESCE(SUM(o.total_amount), 0) AS Gmv30d,
                   COUNT(o.id)::int AS OrderCount30d,
                   COALESCE((
                       SELECT SUM(fl.fee_amount) FROM tenant_fee_ledger fl
                       WHERE fl.tenant_id = t.id
                         AND fl.period_end >= (CURRENT_DATE - INTERVAL '30 days')
                   ), 0) AS FeeAccrued30d
            FROM tenants t
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = t.id ORDER BY created_at LIMIT 1
            ) s ON TRUE
            LEFT JOIN tenant_subscriptions sub ON sub.tenant_id = t.id
            LEFT JOIN platform_plans pl ON pl.id = sub.plan_id
            LEFT JOIN orders o ON o.tenant_id = t.id
              AND o.created_at >= CURRENT_TIMESTAMP - INTERVAL '30 days'
              AND o.status <> 'Cancelled'
            GROUP BY t.id, t.name, s.name, pl.name
            HAVING COUNT(o.id) > 0 OR COALESCE((
                       SELECT SUM(fl.fee_amount) FROM tenant_fee_ledger fl
                       WHERE fl.tenant_id = t.id
                         AND fl.period_end >= (CURRENT_DATE - INTERVAL '30 days')
                   ), 0) > 0
            ORDER BY Gmv30d DESC")).ToList();

        return revenue;
    }

    public async Task<List<PlatformSupportTicketResponse>> ListSupportTicketsAsync(Guid? tenantId = null, string? status = null)
    {
        var sql = @"
            SELECT tk.id AS Id, tk.tenant_id AS TenantId, t.name AS TenantName, s.name AS StoreName,
                   tk.subject AS Subject, tk.body AS Body, tk.status AS Status, tk.priority AS Priority,
                   tk.requester_email AS RequesterEmail, tk.resolution_note AS ResolutionNote,
                   tk.created_at AS CreatedAt, tk.updated_at AS UpdatedAt
            FROM platform_support_tickets tk
            JOIN tenants t ON t.id = tk.tenant_id
            LEFT JOIN LATERAL (
                SELECT name FROM stores WHERE tenant_id = t.id ORDER BY created_at LIMIT 1
            ) s ON TRUE
            WHERE (@TenantId IS NULL OR tk.tenant_id = @TenantId)
              AND (@Status IS NULL OR tk.status = @Status)
            ORDER BY
              CASE tk.priority WHEN 'Urgent' THEN 0 WHEN 'High' THEN 1 WHEN 'Normal' THEN 2 ELSE 3 END,
              tk.created_at DESC";

        var rows = await _db.QueryAsync<PlatformSupportTicketResponse>(sql, new
        {
            TenantId = tenantId,
            Status = string.IsNullOrWhiteSpace(status) ? null : status.Trim()
        });
        return rows.ToList();
    }

    public async Task<(bool Success, PlatformSupportTicketResponse? Ticket, string? Error)> CreateSupportTicketAsync(
        CreatePlatformSupportTicketRequest request,
        Guid actorUserId)
    {
        var priority = NormalizePriority(request.Priority);
        var subject = request.Subject?.Trim() ?? string.Empty;
        if (subject.Length == 0) return (false, null, "Subject is required.");

        var tenantExists = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM tenants WHERE id = @Id", new { Id = request.TenantId });
        if (tenantExists == 0) return (false, null, "Tenant not found.");

        var id = Guid.NewGuid();
        await _db.ExecuteAsync(@"
            INSERT INTO platform_support_tickets
                (id, tenant_id, subject, body, status, priority, requester_email, created_by_user_id, created_at)
            VALUES
                (@Id, @TenantId, @Subject, @Body, 'Open', @Priority, @RequesterEmail, @ActorId, CURRENT_TIMESTAMP)",
            new
            {
                Id = id,
                request.TenantId,
                Subject = subject,
                Body = request.Body?.Trim() ?? string.Empty,
                Priority = priority,
                RequesterEmail = string.IsNullOrWhiteSpace(request.RequesterEmail)
                    ? null
                    : request.RequesterEmail.Trim().ToLowerInvariant(),
                ActorId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId
            });

        _audit.LogPlatformAction(actorUserId, "CreateSupportTicket", "SupportTicket", id.ToString(), new
        {
            request.TenantId,
            subject
        });

        var ticket = (await ListSupportTicketsAsync(request.TenantId)).FirstOrDefault(t => t.Id == id);
        return (true, ticket, null);
    }

    public async Task<(bool Success, PlatformSupportTicketResponse? Ticket, string? Error)> UpdateSupportTicketAsync(
        Guid ticketId,
        UpdatePlatformSupportTicketRequest request,
        Guid actorUserId)
    {
        var existingTenantId = await _db.QuerySingleOrDefaultAsync<Guid?>(@"
            SELECT tenant_id FROM platform_support_tickets WHERE id = @Id",
            new { Id = ticketId });
        if (existingTenantId == null) return (false, null, "Ticket not found.");

        string? status = null;
        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            status = request.Status.Trim();
            if (status is not ("Open" or "InProgress" or "Resolved" or "Closed"))
                return (false, null, "Status must be Open, InProgress, Resolved, or Closed.");
        }

        string? priority = null;
        if (!string.IsNullOrWhiteSpace(request.Priority))
            priority = NormalizePriority(request.Priority);

        await _db.ExecuteAsync(@"
            UPDATE platform_support_tickets SET
                status = COALESCE(@Status, status),
                priority = COALESCE(@Priority, priority),
                resolution_note = COALESCE(@ResolutionNote, resolution_note),
                updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id",
            new
            {
                Id = ticketId,
                Status = status,
                Priority = priority,
                ResolutionNote = string.IsNullOrWhiteSpace(request.ResolutionNote)
                    ? null
                    : request.ResolutionNote.Trim()
            });

        _audit.LogPlatformAction(actorUserId, "UpdateSupportTicket", "SupportTicket", ticketId.ToString(), new
        {
            status,
            priority
        });

        var ticket = (await ListSupportTicketsAsync(existingTenantId)).FirstOrDefault(t => t.Id == ticketId);
        return (true, ticket, null);
    }

    public async Task<(bool Success, string? Error)> DeleteSupportTicketAsync(Guid ticketId, Guid actorUserId)
    {
        var n = await _db.ExecuteAsync(
            "DELETE FROM platform_support_tickets WHERE id = @Id", new { Id = ticketId });
        if (n == 0) return (false, "Ticket not found.");
        _audit.LogPlatformAction(actorUserId, "DeleteSupportTicket", "SupportTicket", ticketId.ToString());
        return (true, null);
    }

    private static string NormalizePriority(string? priority)
    {
        var p = (priority ?? "Normal").Trim();
        return p is "Low" or "Normal" or "High" or "Urgent" ? p : "Normal";
    }

    private static string NormalizeSlug(string slug) =>
        (slug ?? string.Empty).Trim().ToLowerInvariant().Replace('_', '-');

    private static bool IsValidSlug(string slug) =>
        slug.Length is >= 3 and <= 40 && SlugRegex.IsMatch(slug);
}
