using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;

namespace ECommerce.Services;

public interface IAuditLogService
{
    void LogAdminAction(Guid adminUserId, string action, string entityType, string? entityId = null, object? details = null);
    void LogPlatformAction(Guid actorUserId, string action, string entityType, string? entityId = null, object? details = null);
    Task<IReadOnlyList<PlatformAuditLogResponse>> ListAsync(string? action = null, string? entityType = null, int take = 100);
    Task<int> PurgeOlderThanAsync(TimeSpan age);
    Task<string> ExportCsvAsync(string? action = null, string? entityType = null, int take = 2000);
}

public class PlatformAuditLogResponse
{
    public Guid Id { get; set; }
    public Guid? ActorUserId { get; set; }
    public string? ActorEmail { get; set; }
    public string? ActorName { get; set; }
    public string Scope { get; set; } = "Platform";
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string? DetailsJson { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class AuditLogService : IAuditLogService
{
    private readonly IDbConnection _db;
    private readonly ILogger<AuditLogService> _logger;

    public AuditLogService(IDbConnection db, ILogger<AuditLogService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public void LogAdminAction(Guid adminUserId, string action, string entityType, string? entityId = null, object? details = null)
    {
        _logger.LogInformation(
            "AUDIT: Admin {AdminUserId} performed {Action} on {EntityType} {EntityId} {@Details}",
            adminUserId, action, entityType, entityId ?? "N/A", details);
        Persist("Admin", adminUserId, action, entityType, entityId, details);
    }

    public void LogPlatformAction(Guid actorUserId, string action, string entityType, string? entityId = null, object? details = null)
    {
        _logger.LogInformation(
            "AUDIT_PLATFORM: Actor {ActorUserId} performed {Action} on {EntityType} {EntityId} {@Details}",
            actorUserId, action, entityType, entityId ?? "N/A", details);
        Persist("Platform", actorUserId, action, entityType, entityId, details);
    }

    public async Task<IReadOnlyList<PlatformAuditLogResponse>> ListAsync(
        string? action = null, string? entityType = null, int take = 100)
    {
        take = Math.Clamp(take, 1, 500);
        var rows = await _db.QueryAsync<PlatformAuditLogResponse>(@"
            SELECT a.id AS Id,
                   a.actor_user_id AS ActorUserId,
                   u.email AS ActorEmail,
                   u.name AS ActorName,
                   a.scope AS Scope,
                   a.action AS Action,
                   a.entity_type AS EntityType,
                   a.entity_id AS EntityId,
                   a.details_json AS DetailsJson,
                   a.created_at AS CreatedAt
            FROM platform_audit_logs a
            LEFT JOIN users u ON u.id = a.actor_user_id
            WHERE (@Action IS NULL OR a.action ILIKE @ActionPattern)
              AND (@EntityType IS NULL OR a.entity_type ILIKE @EntityPattern)
            ORDER BY a.created_at DESC
            LIMIT @Take",
            new
            {
                Action = string.IsNullOrWhiteSpace(action) ? null : action.Trim(),
                ActionPattern = string.IsNullOrWhiteSpace(action) ? null : $"%{action.Trim()}%",
                EntityType = string.IsNullOrWhiteSpace(entityType) ? null : entityType.Trim(),
                EntityPattern = string.IsNullOrWhiteSpace(entityType) ? null : $"%{entityType.Trim()}%",
                Take = take
            });
        return rows.ToList();
    }

    public async Task<int> PurgeOlderThanAsync(TimeSpan age)
    {
        var cutoff = DateTime.UtcNow.Subtract(age);
        return await _db.ExecuteAsync(
            "DELETE FROM platform_audit_logs WHERE created_at < @Cutoff",
            new { Cutoff = cutoff });
    }

    public async Task<string> ExportCsvAsync(string? action = null, string? entityType = null, int take = 2000)
    {
        var rows = await ListAsync(action, entityType, Math.Clamp(take, 1, 5000));
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("created_at,scope,action,entity_type,entity_id,actor_email,details_json");
        foreach (var r in rows)
        {
            sb.Append(Csv(r.CreatedAt.ToString("o"))).Append(',')
                .Append(Csv(r.Scope)).Append(',')
                .Append(Csv(r.Action)).Append(',')
                .Append(Csv(r.EntityType)).Append(',')
                .Append(Csv(r.EntityId)).Append(',')
                .Append(Csv(r.ActorEmail)).Append(',')
                .Append(Csv(r.DetailsJson)).AppendLine();
        }

        return sb.ToString();
    }

    private static string Csv(string? value)
    {
        var v = value ?? "";
        if (v.Contains('"') || v.Contains(',') || v.Contains('\n'))
        {
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }

        return v;
    }

    private void Persist(string scope, Guid actorUserId, string action, string entityType, string? entityId, object? details)
    {
        try
        {
            string? detailsJson = null;
            if (details != null)
            {
                detailsJson = JsonSerializer.Serialize(details);
            }

            _db.Execute(@"
                INSERT INTO platform_audit_logs (id, actor_user_id, scope, action, entity_type, entity_id, details_json, created_at)
                VALUES (@Id, @ActorUserId, @Scope, @Action, @EntityType, @EntityId, @DetailsJson, CURRENT_TIMESTAMP)",
                new
                {
                    Id = Guid.NewGuid(),
                    ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
                    Scope = scope,
                    Action = action,
                    EntityType = entityType,
                    EntityId = entityId,
                    DetailsJson = detailsJson
                });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist audit log for {Action} on {EntityType}", action, entityType);
        }
    }
}
