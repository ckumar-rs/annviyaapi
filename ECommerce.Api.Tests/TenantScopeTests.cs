using ECommerce.Services;
using Xunit;

namespace ECommerce.Api.Tests;

public class TenantScopeTests
{
    [Fact]
    public void TenantId_falls_back_to_default_when_unresolved()
    {
        var ctx = new TenantContext();
        Assert.Equal(TenantScope.DefaultTenantId, TenantScope.TenantId(ctx));
        Assert.Equal(TenantScope.DefaultStoreId, TenantScope.StoreId(ctx));
    }

    [Fact]
    public void CachePrefix_is_tenant_scoped()
    {
        var ctx = new TenantContext();
        ctx.Set(TenantScope.DefaultTenantId, TenantScope.DefaultStoreId, "localhost", "default", "default");
        Assert.Equal($"tenant:{TenantScope.DefaultTenantId:N}", TenantScope.CachePrefix(ctx));
    }

    [Fact]
    public void TenantId_uses_resolved_value()
    {
        var tenantId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var storeId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var ctx = new TenantContext();
        ctx.Set(tenantId, storeId, "fashion.localhost", "fashion", "fashion");
        Assert.Equal(tenantId, TenantScope.TenantId(ctx));
        Assert.Equal(storeId, TenantScope.StoreId(ctx));
    }
}
