using System.Security.Claims;
using ECommerce.DTOs;
using ECommerce.Services;
using ECommerce.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/store-support-tickets")]
public class StoreSupportTicketController : ControllerBase
{
    private readonly IStoreSupportTicketService _tickets;
    private readonly IRecaptchaService _recaptcha;
    private readonly IEmailService _email;
    private readonly IConfiguration _configuration;
    private readonly ILogger<StoreSupportTicketController> _logger;

    public StoreSupportTicketController(
        IStoreSupportTicketService tickets,
        IRecaptchaService recaptcha,
        IEmailService email,
        IConfiguration configuration,
        ILogger<StoreSupportTicketController> logger)
    {
        _tickets = tickets;
        _recaptcha = recaptcha;
        _email = email;
        _configuration = configuration;
        _logger = logger;
    }

    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("strict")]
    public async Task<IActionResult> Create([FromBody] CreateStoreSupportTicketRequest request, CancellationToken cancellationToken)
    {
        if (request == null
            || string.IsNullOrWhiteSpace(request.Name)
            || string.IsNullOrWhiteSpace(request.Email)
            || string.IsNullOrWhiteSpace(request.Subject)
            || string.IsNullOrWhiteSpace(request.Message))
        {
            return BadRequest(new { message = "Name, email, subject, and message are required." });
        }

        var clientIp = ClientIpHelper.GetClientIpAddress(HttpContext);
        var captchaValid = await _recaptcha.VerifyAsync(request.CaptchaToken, "contact", clientIp);
        if (!captchaValid)
        {
            return BadRequest(new { message = "CAPTCHA verification failed. Please try again." });
        }

        Guid? userId = null;
        var idClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        if (Guid.TryParse(idClaim, out var parsed))
        {
            userId = parsed;
        }

        var ticket = await _tickets.CreateAsync(request, userId, cancellationToken);

        try
        {
            var adminEmail = _configuration["AdminSettings:Email"]
                ?? _configuration["Admin:Email"]
                ?? "admin@storepilot.local";
            await _email.SendEmailAsync(
                adminEmail,
                $"Support ticket: {ticket.Subject}",
                $"New support ticket from {ticket.Name} <{ticket.Email}>\n\n{ticket.Body}\n\nOpen /admin/support",
                null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to email admin about support ticket {TicketId}", ticket.Id);
        }

        return Ok(new
        {
            message = "Thank you! Your support request was submitted. We'll get back to you soon.",
            ticketId = ticket.Id
        });
    }

    [HttpGet]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> List([FromQuery] string? status = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var (tickets, total) = await _tickets.ListAsync(status, page, pageSize);
        return Ok(new { tickets, totalCount = total, page, pageSize });
    }

    [HttpGet("open-count")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> OpenCount() =>
        Ok(new { count = await _tickets.CountOpenAsync() });

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> Get(Guid id)
    {
        var ticket = await _tickets.GetByIdAsync(id);
        return ticket == null ? NotFound(new { message = "Ticket not found." }) : Ok(ticket);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "StoreAdmin")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateStoreSupportTicketRequest request)
    {
        var (ok, ticket, error) = await _tickets.UpdateAsync(id, request ?? new UpdateStoreSupportTicketRequest());
        if (!ok)
        {
            return error == "Ticket not found." ? NotFound(new { message = error }) : BadRequest(new { message = error });
        }

        return Ok(ticket);
    }
}
