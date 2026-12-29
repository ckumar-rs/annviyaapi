using System.Data;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Utils;

namespace ECommerce.Services;

public interface IThemeService
{
    Task<IReadOnlyList<ThemeOptionResponse>> ListAsync(bool activeOnly = true);
    Task<(bool Success, ThemeOptionResponse? Theme, string? Error)> UpsertAsync(UpsertThemeRequest request, Guid actorUserId);
    Task<(bool Success, string? Error)> SetActiveAsync(string themeId, bool isActive, Guid actorUserId);
    Task<(bool Success, string? Error)> DeleteAsync(string themeId, Guid actorUserId);
}

public class ThemeService : IThemeService
{
    private readonly IDbConnection _db;
    private readonly IAuditLogService _audit;

    public ThemeService(IDbConnection db, IAuditLogService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<IReadOnlyList<ThemeOptionResponse>> ListAsync(bool activeOnly = true)
    {
        var sql = activeOnly
            ? @"SELECT id AS Id, name AS Name, primary_color AS PrimaryColor,
                      secondary_color AS SecondaryColor, is_active AS IsActive
               FROM store_themes WHERE is_active = TRUE ORDER BY name"
            : @"SELECT id AS Id, name AS Name, primary_color AS PrimaryColor,
                      secondary_color AS SecondaryColor, is_active AS IsActive
               FROM store_themes ORDER BY name";

        var rows = (await _db.QueryAsync<ThemeOptionResponse>(sql)).ToList();
        if (rows.Count > 0)
        {
            return rows;
        }

        // Fallback if table empty / pre-migration
        return BuiltInThemes;
    }

    public async Task<(bool Success, ThemeOptionResponse? Theme, string? Error)> UpsertAsync(
        UpsertThemeRequest request, Guid actorUserId)
    {
        var id = request.Id?.Trim().ToLowerInvariant() ?? "";
        if (!ThemeColorRules.IsValidThemeId(id))
        {
            return (false, null, "Theme id must be lowercase slug (e.g. ocean).");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return (false, null, "Name is required.");
        }

        if (!ThemeColorRules.IsSafeHex(request.PrimaryColor) || !ThemeColorRules.IsSafeHex(request.SecondaryColor))
        {
            return (false, null, "Colors must be hex values like #0F766E.");
        }

        await _db.ExecuteAsync(@"
            INSERT INTO store_themes (id, name, primary_color, secondary_color, is_active, created_at, updated_at)
            VALUES (@Id, @Name, @PrimaryColor, @SecondaryColor, @IsActive, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT (id) DO UPDATE SET
                name = EXCLUDED.name,
                primary_color = EXCLUDED.primary_color,
                secondary_color = EXCLUDED.secondary_color,
                is_active = EXCLUDED.is_active,
                updated_at = CURRENT_TIMESTAMP",
            new
            {
                Id = id,
                Name = request.Name.Trim(),
                PrimaryColor = request.PrimaryColor.Trim(),
                SecondaryColor = request.SecondaryColor.Trim(),
                request.IsActive
            });

        _audit.LogPlatformAction(actorUserId, "UpsertTheme", "Theme", id, new { request.Name, request.IsActive });

        var theme = (await ListAsync(activeOnly: false)).First(t => t.Id == id);
        return (true, theme, null);
    }

    public async Task<(bool Success, string? Error)> SetActiveAsync(string themeId, bool isActive, Guid actorUserId)
    {
        var id = themeId?.Trim().ToLowerInvariant() ?? "";
        var updated = await _db.ExecuteAsync(@"
            UPDATE store_themes SET is_active = @IsActive, updated_at = CURRENT_TIMESTAMP WHERE id = @Id",
            new { Id = id, IsActive = isActive });
        if (updated == 0)
        {
            return (false, "Theme not found.");
        }

        _audit.LogPlatformAction(actorUserId, isActive ? "ActivateTheme" : "DeactivateTheme", "Theme", id);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> DeleteAsync(string themeId, Guid actorUserId)
    {
        var id = themeId?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrEmpty(id)) return (false, "Theme id is required.");

        var inUse = await _db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM stores WHERE theme_id = @Id", new { Id = id });
        if (inUse > 0)
        {
            return (false, "Theme is assigned to one or more stores. Deactivate it instead of deleting.");
        }

        var deleted = await _db.ExecuteAsync("DELETE FROM store_themes WHERE id = @Id", new { Id = id });
        if (deleted == 0) return (false, "Theme not found.");

        _audit.LogPlatformAction(actorUserId, "DeleteTheme", "Theme", id);
        return (true, null);
    }

    public static readonly ThemeOptionResponse[] BuiltInThemes =
    {
        new() { Id = "default", Name = "Classic Red", PrimaryColor = "#DC2626", SecondaryColor = "#5A5D68", IsActive = true },
        new() { Id = "ocean", Name = "Ocean", PrimaryColor = "#0EA5E9", SecondaryColor = "#0F172A", IsActive = true },
        new() { Id = "forest", Name = "Forest", PrimaryColor = "#16A34A", SecondaryColor = "#14532D", IsActive = true },
        new() { Id = "slate", Name = "Slate", PrimaryColor = "#334155", SecondaryColor = "#94A3B8", IsActive = true },
        new() { Id = "teal", Name = "StorePilot Teal", PrimaryColor = "#0F766E", SecondaryColor = "#5A5D68", IsActive = true },
    };
}
