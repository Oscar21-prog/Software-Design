using EBank.Accounting.Application;
using FluentAssertions;

namespace EBank.Accounting.Tests;

public sealed class EndOfDaySchedulerTests
{
    [Fact]
    public void ComputeNextRun_SchedulesAt0005Vilnius_ForPreviousCalendarDay()
    {
        // 2026-11-25 21:30 UTC == 2026-11-25 23:30 Europe/Vilnius (UTC+2 in winter)
        var beforeMidnightUtc = new DateTimeOffset(2026, 11, 25, 21, 30, 0, TimeSpan.Zero);

        var (nextRunUtc, targetDate) = EndOfDaySchedulerHostedService.ComputeNextRun(beforeMidnightUtc);

        // 00:05 Vilnius on 2026-11-26 == 22:05 UTC on 2026-11-25
        nextRunUtc.Should().Be(new DateTimeOffset(2026, 11, 25, 22, 5, 0, TimeSpan.Zero));
        targetDate.Should().Be(new DateOnly(2026, 11, 25));
    }
}
