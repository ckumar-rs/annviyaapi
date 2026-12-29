using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ECommerce.Services;

/// <summary>Periodically rechecks pending DNS verification and auto-marks TLS ready when configured.</summary>
public class DomainTlsAutomationService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DomainTlsAutomationService> _logger;

    public DomainTlsAutomationService(
        IServiceScopeFactory scopeFactory,
        ILogger<DomainTlsAutomationService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var domains = scope.ServiceProvider.GetRequiredService<IStoreDomainService>();
                var changed = await domains.ProcessPendingDnsAndTlsAsync(stoppingToken);
                if (changed > 0)
                {
                    _logger.LogInformation("Domain DNS/TLS automation updated {Count} domain(s)", changed);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Domain TLS automation loop failed");
            }

            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
    }
}
