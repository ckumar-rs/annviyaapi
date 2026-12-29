using System.Security.Claims;
using ECommerce.Authorization;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace ECommerce.Api.Tests;

public class PlatformAdminHandlerTests
{
    [Fact]
    public async Task Succeeds_for_jwt_admin_role()
    {
        var handler = new PlatformAdminHandler();
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, "Admin"),
        }, "test"));

        var context = new AuthorizationHandlerContext(
            new[] { new PlatformAdminRequirement() },
            user,
            null);

        await handler.HandleAsync(context);
        Assert.True(context.HasSucceeded);
    }

    [Fact]
    public async Task Fails_for_customer_without_admin_role()
    {
        var handler = new PlatformAdminHandler();
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, "Customer"),
        }, "test"));

        var context = new AuthorizationHandlerContext(
            new[] { new PlatformAdminRequirement() },
            user,
            null);

        await handler.HandleAsync(context);
        Assert.False(context.HasSucceeded);
    }
}
