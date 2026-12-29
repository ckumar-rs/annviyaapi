using System.Security.Claims;
using ECommerce.Authorization;
using ECommerce.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace ECommerce.Api.Tests;

public class StoreAdminHandlerTests
{
    private sealed class FakeMemberships : ITenantMembershipService
    {
        public Guid? OperatorTenantId { get; set; }

        public Task<TenantOperatorMembership?> GetActiveOperatorAsync(Guid userId, Guid? preferredTenantId = null)
        {
            if (OperatorTenantId is not { } tid)
            {
                return Task.FromResult<TenantOperatorMembership?>(null);
            }

            return Task.FromResult<TenantOperatorMembership?>(new TenantOperatorMembership
            {
                TenantId = tid,
                StoreId = Guid.NewGuid(),
                Role = "Owner"
            });
        }

        public Task<bool> IsStoreOperatorAsync(Guid userId, Guid tenantId) =>
            Task.FromResult(OperatorTenantId == tenantId);

        public Task<IReadOnlyList<TenantOperatorMembership>> ListOperatorMembershipsAsync(Guid userId)
        {
            if (OperatorTenantId is not { } tid)
            {
                return Task.FromResult<IReadOnlyList<TenantOperatorMembership>>(Array.Empty<TenantOperatorMembership>());
            }

            return Task.FromResult<IReadOnlyList<TenantOperatorMembership>>(new[]
            {
                new TenantOperatorMembership
                {
                    TenantId = tid,
                    StoreId = Guid.NewGuid(),
                    Role = "Owner",
                    TenantName = "Test"
                }
            });
        }
    }

    private static StoreAdminHandler CreateHandler(ITenantContext tenant, ITenantMembershipService memberships, HttpContext? http = null)
    {
        var accessor = new HttpContextAccessor { HttpContext = http };
        return new StoreAdminHandler(tenant, memberships, accessor);
    }

    [Fact]
    public async Task Jwt_admin_succeeds_on_default_tenant()
    {
        var tenant = new TenantContext();
        tenant.Set(TenantScope.DefaultTenantId, TenantScope.DefaultStoreId, "localhost", "default", "default");
        var handler = CreateHandler(tenant, new FakeMemberships());
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, "Admin"),
        }, "test"));

        var context = new AuthorizationHandlerContext(new[] { new StoreAdminRequirement() }, user, null);
        await handler.HandleAsync(context);
        Assert.True(context.HasSucceeded);
    }

    [Fact]
    public async Task Jwt_admin_fails_on_other_tenant_without_membership()
    {
        var otherTenant = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var tenant = new TenantContext();
        tenant.Set(otherTenant, Guid.NewGuid(), "fashion.localhost", "fashion", "fashion");
        var handler = CreateHandler(tenant, new FakeMemberships());
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, "Admin"),
        }, "test"));

        var context = new AuthorizationHandlerContext(new[] { new StoreAdminRequirement() }, user, null);
        await handler.HandleAsync(context);
        Assert.False(context.HasSucceeded);
    }

    [Fact]
    public async Task Jwt_admin_succeeds_when_impersonating_via_header()
    {
        var otherTenant = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var tenant = new TenantContext();
        tenant.Set(otherTenant, Guid.NewGuid(), "fashion.localhost", "fashion", "fashion");
        var http = new DefaultHttpContext();
        http.Request.Headers["X-Tenant-Id"] = otherTenant.ToString();
        var handler = CreateHandler(tenant, new FakeMemberships(), http);
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, "Admin"),
        }, "test"));

        var context = new AuthorizationHandlerContext(new[] { new StoreAdminRequirement() }, user, null);
        await handler.HandleAsync(context);
        Assert.True(context.HasSucceeded);
    }

    [Fact]
    public async Task Owner_membership_succeeds_for_matching_tenant()
    {
        var tenantId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var tenant = new TenantContext();
        tenant.Set(tenantId, Guid.NewGuid(), "fashion.localhost", "fashion", "fashion");
        var memberships = new FakeMemberships { OperatorTenantId = tenantId };
        var handler = CreateHandler(tenant, memberships);
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, "Customer"),
        }, "test"));

        var context = new AuthorizationHandlerContext(new[] { new StoreAdminRequirement() }, user, null);
        await handler.HandleAsync(context);
        Assert.True(context.HasSucceeded);
    }
}
