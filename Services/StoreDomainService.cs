using System.Data;
using System.Text.Json;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Utils;

namespace ECommerce.Services;

public class StoreDomainService : IStoreDomainService
{
    private readonly IDbConnection _db;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IAuditLogService _audit;
    private readonly IEntitlementService _entitlements;
    private readonly IPlatformSettingsService _settings;

    public StoreDomainService(
        IDbConnection db,
        IHttpClientFactory httpClientFactory,
        IAuditLogService audit,
        IEntitlementService entitlements,
        IPlatformSettingsService settings)
    {
        _db = db;
        _httpClientFactory = httpClientFactory;
        _audit = audit;
        _entitlements = entitlements;
        _settings = settings;
    }

    public async Task<List<StoreDomainResponse>> ListAsync(Guid userId)
    {
        var tenantId = await GetTenantIdAsync(userId);
        if (tenantId == null)
        {
            return new List<StoreDomainResponse>();
        }

        var rows = await _db.QueryAsync<StoreDomainResponse>(@"
            SELECT id AS Id, tenant_id AS TenantId, hostname AS Hostname, domain_type AS DomainType,
                   verification_status AS VerificationStatus, is_primary AS IsPrimary,
                   status AS Status, verification_token AS VerificationToken,
                   COALESCE(tls_status, 'NotRequired') AS TlsStatus
            FROM store_domains
            WHERE tenant_id = @TenantId
            ORDER BY is_primary DESC, created_at",
            new { TenantId = tenantId });

        return rows.Select(EnrichInstructions).ToList();
    }

    public async Task<List<StoreDomainResponse>> ListAllForPlatformAsync()
    {
        var rows = await _db.QueryAsync<StoreDomainResponse>(@"
            SELECT d.id AS Id, d.tenant_id AS TenantId, t.name AS TenantName,
                   d.hostname AS Hostname, d.domain_type AS DomainType,
                   d.verification_status AS VerificationStatus, d.is_primary AS IsPrimary,
                   d.status AS Status, d.verification_token AS VerificationToken,
                   COALESCE(d.tls_status, 'NotRequired') AS TlsStatus
            FROM store_domains d
            INNER JOIN tenants t ON t.id = d.tenant_id
            ORDER BY
              CASE WHEN COALESCE(d.tls_status, 'NotRequired') = 'Pending' THEN 0 ELSE 1 END,
              d.created_at DESC
            LIMIT 200");
        return rows.Select(EnrichInstructions).ToList();
    }

    public async Task<(bool Success, StoreDomainResponse? Domain, string? Error)> AddAsync(
        Guid userId, AddStoreDomainRequest request)
    {
        var membership = await GetMembershipAsync(userId);
        if (membership == null)
        {
            return (false, null, "No store membership found.");
        }

        var hostname = DomainHostRules.Normalize(request.Hostname);
        if (!DomainHostRules.IsValid(hostname))
        {
            return (false, null, "Enter a valid hostname (e.g. shop.example.com).");
        }

        var exists = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM store_domains WHERE hostname = @Hostname", new { Hostname = hostname });
        if (exists > 0)
        {
            return (false, null, "That hostname is already claimed.");
        }

        var id = Guid.NewGuid();
        var token = $"sp-{id:N}"[..28];
        var domainType = DomainHostRules.IsPlatformLocalHost(hostname)
            ? "PlatformSubdomain"
            : "CustomDomain";

        if (domainType == "CustomDomain")
        {
            try
            {
                var customCount = await _db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*) FROM store_domains
                    WHERE tenant_id = @TenantId AND domain_type = 'CustomDomain'",
                    new { membership.TenantId });
                await _entitlements.EnsureWithinLimitAsync(membership.TenantId, "custom_domain", customCount);
            }
            catch (EntitlementDeniedException ex)
            {
                return (false, null, ex.Message);
            }
        }

        var autoVerify = domainType == "PlatformSubdomain";
        var tlsStatus = autoVerify ? "NotRequired" : "Pending";

        await _db.ExecuteAsync(@"
            INSERT INTO store_domains
                (id, store_id, tenant_id, hostname, domain_type, verification_status, verification_token,
                 is_primary, status, tls_status, verified_at, created_at)
            VALUES
                (@Id, @StoreId, @TenantId, @Hostname, @DomainType, @VerificationStatus, @VerificationToken,
                 @IsPrimary, @Status, @TlsStatus, @VerifiedAt, CURRENT_TIMESTAMP)",
            new
            {
                Id = id,
                membership.StoreId,
                membership.TenantId,
                Hostname = hostname,
                DomainType = domainType,
                VerificationStatus = autoVerify ? "Verified" : "Pending",
                VerificationToken = autoVerify ? null : token,
                IsPrimary = false,
                Status = autoVerify ? "Active" : "Pending",
                TlsStatus = tlsStatus,
                VerifiedAt = autoVerify ? DateTime.UtcNow : (DateTime?)null
            });

        if (request.IsPrimary && autoVerify)
        {
            await SetPrimaryInternalAsync(membership.TenantId, membership.StoreId, id);
        }

        var domain = (await ListAsync(userId)).First(d => d.Id == id);
        return (true, domain, null);
    }

    public async Task<(bool Success, StoreDomainResponse? Domain, string? Error)> VerifyAsync(Guid userId, Guid domainId)
    {
        var membership = await GetMembershipAsync(userId);
        if (membership == null)
        {
            return (false, null, "No store membership found.");
        }

        var domain = await _db.QueryFirstOrDefaultAsync<StoreDomainResponse>(@"
            SELECT id AS Id, tenant_id AS TenantId, hostname AS Hostname, domain_type AS DomainType,
                   verification_status AS VerificationStatus, is_primary AS IsPrimary,
                   status AS Status, verification_token AS VerificationToken,
                   COALESCE(tls_status, 'NotRequired') AS TlsStatus
            FROM store_domains WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = domainId, membership.TenantId });

        if (domain == null)
        {
            return (false, null, "Domain not found.");
        }

        if (string.Equals(domain.VerificationStatus, "Verified", StringComparison.OrdinalIgnoreCase)
            && string.Equals(domain.Status, "Active", StringComparison.OrdinalIgnoreCase))
        {
            return (true, EnrichInstructions(domain), null);
        }

        if (string.Equals(domain.DomainType, "PlatformSubdomain", StringComparison.OrdinalIgnoreCase)
            || DomainHostRules.IsPlatformLocalHost(domain.Hostname))
        {
            await MarkVerifiedAsync(domain.Id, membership.TenantId, tlsStatus: "NotRequired");
            domain.VerificationStatus = "Verified";
            domain.Status = "Active";
            domain.TlsStatus = "NotRequired";
            domain.VerificationToken = null;
            return (true, EnrichInstructions(domain), null);
        }

        if (string.IsNullOrWhiteSpace(domain.VerificationToken))
        {
            return (false, null, "Verification token missing. Remove and re-add this domain.");
        }

        var challengeHost = DomainHostRules.ChallengeHost(domain.Hostname);
        var found = await DnsTxtContainsAsync(challengeHost, domain.VerificationToken);
        if (!found)
        {
            found = await DnsTxtContainsAsync(domain.Hostname, domain.VerificationToken);
        }

        if (!found)
        {
            return (false, null,
                $"DNS TXT record not found. Add TXT on {challengeHost} (or {domain.Hostname}) with value {domain.VerificationToken}, wait for propagation, then retry.");
        }

        await MarkVerifiedAsync(domain.Id, membership.TenantId, tlsStatus: "Pending");
        domain.VerificationStatus = "Verified";
        domain.Status = "Active";
        domain.TlsStatus = "Pending";
        domain.VerificationToken = null;
        return (true, EnrichInstructions(domain), null);
    }

    public async Task<(bool Success, string? Error)> SetPrimaryAsync(Guid userId, Guid domainId)
    {
        var membership = await GetMembershipAsync(userId);
        if (membership == null)
        {
            return (false, "No store membership found.");
        }

        var ok = await _db.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*) FROM store_domains
            WHERE id = @Id AND tenant_id = @TenantId AND status = 'Active' AND verification_status = 'Verified'",
            new { Id = domainId, membership.TenantId });
        if (ok == 0)
        {
            return (false, "Domain must be active and verified before it can be primary.");
        }

        await SetPrimaryInternalAsync(membership.TenantId, membership.StoreId, domainId);
        return (true, null);
    }

    public async Task<(bool Success, StoreDomainResponse? Domain, string? Error)> MarkTlsReadyAsync(
        Guid userId, Guid domainId, bool isPlatformAdmin = false)
    {
        StoreDomainResponse? domain;
        if (isPlatformAdmin)
        {
            domain = await _db.QueryFirstOrDefaultAsync<StoreDomainResponse>(@"
                SELECT id AS Id, tenant_id AS TenantId, hostname AS Hostname, domain_type AS DomainType,
                       verification_status AS VerificationStatus, is_primary AS IsPrimary,
                       status AS Status, verification_token AS VerificationToken,
                       COALESCE(tls_status, 'NotRequired') AS TlsStatus
                FROM store_domains WHERE id = @Id",
                new { Id = domainId });
        }
        else
        {
            var membership = await GetMembershipAsync(userId);
            if (membership == null)
            {
                return (false, null, "No store membership found.");
            }

            domain = await _db.QueryFirstOrDefaultAsync<StoreDomainResponse>(@"
                SELECT id AS Id, tenant_id AS TenantId, hostname AS Hostname, domain_type AS DomainType,
                       verification_status AS VerificationStatus, is_primary AS IsPrimary,
                       status AS Status, verification_token AS VerificationToken,
                       COALESCE(tls_status, 'NotRequired') AS TlsStatus
                FROM store_domains WHERE id = @Id AND tenant_id = @TenantId",
                new { Id = domainId, membership.TenantId });
        }

        if (domain == null)
        {
            return (false, null, "Domain not found.");
        }

        if (!string.Equals(domain.VerificationStatus, "Verified", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(domain.Status, "Active", StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, "Verify DNS ownership before marking TLS ready.");
        }

        if (string.Equals(domain.TlsStatus, "NotRequired", StringComparison.OrdinalIgnoreCase))
        {
            return (true, EnrichInstructions(domain), null);
        }

        await _db.ExecuteAsync(@"
            UPDATE store_domains
            SET tls_status = 'Ready', updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id",
            new { Id = domain.Id });

        _audit.LogPlatformAction(userId, "MarkTlsReady", "StoreDomain", domain.Id.ToString(), new { domain.Hostname });
        domain.TlsStatus = "Ready";
        return (true, EnrichInstructions(domain), null);
    }

    public async Task<(bool Success, string? Error)> DeleteAsync(
        Guid userId, Guid domainId, bool isPlatformAdmin = false)
    {
        StoreDomainResponse? domain;
        if (isPlatformAdmin)
        {
            domain = await _db.QueryFirstOrDefaultAsync<StoreDomainResponse>(@"
                SELECT id AS Id, tenant_id AS TenantId, hostname AS Hostname, domain_type AS DomainType,
                       verification_status AS VerificationStatus, is_primary AS IsPrimary,
                       status AS Status, COALESCE(tls_status, 'NotRequired') AS TlsStatus
                FROM store_domains WHERE id = @Id",
                new { Id = domainId });
        }
        else
        {
            var membership = await GetMembershipAsync(userId);
            if (membership == null) return (false, "No store membership found.");

            domain = await _db.QueryFirstOrDefaultAsync<StoreDomainResponse>(@"
                SELECT id AS Id, tenant_id AS TenantId, hostname AS Hostname, domain_type AS DomainType,
                       verification_status AS VerificationStatus, is_primary AS IsPrimary,
                       status AS Status, COALESCE(tls_status, 'NotRequired') AS TlsStatus
                FROM store_domains WHERE id = @Id AND tenant_id = @TenantId",
                new { Id = domainId, membership.TenantId });
        }

        if (domain == null) return (false, "Domain not found.");

        if (string.Equals(domain.DomainType, "PlatformSubdomain", StringComparison.OrdinalIgnoreCase)
            && domain.IsPrimary)
        {
            return (false, "Cannot delete the primary platform subdomain. Add another primary first.");
        }

        var deleted = await _db.ExecuteAsync("DELETE FROM store_domains WHERE id = @Id", new { Id = domain.Id });
        if (deleted == 0) return (false, "Domain not found.");

        _audit.LogPlatformAction(userId, "DeleteDomain", "StoreDomain", domain.Id.ToString(), new
        {
            domain.Hostname,
            domain.TenantId,
            isPlatformAdmin
        });
        return (true, null);
    }

    public async Task<(bool Success, StoreDomainResponse? Domain, string? Error)> RecheckForPlatformAsync(
        Guid actorUserId, Guid domainId)
    {
        var domain = await _db.QueryFirstOrDefaultAsync<StoreDomainResponse>(@"
            SELECT id AS Id, tenant_id AS TenantId, hostname AS Hostname, domain_type AS DomainType,
                   verification_status AS VerificationStatus, is_primary AS IsPrimary,
                   status AS Status, verification_token AS VerificationToken,
                   COALESCE(tls_status, 'NotRequired') AS TlsStatus
            FROM store_domains WHERE id = @Id",
            new { Id = domainId });

        if (domain == null)
        {
            return (false, null, "Domain not found.");
        }

        if (!string.Equals(domain.VerificationStatus, "Verified", StringComparison.OrdinalIgnoreCase))
        {
            var (ok, verified, error) = await TryVerifyDomainRecordAsync(domain);
            if (!ok || verified == null)
            {
                return (false, EnrichInstructions(domain), error);
            }

            domain = verified;
            _audit.LogPlatformAction(actorUserId, "RecheckDomainDns", "StoreDomain", domain.Id.ToString(),
                new { domain.Hostname, domain.VerificationStatus, domain.TlsStatus });
        }

        if (string.Equals(domain.TlsStatus, "Pending", StringComparison.OrdinalIgnoreCase)
            && await _settings.GetBoolAsync(PlatformSettingsService.TlsAutoMarkReady, defaultValue: true))
        {
            var (tlsOk, tlsDomain, tlsError) = await MarkTlsReadyAsync(actorUserId, domain.Id, isPlatformAdmin: true);
            if (tlsOk && tlsDomain != null)
            {
                return (true, tlsDomain, null);
            }

            return (true, EnrichInstructions(domain), tlsError);
        }

        return (true, EnrichInstructions(domain), null);
    }

    public async Task<int> ProcessPendingDnsAndTlsAsync(CancellationToken cancellationToken = default)
    {
        var pending = (await _db.QueryAsync<StoreDomainResponse>(@"
            SELECT id AS Id, tenant_id AS TenantId, hostname AS Hostname, domain_type AS DomainType,
                   verification_status AS VerificationStatus, is_primary AS IsPrimary,
                   status AS Status, verification_token AS VerificationToken,
                   COALESCE(tls_status, 'NotRequired') AS TlsStatus
            FROM store_domains
            WHERE (verification_status IS NULL OR verification_status <> 'Verified')
               OR COALESCE(tls_status, 'NotRequired') = 'Pending'
            ORDER BY created_at
            LIMIT 50")).ToList();

        var autoTls = await _settings.GetBoolAsync(PlatformSettingsService.TlsAutoMarkReady, defaultValue: true);
        var changed = 0;

        foreach (var domain in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.Equals(domain.VerificationStatus, "Verified", StringComparison.OrdinalIgnoreCase))
            {
                var (ok, verified, _) = await TryVerifyDomainRecordAsync(domain);
                if (ok && verified != null)
                {
                    changed++;
                    domain.VerificationStatus = verified.VerificationStatus;
                    domain.Status = verified.Status;
                    domain.TlsStatus = verified.TlsStatus;
                }
            }

            if (autoTls
                && string.Equals(domain.VerificationStatus, "Verified", StringComparison.OrdinalIgnoreCase)
                && string.Equals(domain.TlsStatus, "Pending", StringComparison.OrdinalIgnoreCase))
            {
                var (tlsOk, _, _) = await MarkTlsReadyAsync(Guid.Empty, domain.Id, isPlatformAdmin: true);
                if (tlsOk) changed++;
            }
        }

        return changed;
    }

    private async Task<(bool Success, StoreDomainResponse? Domain, string? Error)> TryVerifyDomainRecordAsync(
        StoreDomainResponse domain)
    {
        if (string.Equals(domain.DomainType, "PlatformSubdomain", StringComparison.OrdinalIgnoreCase)
            || DomainHostRules.IsPlatformLocalHost(domain.Hostname))
        {
            await MarkVerifiedAsync(domain.Id, domain.TenantId ?? Guid.Empty, tlsStatus: "NotRequired");
            domain.VerificationStatus = "Verified";
            domain.Status = "Active";
            domain.TlsStatus = "NotRequired";
            domain.VerificationToken = null;
            return (true, EnrichInstructions(domain), null);
        }

        if (string.IsNullOrWhiteSpace(domain.VerificationToken))
        {
            return (false, null, "Verification token missing. Remove and re-add this domain.");
        }

        if (domain.TenantId == null || domain.TenantId == Guid.Empty)
        {
            return (false, null, "Domain tenant missing.");
        }

        var challengeHost = DomainHostRules.ChallengeHost(domain.Hostname);
        var found = await DnsTxtContainsAsync(challengeHost, domain.VerificationToken);
        if (!found)
        {
            found = await DnsTxtContainsAsync(domain.Hostname, domain.VerificationToken);
        }

        if (!found)
        {
            return (false, null,
                $"DNS TXT record not found. Add TXT on {challengeHost} (or {domain.Hostname}) with value {domain.VerificationToken}, wait for propagation, then retry.");
        }

        await MarkVerifiedAsync(domain.Id, domain.TenantId.Value, tlsStatus: "Pending");
        domain.VerificationStatus = "Verified";
        domain.Status = "Active";
        domain.TlsStatus = "Pending";
        domain.VerificationToken = null;
        return (true, EnrichInstructions(domain), null);
    }

    private static StoreDomainResponse EnrichInstructions(StoreDomainResponse d)
    {
        if (!string.Equals(d.VerificationStatus, "Verified", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(d.VerificationToken))
        {
            var challenge = DomainHostRules.ChallengeHost(d.Hostname);
            d.DnsInstructions =
                $"Add TXT record on {challenge} (or {d.Hostname}) with value {d.VerificationToken}, then Verify.";
        }

        if (string.Equals(d.TlsStatus, "Pending", StringComparison.OrdinalIgnoreCase))
        {
            d.TlsInstructions =
                $"Point A/CNAME to your storefront host, add {d.Hostname} in the TLS provider (Vercel/Cloudflare/etc), confirm https://{d.Hostname} loads, then Mark TLS ready. See docs/CUSTOM_DOMAIN_TLS.md.";
        }

        return d;
    }

    private async Task MarkVerifiedAsync(Guid domainId, Guid tenantId, string tlsStatus)
    {
        await _db.ExecuteAsync(@"
            UPDATE store_domains
            SET verification_status = 'Verified',
                status = 'Active',
                verification_token = NULL,
                tls_status = @TlsStatus,
                verified_at = CURRENT_TIMESTAMP,
                updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = domainId, TenantId = tenantId, TlsStatus = tlsStatus });
    }

    private async Task SetPrimaryInternalAsync(Guid tenantId, Guid storeId, Guid domainId)
    {
        await _db.ExecuteAsync(@"
            UPDATE store_domains SET is_primary = FALSE, updated_at = CURRENT_TIMESTAMP
            WHERE store_id = @StoreId AND tenant_id = @TenantId;
            UPDATE store_domains SET is_primary = TRUE, updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND store_id = @StoreId AND tenant_id = @TenantId;",
            new { StoreId = storeId, TenantId = tenantId, Id = domainId });
    }

    private async Task<bool> DnsTxtContainsAsync(string hostname, string expectedToken)
    {
        try
        {
            var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/dns-json");
            var url = $"https://cloudflare-dns.com/dns-query?name={Uri.EscapeDataString(hostname)}&type=TXT";
            using var response = await client.GetAsync(url);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            await using var stream = await response.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            if (!doc.RootElement.TryGetProperty("Answer", out var answers)
                || answers.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var answer in answers.EnumerateArray())
            {
                if (!answer.TryGetProperty("data", out var dataProp))
                {
                    continue;
                }

                var data = dataProp.GetString()?.Trim().Trim('"') ?? "";
                if (data.Contains(expectedToken, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private async Task<Guid?> GetTenantIdAsync(Guid userId) =>
        await _db.ExecuteScalarAsync<Guid?>(@"
            SELECT tenant_id FROM tenant_memberships
            WHERE user_id = @UserId AND status = 'Active' LIMIT 1",
            new { UserId = userId });

    private async Task<MembershipRow?> GetMembershipAsync(Guid userId) =>
        await _db.QueryFirstOrDefaultAsync<MembershipRow>(@"
            SELECT m.tenant_id AS TenantId, s.id AS StoreId
            FROM tenant_memberships m
            INNER JOIN stores s ON s.tenant_id = m.tenant_id
            WHERE m.user_id = @UserId AND m.status = 'Active'
            ORDER BY m.created_at LIMIT 1",
            new { UserId = userId });

    private sealed class MembershipRow
    {
        public Guid TenantId { get; set; }
        public Guid StoreId { get; set; }
    }
}
