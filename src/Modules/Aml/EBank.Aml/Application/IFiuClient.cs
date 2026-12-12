namespace EBank.Aml.Application;

// FNTT external interface (AML-10; spec §11.8.4).
// Implemented by MockFiuClient during lab development so it can be replaced later.

public sealed record FiuCustomerPayload(
    string Name,
    string IdentificationCode
);

public sealed record FiuTransactionPayload(
    Guid Id,
    string Amount,
    string Currency,
    DateTimeOffset Date,
    string? Counterparty
);

public sealed record FiuReportSubmission(
    Guid CaseId,
    FiuCustomerPayload Customer,
    IReadOnlyList<FiuTransactionPayload> Transactions,
    string Reason
);

public sealed record FiuSubmissionResult(string Reference);

public interface IFiuClient
{
    Task<FiuSubmissionResult> SubmitReportAsync(FiuReportSubmission submission, CancellationToken ct = default);
}
