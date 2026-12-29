using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Services.Agent;
using ECommerce.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/storefront-agent")]
public class StorefrontAgentController : ControllerBase
{
    private readonly IStorefrontAgentService _agent;

    public StorefrontAgentController(IStorefrontAgentService agent)
    {
        _agent = agent;
    }

    [HttpPost("chat")]
    [AllowAnonymous]
    public async Task<IActionResult> Chat([FromBody] AgentChatRequest request, CancellationToken cancellationToken)
    {
        var ip = ClientIpHelper.GetClientIpAddress(HttpContext) ?? "unknown";
        var (response, status, error) = await _agent.ChatAsync(request, User, ip, cancellationToken);
        if (response == null)
        {
            return StatusCode(status, new { message = error ?? "Assistant unavailable." });
        }

        return Ok(response);
    }
}
