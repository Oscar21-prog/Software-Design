using EBank.Aml.Contracts.Enums;
using EBank.BuildingBlocks.Events;

namespace EBank.Aml.Contracts.Events;

// Note: SCREENING_REQUESTED is published by KYC (EBank.Kyc.Contracts.Events.ScreeningRequestedEvent)
// and consumed by AML (spec §3.5, §6.10.3, §11.8.3).

public sealed record WatchlistMatchDetail(
    WatchlistType ListType,
    string EntryName,
    WatchlistMatchType MatchType
);

public sealed record ScreeningCompletedEvent(
    Guid ScreeningId,
    Guid CustomerId,
    ScreeningResult Result,
    IReadOnlyList<WatchlistMatchDetail> MatchDetails
) : IIntegrationEvent
{
    public static string EventType => "SCREENING_COMPLETED";
    Guid? IIntegrationEvent.CustomerId => CustomerId;
}

public sealed record TransactionReleasedEvent(
    Guid TransactionId,
    Guid CustomerId,
    Guid CaseId
) : IIntegrationEvent
{
    public static string EventType => "TRANSACTION_RELEASED";
    Guid? IIntegrationEvent.CustomerId => CustomerId;
}

public sealed record TransactionRejectedEvent(
    Guid TransactionId,
    Guid CustomerId,
    Guid UserId,
    Guid CaseId
) : IIntegrationEvent
{
    public static string EventType => "TRANSACTION_REJECTED";
    Guid? IIntegrationEvent.CustomerId => CustomerId;
}