using System.Data;
using System.Security.Cryptography;
using System.Text;
using Dapper;

namespace ECommerce.Services;

public class TeamService : ITeamService
{
    private const int InviteDaysValid = 7;
    private readonly IDbConnection _db;
    private readonly IEmailService _email;
    private readonly IConfiguration _configuration;
    private readonly IEntitlementService _entitlements;
    private readonly byte[] _tokenPepper;

    public TeamService(
        IDbConnection db,
        IEmailService email,
        IConfiguration configuration,
        IEntitlementService entitlements)
    {
        _db = db;
        _email = email;
        _configuration = configuration;
        _entitlements = entitlements;
        var key = configuration["Jwt:Key"] ?? "storepilot-invite-pepper-min-32-chars!!";
        _tokenPepper = Encoding.UTF8.GetBytes(key);
    }

    public async Task<(bool Ok, CreateTeamInviteResult? Invite, string? Error)> CreateInviteAsync(
        Guid tenantId,
        string email,
        string role,
        Guid invitedByUserId)
    {
        var normalizedEmail = NormalizeEmail(email);
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return (false, null, "Email is required.");
        }

        var normalizedRole = NormalizeOperatorRole(role);
        if (normalizedRole == null)
        {
            return (false, null, "Role must be Owner or Admin.");
        }

        var existingMember = await _db.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*) FROM tenant_memberships m
            INNER JOIN users u ON u.id = m.user_id
            WHERE m.tenant_id = @TenantId AND lower(u.email) = @Email AND m.status = 'Active'",
            new { TenantId = tenantId, Email = normalizedEmail });
        if (existingMember > 0)
        {
            return (false, null, "That user is already a team member.");
        }

        var seatError = await EnsureSeatAvailableAsync(tenantId);
        if (seatError != null)
        {
            return (false, null, seatError);
        }

        var pending = await _db.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*) FROM tenant_invites
            WHERE tenant_id = @TenantId AND lower(email) = @Email AND status = 'Pending' AND expires_at > CURRENT_TIMESTAMP",
            new { TenantId = tenantId, Email = normalizedEmail });
        if (pending > 0)
        {
            return (false, null, "A pending invite already exists for that email.");
        }

        var plainToken = GenerateInviteToken();
        var tokenHash = HashInviteToken(plainToken);
        var inviteId = Guid.NewGuid();
        var expiresAt = DateTime.UtcNow.AddDays(InviteDaysValid);
        var frontend = FrontendBaseUrl();
        var inviteLink = $"{frontend}/invite/{plainToken}";

        await _db.ExecuteAsync(@"
            INSERT INTO tenant_invites (id, tenant_id, email, role, token_hash, status, expires_at, invited_by, created_at)
            VALUES (@Id, @TenantId, @Email, @Role, @TokenHash, 'Pending', @ExpiresAt, @InvitedBy, CURRENT_TIMESTAMP)",
            new
            {
                Id = inviteId,
                TenantId = tenantId,
                Email = normalizedEmail,
                Role = normalizedRole,
                TokenHash = tokenHash,
                ExpiresAt = expiresAt,
                InvitedBy = invitedByUserId
            });

        var emailSent = false;
        if (!string.IsNullOrWhiteSpace(_configuration["Email:ResendApiKey"]))
        {
            var isOwner = string.Equals(normalizedRole, "Owner", StringComparison.OrdinalIgnoreCase);
            var subject = isOwner
                ? "Finish setting up your store on StorePilot"
                : "You're invited to join the store team";
            var body = isOwner
                ? $"You're invited as the store owner.\n\n1. Open this link and sign in (or register) with {normalizedEmail}\n2. Complete onboarding (branding, domains, publish)\n\n{inviteLink}\n\nThis link expires in {InviteDaysValid} days."
                : $"You have been invited to join a store team as {normalizedRole}.\n\nAccept your invite:\n{inviteLink}\n\nThis link expires in {InviteDaysValid} days.";
            await _email.SendEmailAsync(normalizedEmail, subject, body);
            emailSent = true;
        }

        var row = await _db.QueryFirstAsync<TeamInviteRow>(@"
            SELECT id AS Id, email AS Email, role AS Role, status AS Status,
                   expires_at AS ExpiresAt, created_at AS CreatedAt, accepted_at AS AcceptedAt
            FROM tenant_invites WHERE id = @Id",
            new { Id = inviteId });

        var result = new CreateTeamInviteResult
        {
            Id = row.Id,
            Email = row.Email,
            Role = row.Role,
            Status = row.Status,
            ExpiresAt = row.ExpiresAt,
            CreatedAt = row.CreatedAt,
            PlainToken = plainToken,
            InviteLink = inviteLink,
            EmailSent = emailSent
        };

        return (true, result, null);
    }

    public async Task<IReadOnlyList<TeamInviteRow>> ListInvitesAsync(Guid tenantId)
    {
        var rows = await _db.QueryAsync<TeamInviteRow>(@"
            SELECT id AS Id, email AS Email, role AS Role, status AS Status,
                   expires_at AS ExpiresAt, created_at AS CreatedAt, accepted_at AS AcceptedAt
            FROM tenant_invites
            WHERE tenant_id = @TenantId
            ORDER BY created_at DESC
            LIMIT 100",
            new { TenantId = tenantId });
        return rows.ToList();
    }

    public async Task<(bool Ok, string? Error)> RevokeInviteAsync(Guid tenantId, Guid inviteId)
    {
        var updated = await _db.ExecuteAsync(@"
            UPDATE tenant_invites
            SET status = 'Revoked'
            WHERE id = @Id AND tenant_id = @TenantId AND status = 'Pending'",
            new { Id = inviteId, TenantId = tenantId });
        return updated > 0 ? (true, null) : (false, "Invite not found or already finalized.");
    }

    public async Task<IReadOnlyList<TeamMemberRow>> ListMembersAsync(Guid tenantId)
    {
        var rows = await _db.QueryAsync<TeamMemberRow>(@"
            SELECT u.id AS UserId, u.email AS Email, u.name AS Name, m.role AS Role, m.status AS Status, m.created_at AS CreatedAt
            FROM tenant_memberships m
            INNER JOIN users u ON u.id = m.user_id
            WHERE m.tenant_id = @TenantId
              AND m.status = 'Active'
              AND lower(m.role) IN ('owner', 'admin')
            ORDER BY m.created_at",
            new { TenantId = tenantId });
        return rows.ToList();
    }

    public async Task<(bool Ok, string? Error)> RemoveMemberAsync(Guid tenantId, Guid userId, Guid actingUserId)
    {
        if (userId == actingUserId)
        {
            return (false, "You cannot remove yourself. Transfer ownership first.");
        }

        var target = await _db.QueryFirstOrDefaultAsync<(string Role, string Status)>(@"
            SELECT role AS Role, status AS Status FROM tenant_memberships
            WHERE tenant_id = @TenantId AND user_id = @UserId",
            new { TenantId = tenantId, UserId = userId });
        if (target.Status != "Active")
        {
            return (false, "Member not found.");
        }

        if (IsOwnerRole(target.Role))
        {
            var ownerCount = await _db.ExecuteScalarAsync<int>(@"
                SELECT COUNT(*) FROM tenant_memberships
                WHERE tenant_id = @TenantId AND status = 'Active' AND lower(role) = 'owner'",
                new { TenantId = tenantId });
            if (ownerCount <= 1)
            {
                return (false, "Cannot remove the last Owner.");
            }
        }

        await _db.ExecuteAsync(@"
            UPDATE tenant_memberships SET status = 'Removed', updated_at = CURRENT_TIMESTAMP
            WHERE tenant_id = @TenantId AND user_id = @UserId",
            new { TenantId = tenantId, UserId = userId });
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> ChangeRoleAsync(Guid tenantId, Guid userId, string role, Guid actingUserId)
    {
        var newRole = NormalizeOperatorRole(role);
        if (newRole == null)
        {
            return (false, "Role must be Owner or Admin.");
        }

        var current = await _db.QueryFirstOrDefaultAsync<string>(@"
            SELECT role FROM tenant_memberships
            WHERE tenant_id = @TenantId AND user_id = @UserId AND status = 'Active'",
            new { TenantId = tenantId, UserId = userId });
        if (current == null)
        {
            return (false, "Member not found.");
        }

        if (IsOwnerRole(current) && !IsOwnerRole(newRole))
        {
            var ownerCount = await _db.ExecuteScalarAsync<int>(@"
                SELECT COUNT(*) FROM tenant_memberships
                WHERE tenant_id = @TenantId AND status = 'Active' AND lower(role) = 'owner'",
                new { TenantId = tenantId });
            if (ownerCount <= 1)
            {
                return (false, "Cannot demote the last Owner.");
            }
        }

        await _db.ExecuteAsync(@"
            UPDATE tenant_memberships SET role = @Role, updated_at = CURRENT_TIMESTAMP
            WHERE tenant_id = @TenantId AND user_id = @UserId AND status = 'Active'",
            new { TenantId = tenantId, UserId = userId, Role = newRole });
        return (true, null);
    }

    public async Task<(bool Ok, AcceptInviteResult? Result, string? Error)> AcceptInviteAsync(
        string token,
        Guid userId,
        string userEmail)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return (false, null, "Invite token is required.");
        }

        var tokenHash = HashInviteToken(token.Trim());
        var invite = await _db.QueryFirstOrDefaultAsync<InviteLookupRow>(@"
            SELECT id AS Id, tenant_id AS TenantId, email AS Email, role AS Role, status AS Status, expires_at AS ExpiresAt
            FROM tenant_invites
            WHERE token_hash = @TokenHash",
            new { TokenHash = tokenHash });

        if (invite == null)
        {
            return (false, null, "Invalid invite link.");
        }

        if (!string.Equals(invite.Status, "Pending", StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, "This invite is no longer active.");
        }

        if (invite.ExpiresAt <= DateTime.UtcNow)
        {
            await _db.ExecuteAsync("UPDATE tenant_invites SET status = 'Expired' WHERE id = @Id", new { invite.Id });
            return (false, null, "This invite has expired.");
        }

        if (!string.Equals(NormalizeEmail(userEmail), NormalizeEmail(invite.Email), StringComparison.Ordinal))
        {
            return (false, null, "Sign in with the email address that received this invite.");
        }

        var existing = await _db.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*) FROM tenant_memberships
            WHERE tenant_id = @TenantId AND user_id = @UserId AND status = 'Active'",
            new { TenantId = invite.TenantId, UserId = userId });
        if (existing > 0)
        {
            await _db.ExecuteAsync(@"
                UPDATE tenant_invites SET status = 'Accepted', accepted_at = CURRENT_TIMESTAMP WHERE id = @Id",
                new { invite.Id });
            return (false, null, "You are already a member of this store.");
        }

        var seatError = await EnsureSeatAvailableAsync(invite.TenantId);
        if (seatError != null)
        {
            return (false, null, seatError);
        }

        var storeId = await _db.ExecuteScalarAsync<Guid?>(@"
            SELECT id FROM stores WHERE tenant_id = @TenantId ORDER BY created_at LIMIT 1",
            new { TenantId = invite.TenantId });
        if (storeId == null || storeId == Guid.Empty)
        {
            return (false, null, "Store not found for this invite.");
        }

        var membershipId = Guid.NewGuid();
        await _db.ExecuteAsync(@"
            INSERT INTO tenant_memberships (id, tenant_id, user_id, role, status, created_at)
            VALUES (@Id, @TenantId, @UserId, @Role, 'Active', CURRENT_TIMESTAMP)
            ON CONFLICT (tenant_id, user_id) DO UPDATE
            SET role = EXCLUDED.role, status = 'Active', updated_at = CURRENT_TIMESTAMP",
            new
            {
                Id = membershipId,
                TenantId = invite.TenantId,
                UserId = userId,
                Role = invite.Role
            });

        await _db.ExecuteAsync(@"
            UPDATE tenant_invites SET status = 'Accepted', accepted_at = CURRENT_TIMESTAMP WHERE id = @Id",
            new { invite.Id });

        return (true, new AcceptInviteResult
        {
            TenantId = invite.TenantId,
            StoreId = storeId.Value,
            Role = invite.Role
        }, null);
    }

    private async Task<string?> EnsureSeatAvailableAsync(Guid tenantId)
    {
        var activeSeats = await _db.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*) FROM tenant_memberships
            WHERE tenant_id = @TenantId AND status = 'Active'",
            new { TenantId = tenantId });
        try
        {
            await _entitlements.EnsureWithinLimitAsync(tenantId, "extra_seats", activeSeats);
            return null;
        }
        catch (EntitlementDeniedException ex)
        {
            return ex.Message;
        }
    }

    private string FrontendBaseUrl() =>
        (_configuration["FrontendUrl"] ?? "http://localhost:3000").TrimEnd('/');

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    private static string? NormalizeOperatorRole(string role)
    {
        var r = role?.Trim() ?? "";
        if (string.Equals(r, "owner", StringComparison.OrdinalIgnoreCase)) return "Owner";
        if (string.Equals(r, "admin", StringComparison.OrdinalIgnoreCase)) return "Admin";
        return null;
    }

    private static bool IsOwnerRole(string role) =>
        string.Equals(role, "Owner", StringComparison.OrdinalIgnoreCase);

    private static string GenerateInviteToken()
    {
        var tokenBytes = new byte[32];
        RandomNumberGenerator.Fill(tokenBytes);
        return Convert.ToBase64String(tokenBytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private string HashInviteToken(string token)
    {
        using var hmac = new HMACSHA256(_tokenPepper);
        var hashBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(token));
        return Convert.ToBase64String(hashBytes);
    }

    private sealed class InviteLookupRow
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
        public string Email { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public DateTime ExpiresAt { get; set; }
    }
}