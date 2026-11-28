using EBank.BuildingBlocks.Events;

namespace EBank.Cards.Contracts.Events;

public sealed record CardTransactionAuthorizedEvent(
    Guid UserId,
    Guid CustomerId,
    Guid CardAuthorizationId,
    Guid CardId,
    Guid? TransactionId,
    string Amount,
    string Currency,
    string AmountEur,
    string MerchantName,
    string MerchantCountry,
    string CardLast4
) : IIntegrationEvent
{
    public static string EventType => "CARD_TRANSACTION_AUTHORIZED";
    Guid? IIntegrationEvent.CustomerId => CustomerId;
}

public sealed record CardBlockedEvent(
    Guid UserId,
    Guid CustomerId,
    Guid CardId,
    string CardLast4
) : IIntegrationEvent
{
    public static string EventType => "CARD_BLOCKED";
    Guid? IIntegrationEvent.CustomerId => CustomerId;
}
