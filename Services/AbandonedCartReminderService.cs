using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ECommerce.Services;

/// <summary>Periodically sends abandoned-cart reminder emails for tenants with the feature enabled.</summary>
public class AbandonedCartReminderService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AbandonedCartReminderService> _logger;

    public AbandonedCartReminderService(
        IServiceScopeFactory scopeFactory,
        ILogger<AbandonedCartReminderService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<IAbandonedCartService>();
                var sent = await svc.ProcessDueRemindersAsync(stoppingToken);
                if (sent > 0)
                {
                    _logger.LogInformation("Sent {Count} abandoned cart reminders", sent);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Abandoned cart reminder loop failed");
            }

            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
    }
}
