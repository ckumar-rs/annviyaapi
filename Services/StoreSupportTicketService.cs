using System.Data;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Services;

namespace ECommerce.Services;

public class StoreSupportTicketService : IStoreSupportTicketService
{
    private static readonly HashSet<string> AllowedStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Open", "InProgress", "Resolved", "Closed"
    };

    private static readonly HashSet<string> AllowedPriorities = new(StringComparer.OrdinalIgnoreCase)
    {
        "Low", "Normal", "High"
    };

    private readonly IDbConnection _db;
    private readonly ITenantContext _tenantContext;

    public StoreSupportTicketService(IDbConnection db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    private Guid TenantId => TenantScope.TenantId(_tenantContext);
    private Guid StoreId => TenantScope.StoreId(_tenantContext);

    public async Task<StoreSupportTicketResponse> CreateAsync(
        CreateStoreSupportTicketRequest request,
        Guid? userId,
        CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        var source = string.IsNullOrWhiteSpace(request.Source) ? "contact" : request.Source.Trim();
        if (source.Length > 40) source = source[..40];

        await _db.ExecuteAsync(
            @"INSERT INTO store_support_tickets
                (id, tenant_id, store_id, user_id, name, email, subject, body, status, priority, order_code, source, created_at)
              VALUES
                (@Id, @TenantId, @StoreId, @UserId, @Name, @Email, @Subject, @Body, 'Open', 'Normal', @OrderCode, @Source, CURRENT_TIMESTAMP)",
            new
            {
                Id = id,
                TenantId,
                StoreId,
                UserId = userId,
                Name = request.Name.Trim(),
                Email = request.Email.Trim(),
                Subject = request.Subject.Trim(),
                Body = request.Message.Trim(),
                OrderCode = string.IsNullOrWhiteSpace(request.OrderCode) ? null : request.OrderCode.Trim(),
                Source = source
            });

        return (await GetByIdAsync(id))!;
    }

    public async Task<(List<StoreSupportTicketResponse> Tickets, int TotalCount)> ListAsync(
        string? status = null,
        int page = 1,
        int pageSize = 20)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var offset = (page - 1) * pageSize;

        var where = "WHERE tenant_id = @TenantId AND store_id = @StoreId";
        if (!string.IsNullOrWhiteSpace(status) && AllowedStatuses.Contains(status.Trim()))
        {
            where += " AND lower(status) = lower(@Status)";
        }

        var total = await _db.ExecuteScalarAsync<int>(
            $"SELECT COUNT(*)::int FROM store_support_tickets {where}",
            new { TenantId, StoreId, Status = status?.Trim() });

        var rows = (await _db.QueryAsync<StoreSupportTicketResponse>(
            $@"SELECT id AS Id, name AS Name, email AS Email, subject AS Subject, body AS Body,
                      status AS Status, priority AS Priority, order_code AS OrderCode, source AS Source,
                      admin_note AS AdminNote, user_id AS UserId, created_at AS CreatedAt, updated_at AS UpdatedAt
               FROM store_support_tickets
               {where}
               ORDER BY created_at DESC
               LIMIT @PageSize OFFSET @Offset",
            new { TenantId, StoreId, Status = status?.Trim(), PageSize = pageSize, Offset = offset })).ToList();

        return (rows, total);
    }

    public async Task<StoreSupportTicketResponse?> GetByIdAsync(Guid id)
    {
        return await _db.QuerySingleOrDefaultAsync<StoreSupportTicketResponse>(
            @"SELECT id AS Id, name AS Name, email AS Email, subject AS Subject, body AS Body,
                     status AS Status, priority AS Priority, order_code AS OrderCode, source AS Source,
                     admin_note AS AdminNote, user_id AS UserId, created_at AS CreatedAt, updated_at AS UpdatedAt
              FROM store_support_tickets
              WHERE id = @Id AND tenant_id = @TenantId AND store_id = @StoreId",
            new { Id = id, TenantId, StoreId });
    }

    public async Task<(bool Ok, StoreSupportTicketResponse? Ticket, string? Error)> UpdateAsync(
        Guid id,
        UpdateStoreSupportTicketRequest request)
    {
        var existing = await GetByIdAsync(id);
        if (existing == null)
        {
            return (false, null, "Ticket not found.");
        }

        var status = existing.Status;
        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            var next = request.Status.Trim();
            if (!AllowedStatuses.Contains(next))
            {
                return (false, null, "Invalid status.");
            }
            status = AllowedStatuses.First(s => s.Equals(next, StringComparison.OrdinalIgnoreCase));
        }

        var priority = existing.Priority;
        if (!string.IsNullOrWhiteSpace(request.Priority))
        {
            var next = request.Priority.Trim();
            if (!AllowedPriorities.Contains(next))
            {
                return (false, null, "Invalid priority.");
            }
            priority = AllowedPriorities.First(s => s.Equals(next, StringComparison.OrdinalIgnoreCase));
        }

        var adminNote = request.AdminNote != null ? request.AdminNote.Trim() : existing.AdminNote;

        await _db.ExecuteAsync(
            @"UPDATE store_support_tickets SET
                status = @Status,
                priority = @Priority,
                admin_note = @AdminNote,
                updated_at = CURRENT_TIMESTAMP
              WHERE id = @Id AND tenant_id = @TenantId AND store_id = @StoreId",
            new { Id = id, TenantId, StoreId, Status = status, Priority = priority, AdminNote = adminNote });

        return (true, await GetByIdAsync(id), null);
    }

    public Task<int> CountOpenAsync() =>
        _db.ExecuteScalarAsync<int>(
            @"SELECT COUNT(*)::int FROM store_support_tickets
              WHERE tenant_id = @TenantId AND store_id = @StoreId AND status IN ('Open', 'InProgress')",
            new { TenantId, StoreId });
}
