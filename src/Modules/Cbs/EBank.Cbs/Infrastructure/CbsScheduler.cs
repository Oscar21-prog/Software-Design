using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Internal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EBank.Cbs.Infrastructure;

/// <summary>
/// Scheduler component of §8.9, run every minute: repeats AML calls (BR-14), expires dual-signature payments after
/// 7 days (BR-07) and card holds at expiresAt (F4 4B), and loads the exchange rates once a day (BR-06).
/// </summary>
public sealed class CbsScheduler(IServiceScopeFactory scopes, ILogger<CbsScheduler> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            await RunOnceAsync(stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        // Each job gets its own scope, so a failure in one does not stop the others.
        await RunAsync("exchange rates", sp => sp.GetRequiredService<PricingService>().LoadDailyRatesAsync(ct), ct);
        await RunAsync("AML retries", sp => sp.GetRequiredService<PaymentService>().RetryAmlScreeningsAsync(ct), ct);
        await RunAsync("approval expiry", sp => sp.GetRequiredService<PaymentService>().ExpirePendingApprovalsAsync(ct), ct);
        await RunAsync("card hold expiry", sp => ((CbsInternalApi)sp.GetRequiredService<ICbsInternalApi>()).ExpireCardHoldsAsync(ct), ct);
    }

    private async Task RunAsync(string job, Func<IServiceProvider, Task> action, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await action(scope.ServiceProvider);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "CBS scheduler job '{Job}' failed", job);
        }
    }
}
