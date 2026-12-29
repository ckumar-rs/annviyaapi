using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ECommerce.Services;

/// <summary>Creates plan renewal invoices, applies grace suspensions, and batches GMV fee invoices.</summary>
public class BillingRenewalBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BillingRenewalBackgroundService> _logger;

    public BillingRenewalBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<BillingRenewalBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(90), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var billing = scope.ServiceProvider.GetRequiredService<IPlatformBillingService>();

                var renewals = await billing.ProcessRenewalsAsync(stoppingToken);
                if (renewals > 0)
                {
                    _logger.LogInformation("Created {Count} plan renewal invoices", renewals);
                }

                var suspended = await billing.ProcessGraceSuspensionsAsync(stoppingToken);
                if (suspended > 0)
                {
                    _logger.LogInformation("Suspended {Count} tenants after billing grace", suspended);
                }

                var feeInvoices = await billing.CreateFeeInvoicesFromLedgerAsync(stoppingToken);
                if (feeInvoices > 0)
                {
                    _logger.LogInformation("Created {Count} platform fee invoices from ledger", feeInvoices);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Billing renewal loop failed");
            }

            await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
        }
    }
}
