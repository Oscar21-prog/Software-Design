using EBank.BuildingBlocks.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EBank.Accounting.Application;

/// <summary>
/// Spec §10.4.2: Runs every night at 00:05 (Europe/Vilnius) and posts/reconciles
/// all completed transactions from the previous calendar day.
/// </summary>
public sealed class EndOfDaySchedulerHostedService(
    IServiceScopeFactory scopeFactory,
    IClock clock,
    ILogger<EndOfDaySchedulerHostedService> logger) : BackgroundService
{
    private static readonly TimeZoneInfo VilniusTz = ResolveVilniusTimeZone();

    private static TimeZoneInfo ResolveVilniusTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Vilnius"); }
        catch { return TimeZoneInfo.Utc; }
    }

    public static (DateTimeOffset NextRunUtc, DateOnly TargetReconciliationDate) ComputeNextRun(DateTimeOffset currentUtc)
    {
        var vilniusNow = TimeZoneInfo.ConvertTime(currentUtc, VilniusTz);
        var todayRunLocal = new DateTime(vilniusNow.Year, vilniusNow.Month, vilniusNow.Day, 0, 5, 0, DateTimeKind.Unspecified);

        var nextRunLocal = vilniusNow.DateTime < todayRunLocal
            ? todayRunLocal
            : todayRunLocal.AddDays(1);

        var nextRunUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(nextRunLocal, VilniusTz), TimeSpan.Zero);
        var targetDate = DateOnly.FromDateTime(nextRunLocal.AddDays(-1));
        return (nextRunUtc, targetDate);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = clock.UtcNow;
            var (nextRunUtc, targetDate) = ComputeNextRun(now);
            var delay = nextRunUtc - now;
            if (delay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(delay, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }

            try
            {
                using var scope = scopeFactory.CreateScope();
                var eodService = scope.ServiceProvider.GetRequiredService<EndOfDayPostingService>();
                var run = await eodService.RunEndOfDayAsync(targetDate, stoppingToken);
                logger.LogInformation(
                    "EOD batch completed for {Date}: Status={Status}, Posted={Posted}, Flagged={Flagged}",
                    targetDate, run.Status, run.PostedCount, run.FlaggedCount);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "EOD batch failed for date {Date}", targetDate);
            }
        }
    }
}
