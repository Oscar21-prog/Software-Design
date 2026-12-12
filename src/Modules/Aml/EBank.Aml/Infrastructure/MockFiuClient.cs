using EBank.Aml.Application;
using EBank.BuildingBlocks.Time;

namespace EBank.Aml.Infrastructure;

/// <summary>
/// Deterministic mock of Lithuania's FIU (FNTT) interface (spec §11.8.4, DV-4).
/// Returns a reference formatted as "FNTT-YYYY-XXXXXX".
/// </summary>
public sealed class MockFiuClient(IClock clock) : IFiuClient
{
    public Task<FiuSubmissionResult> SubmitReportAsync(FiuReportSubmission submission, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var year = clock.UtcNow.Year;
        var seq = Random.Shared.Next(1, 999999);
        var reference = $"FNTT-{year}-{seq:D6}";
        return Task.FromResult(new FiuSubmissionResult(reference));
    }
}
