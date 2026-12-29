using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Models;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/admin/team")]
[Authorize(Policy = "StoreAdmin")]
public class TeamController : ControllerBase
{
    private readonly ITeamService _team;
    private readonly ITenantMembershipService _memberships;
    private readonly ITenantContext _tenantContext;

    public TeamController(
        ITeamService team,
        ITenantMembershipService memberships,
        ITenantContext tenantContext)
    {
        _team = team;
        _memberships = memberships;
        _tenantContext = tenantContext;
    }

    [HttpGet("members")]
    [ProducesResponseType(typeof(IEnumerable<TeamMemberResponse>), 200)]
    public async Task<IActionResult> ListMembers()
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        var tenantId = TenantScope.TenantId(_tenantContext);
        var rows = await _team.ListMembersAsync(tenantId);
        return Ok(rows.Select(ToMemberResponse));
    }

    [HttpGet("invites")]
    [ProducesResponseType(typeof(IEnumerable<TeamInviteResponse>), 200)]
    public async Task<IActionResult> ListInvites()
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        var tenantId = TenantScope.TenantId(_tenantContext);
        var rows = await _team.ListInvitesAsync(tenantId);
        return Ok(rows.Select(ToInviteResponse));
    }

    [HttpPost("invite")]
    [ProducesResponseType(typeof(CreateTeamInviteResponse), 200)]
  [ProducesResponseType(400)]
    public async Task<IActionResult> CreateInvite([FromBody] CreateTeamInviteRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (!TryGetUserId(out var userId)) return Unauthorized();

        var tenantId = TenantScope.TenantId(_tenantContext);
        var (ok, invite, error) = await _team.CreateInviteAsync(tenantId, request.Email, request.Role, userId);
        if (!ok || invite == null)
        {
            return BadRequest(new { message = error ?? "Could not create invite." });
        }

        // Always return link/token to Owner for copy-paste (email delivery is best-effort).
        return Ok(new CreateTeamInviteResponse
        {
            Id = invite.Id.ToString(),
            Email = invite.Email,
            Role = invite.Role,
            Status = invite.Status,
            ExpiresAt = invite.ExpiresAt,
            CreatedAt = invite.CreatedAt,
            Token = invite.PlainToken,
            InviteLink = invite.InviteLink,
            EmailSent = invite.EmailSent
        });
    }

    [HttpPost("revoke/{id:guid}")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> RevokeInvite(Guid id)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        var tenantId = TenantScope.TenantId(_tenantContext);
        var (ok, error) = await _team.RevokeInviteAsync(tenantId, id);
        if (!ok)
        {
            return BadRequest(new { message = error });
        }

        return Ok(new { success = true });
    }

    [HttpDelete("members/{userId:guid}")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> RemoveMember(Guid userId)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (!TryGetUserId(out var actingUserId)) return Unauthorized();

        var tenantId = TenantScope.TenantId(_tenantContext);
        var (ok, error) = await _team.RemoveMemberAsync(tenantId, userId, actingUserId);
        if (!ok)
        {
            return BadRequest(new { message = error });
        }

        return Ok(new { success = true });
    }

    [HttpPut("members/{userId:guid}/role")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> ChangeRole(Guid userId, [FromBody] ChangeTeamMemberRoleRequest request)
    {
        if (!await EnsureOwnerAsync()) return Forbid();
        if (!TryGetUserId(out var actingUserId)) return Unauthorized();

        var tenantId = TenantScope.TenantId(_tenantContext);
        var (ok, error) = await _team.ChangeRoleAsync(tenantId, userId, request.Role, actingUserId);
        if (!ok)
        {
            return BadRequest(new { message = error });
        }

        return Ok(new { success = true });
    }

    private async Task<bool> EnsureOwnerAsync()
    {
        if (User.IsInRole(nameof(UserRole.Admin)))
        {
            return true;
        }

        if (!TryGetUserId(out var userId))
        {
            return false;
        }

        var tenantId = TenantScope.TenantId(_tenantContext);
        var membership = await _memberships.GetActiveOperatorAsync(userId, tenantId);
        return membership != null
               && membership.TenantId == tenantId
               && string.Equals(membership.Role, "Owner", StringComparison.OrdinalIgnoreCase);
    }

    private bool TryGetUserId(out Guid userId)
    {
        userId = Guid.Empty;
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return raw != null && Guid.TryParse(raw, out userId);
    }

    private static TeamMemberResponse ToMemberResponse(TeamMemberRow row) => new()
    {
        UserId = row.UserId.ToString(),
        Email = row.Email,
        Name = row.Name,
        Role = row.Role,
        Status = row.Status,
        CreatedAt = row.CreatedAt
    };

    private static TeamInviteResponse ToInviteResponse(TeamInviteRow row) => new()
    {
        Id = row.Id.ToString(),
        Email = row.Email,
        Role = row.Role,
        Status = row.Status,
        ExpiresAt = row.ExpiresAt,
        CreatedAt = row.CreatedAt,
        AcceptedAt = row.AcceptedAt
    };
}