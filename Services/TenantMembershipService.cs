using System.Data;
using Dapper;

namespace ECommerce.Services;

public class TenantMembershipService : ITenantMembershipService
{
    private readonly IDbConnection _db;

    public TenantMembershipService(IDbConnection db)
    {
        _db = db;
    }

    private const string SelectCols = @"
        m.tenant_id AS TenantId, s.id AS StoreId, m.role AS Role,
        t.name AS TenantName, s.name AS StoreName,
        t.slug AS TenantSlug, s.slug AS StoreSlug";

    private const string RoleFilter = "AND lower(m.role) IN ('owner', 'admin')";

    public async Task<TenantOperatorMembership?> GetActiveOperatorAsync(Guid userId, Guid? preferredTenantId = null)
    {
        if (preferredTenantId is { } tid && tid != Guid.Empty)
        {
            var preferred = await _db.QueryFirstOrDefaultAsync<TenantOperatorMembership>($@"
                SELECT {SelectCols}
                FROM tenant_memberships m
                INNER JOIN tenants t ON t.id = m.tenant_id
                INNER JOIN stores s ON s.tenant_id = m.tenant_id
                WHERE m.user_id = @UserId
                  AND m.tenant_id = @TenantId
                  AND m.status = 'Active'
                  AND t.status = 'Active'
                  {RoleFilter}
                ORDER BY s.created_at
                LIMIT 1",
                new { UserId = userId, TenantId = tid });
            if (preferred != null)
            {
                return preferred;
            }
        }

        return await _db.QueryFirstOrDefaultAsync<TenantOperatorMembership>($@"
            SELECT {SelectCols}
            FROM tenant_memberships m
            INNER JOIN tenants t ON t.id = m.tenant_id
            INNER JOIN stores s ON s.tenant_id = m.tenant_id
            WHERE m.user_id = @UserId
              AND m.status = 'Active'
              AND t.status = 'Active'
              {RoleFilter}
            ORDER BY m.created_at
            LIMIT 1",
            new { UserId = userId });
    }

    public async Task<IReadOnlyList<TenantOperatorMembership>> ListOperatorMembershipsAsync(Guid userId)
    {
        var rows = await _db.QueryAsync<TenantOperatorMembership>($@"
            SELECT DISTINCT ON (m.tenant_id) {SelectCols}
            FROM tenant_memberships m
            INNER JOIN tenants t ON t.id = m.tenant_id
            INNER JOIN stores s ON s.tenant_id = m.tenant_id
            WHERE m.user_id = @UserId
              AND m.status = 'Active'
              AND t.status = 'Active'
              {RoleFilter}
            ORDER BY m.tenant_id, s.created_at",
            new { UserId = userId });
        return rows.ToList();
    }

    public async Task<bool> IsStoreOperatorAsync(Guid userId, Guid tenantId)
    {
        var membership = await GetActiveOperatorAsync(userId, tenantId);
        return membership != null && membership.TenantId == tenantId;
    }
}
