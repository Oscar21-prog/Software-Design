using EBank.BuildingBlocks.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EBank.Loans.Application;

public sealed class LoanCollectionSchedulerHostedService(
    IServiceScopeFactory scopeFactory,
    IClock clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = clock.UtcNow;
            TimeZoneInfo zone;
            try { zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vilnius"); }
            catch { zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw"); }
            var local = TimeZoneInfo.ConvertTime(now, zone);
            var nextLocal = local.Date.AddDays(1).AddHours(1);
            var nextUtc = new DateTimeOffset(
                TimeZoneInfo.ConvertTimeToUtc(nextLocal, zone),
                TimeSpan.Zero);
            var delay = nextUtc - now;

            try
            {
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                using var scope = scopeFactory.CreateScope();
                var loans = scope.ServiceProvider.GetRequiredService<LoanApplicationService>();
                await loans.CollectInstallmentsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
