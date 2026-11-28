using EBank.BuildingBlocks.Events;

namespace EBank.Loans.Contracts.Events;

public sealed record LoanInstallmentDueEvent(
    Guid UserId,
    Guid CustomerId,
    Guid LoanId,
    string Amount,
    DateOnly DueDate
) : IIntegrationEvent
{
    public static string EventType => "LOAN_INSTALLMENT_DUE";
    Guid? IIntegrationEvent.CustomerId => CustomerId;
}

public sealed record LoanInstallmentMissedEvent(
    Guid UserId,
    Guid CustomerId,
    Guid LoanId,
    string Amount,
    DateOnly DueDate
) : IIntegrationEvent
{
    public static string EventType => "LOAN_INSTALLMENT_MISSED";
    Guid? IIntegrationEvent.CustomerId => CustomerId;
}
