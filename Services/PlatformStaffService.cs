using System.Data;
using System.Security.Cryptography;
using BCrypt.Net;
using Dapper;
using ECommerce.DTOs;
using Microsoft.Extensions.Configuration;

namespace ECommerce.Services;

public interface IPlatformStaffService
{
    Task<IReadOnlyList<PlatformStaffMemberResponse>> ListAsync();
    Task<(bool Success, PlatformStaffMemberResponse? Member, string? Error)> InviteAsync(
        InvitePlatformStaffRequest request,
        Guid actorUserId);
    Task<(bool Success, string? Error)> DeactivateAsync(Guid userId, Guid actorUserId);
    Task<(bool Success, string? Error)> ReactivateAsync(Guid userId, Guid actorUserId);
}

public class PlatformStaffService : IPlatformStaffService
{
    private readonly IDbConnection _db;
    private readonly IEmailService _email;
    private readonly IAuditLogService _audit;
    private readonly IConfiguration _configuration;

    public PlatformStaffService(
        IDbConnection db,
        IEmailService email,
        IAuditLogService audit,
        IConfiguration configuration)
    {
        _db = db;
        _email = email;
        _audit = audit;
        _configuration = configuration;
    }

    public async Task<IReadOnlyList<PlatformStaffMemberResponse>> ListAsync()
    {
        var rows = await _db.QueryAsync<PlatformStaffMemberResponse>(@"
            SELECT id AS Id, email AS Email, name AS Name,
                   COALESCE(is_active, TRUE) AS IsActive,
                   created_at AS CreatedAt
            FROM users
            WHERE role = 'Admin'
            ORDER BY created_at ASC");
        return rows.ToList();
    }

    public async Task<(bool Success, PlatformStaffMemberResponse? Member, string? Error)> InviteAsync(
        InvitePlatformStaffRequest request,
        Guid actorUserId)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email))
        {
            return (false, null, "Email is required.");
        }

        var name = string.IsNullOrWhiteSpace(request.Name)
            ? email.Split('@')[0]
            : request.Name.Trim();

        var existing = await _db.QueryFirstOrDefaultAsync<ExistingStaffRow>(@"
            SELECT id AS Id, role AS Role, COALESCE(is_active, TRUE) AS IsActive
            FROM users WHERE LOWER(TRIM(email)) = @Email",
            new { Email = email });

        var tempPassword = GenerateTempPassword();
        var hash = BCrypt.Net.BCrypt.HashPassword(tempPassword);
        Guid userId;

        if (existing != null)
        {
            userId = existing.Id;
            await _db.ExecuteAsync(@"
                UPDATE users
                SET role = 'Admin',
                    is_active = TRUE,
                    password = @PasswordHash,
                    name = COALESCE(NULLIF(@Name, ''), name),
                    updated_at = CURRENT_TIMESTAMP
                WHERE id = @Id",
                new { Id = userId, PasswordHash = hash, Name = name });
        }
        else
        {
            userId = Guid.NewGuid();
            await _db.ExecuteAsync(@"
                INSERT INTO users (id, email, name, password, role, is_active, created_at)
                VALUES (@Id, @Email, @Name, @PasswordHash, 'Admin', TRUE, CURRENT_TIMESTAMP)",
                new { Id = userId, Email = email, Name = name, PasswordHash = hash });
        }

        var frontendUrl = (_configuration["Frontend:Url"] ?? "http://localhost:3000").TrimEnd('/');
        var loginUrl = $"{frontendUrl}/login?redirect=%2Fplatform";
        var body = $"""
            You've been invited as a StorePilot platform operator.

            Sign in with:
            Email: {email}
            Temporary password: {tempPassword}

            Login: {loginUrl}

            Change your password after first login (Forgot password if needed).
            """;

        var emailSent = true;
        try
        {
            await _email.SendEmailAsync(email, "StorePilot platform access", body);
        }
        catch
        {
            emailSent = false;
        }

        _audit.LogPlatformAction(actorUserId, "InvitePlatformStaff", "User", userId.ToString(),
            new { email, emailSent });

        var member = await _db.QueryFirstAsync<PlatformStaffMemberResponse>(@"
            SELECT id AS Id, email AS Email, name AS Name,
                   COALESCE(is_active, TRUE) AS IsActive,
                   created_at AS CreatedAt
            FROM users WHERE id = @Id",
            new { Id = userId });

        return (true, member, emailSent ? null : "Staff created but invite email failed to send.");
    }

    public async Task<(bool Success, string? Error)> DeactivateAsync(Guid userId, Guid actorUserId)
    {
        if (userId == actorUserId)
        {
            return (false, "You cannot deactivate your own account.");
        }

        var updated = await _db.ExecuteAsync(@"
            UPDATE users
            SET is_active = FALSE, updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND role = 'Admin'",
            new { Id = userId });

        if (updated == 0)
        {
            return (false, "Platform staff member not found.");
        }

        _audit.LogPlatformAction(actorUserId, "DeactivatePlatformStaff", "User", userId.ToString());
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> ReactivateAsync(Guid userId, Guid actorUserId)
    {
        var updated = await _db.ExecuteAsync(@"
            UPDATE users
            SET is_active = TRUE, role = 'Admin', updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND role = 'Admin'",
            new { Id = userId });

        if (updated == 0)
        {
            return (false, "Platform staff member not found.");
        }

        _audit.LogPlatformAction(actorUserId, "ReactivatePlatformStaff", "User", userId.ToString());
        return (true, null);
    }

    private static string GenerateTempPassword()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        Span<byte> bytes = stackalloc byte[12];
        RandomNumberGenerator.Fill(bytes);
        var chars = new char[12];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = alphabet[bytes[i] % alphabet.Length];
        }

        return new string(chars) + "!1";
    }

    private sealed class ExistingStaffRow
    {
        public Guid Id { get; set; }
        public string Role { get; set; } = string.Empty;
        public bool IsActive { get; set; }
    }
}
