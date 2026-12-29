using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ECommerce.Services;

/// <summary>Deletes platform audit rows older than configured retention days (default 90).</summary>
public class AuditRetentionService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AuditRetentionService> _logger;
    private readonly IConfiguration _configuration;

    public AuditRetentionService(
        IServiceScopeFactory scopeFactory,
        ILogger<AuditRetentionService> logger,
        IConfiguration configuration)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _configuration = configuration;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var settings = scope.ServiceProvider.GetRequiredService<IPlatformSettingsService>();
                var raw = await settings.GetAsync(PlatformSettingsService.AuditRetentionDays)
                    ?? _configuration["Platform:AuditRetentionDays"];
                var days = int.TryParse(raw, out var d) ? d : 90;
                days = Math.Clamp(days, 7, 3650);
                var audit = scope.ServiceProvider.GetRequiredService<IAuditLogService>();
                var purged = await audit.PurgeOlderThanAsync(TimeSpan.FromDays(days));
                if (purged > 0)
                {
                    _logger.LogInformation("Purged {Count} audit log rows older than {Days} days", purged, days);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Audit retention loop failed");
            }

            await Task.Delay(TimeSpan.FromHours(12), stoppingToken);
        }
    }
}
