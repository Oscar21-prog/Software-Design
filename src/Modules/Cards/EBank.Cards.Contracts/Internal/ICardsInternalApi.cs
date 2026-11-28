using EBank.Cards.Contracts.Enums;

namespace EBank.Cards.Contracts.Internal;

/// <summary>
/// Spec §9.9.3: internal endpoints exposed by Cards in modular-monolith form.
/// </summary>
public interface ICardsInternalApi
{
    Task<IReadOnlyList<CustomerCardResponse>> GetCustomerCardsAsync(
        Guid customerId,
        CancellationToken ct = default);

    Task<IReadOnlyList<CompletedCreditPurchaseResponse>> GetCompletedCreditPurchasesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct = default);
}

public sealed record CustomerCardResponse(
    Guid Id,
    CardType Type,
    string Last4,
    CardStatus Status,
    DateOnly ExpiresAt);

public sealed record CompletedCreditPurchaseResponse(
    Guid AuthorizationId,
    Guid CardId,
    Guid CustomerId,
    string FinalAmount,
    string Currency,
    DateTimeOffset CompletedAt);
