using ECommerce.DTOs;
using ECommerce.Services.Agent;
using ECommerce.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/admin-agent")]
[Authorize(Policy = "StoreAdmin")]
public class AdminAgentController : ControllerBase
{
    private readonly IAdminAgentService _agent;

    public AdminAgentController(IAdminAgentService agent)
    {
        _agent = agent;
    }

    [HttpPost("chat")]
    public async Task<IActionResult> Chat([FromBody] AgentChatRequest request, CancellationToken cancellationToken)
    {
        var ip = ClientIpHelper.GetClientIpAddress(HttpContext) ?? "unknown";
        var (response, status, error) = await _agent.ChatAsync(request, ip, cancellationToken);
        if (response == null)
        {
            return StatusCode(status, new { message = error ?? "Assistant unavailable." });
        }

        return Ok(response);
    }
}
