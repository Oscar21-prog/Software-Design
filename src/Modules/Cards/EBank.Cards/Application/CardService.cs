using EBank.BuildingBlocks.Time;
using EBank.Cards.Contracts.Enums;
using EBank.Cards.Domain;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Internal;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;

namespace EBank.Cards.Application;

public sealed class CardService(
    ICardsRepository repository,
    ICrmInternalApi crm,
    ICbsInternalApi cbs,
    CardPanGenerator panGenerator,
    IClock clock)
{
    public async Task<CardOrderView> OrderDebitCardAsync(
        Guid customerId,
        string? idempotencyKey,
        Guid accountId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw CardsErrors.Validation("The Idempotency-Key header is required.");
        if (idempotencyKey.Length > 200)
            throw CardsErrors.Validation("The Idempotency-Key header cannot exceed 200 characters.");

        var existingOrder = await repository.GetOrderByIdempotencyKeyAsync(customerId, idempotencyKey, ct);
        if (existingOrder is not null)
            return new CardOrderView(existingOrder.Id, existingOrder.CardId, existingOrder.Status, existingOrder.CreatedAt);

        var customer = await crm.GetCustomerByIdAsync(customerId, ct)
            ?? throw CardsErrors.CustomerNotEligible();
        if (customer.Status != CustomerStatus.ACTIVE)
            throw CardsErrors.CustomerNotEligible();

        var account = await cbs.GetAccountAsync(accountId, ct)
            ?? throw CardsErrors.AccountNotFound();
        if (account.CustomerId != customerId)
            throw CardsErrors.AccountNotOpen();
        if (account.Status != AccountStatus.OPEN || account.Currency != "EUR")
            throw CardsErrors.AccountNotOpen();

        var now = clock.UtcNow;
        var issuedMonth = new DateOnly(now.Year, now.Month, 1).AddMonths(36);
        var card = new Card
        {
            CustomerId = customerId,
            AccountId = accountId,
            Type = CardType.DEBIT,
            Status = CardStatus.INACTIVE,
            IssuedAt = now,
            ExpiresAt = issuedMonth.AddMonths(1).AddDays(-1)
        };
        var pan = panGenerator.Generate();
        card.PanEncrypted = pan.EncryptedPan;
        card.PanHash = pan.PanHash;
        card.Last4 = pan.Last4;

        var limit = new CardLimit
        {
            CardId = card.Id,
            PerTransactionAmount = 500m,
            DailyAmount = 1500m
        };
        card.Limit = limit;
        var order = new CardOrder
        {
            CustomerId = customerId,
            CardId = card.Id,
            IdempotencyKey = idempotencyKey,
            Status = CardOrderStatus.ISSUED,
            CreatedAt = now
        };

        repository.Add(card, limit, order);
        await repository.SaveChangesAsync(ct);
        return new CardOrderView(order.Id, card.Id, order.Status, order.CreatedAt);
    }

    public async Task<IReadOnlyList<CardView>> ListCardsAsync(Guid customerId, CancellationToken ct = default)
    {
        var cards = await repository.ListCardsAsync(customerId, ct);
        return cards.Select(CardView.From).ToArray();
    }

    public async Task<CardDetailsView> GetCardAsync(Guid customerId, Guid cardId, CancellationToken ct = default)
    {
        var card = await repository.GetCardAsync(customerId, cardId, ct)
            ?? throw CardsErrors.CardNotFound();
        return CardDetailsView.From(card);
    }

    public async Task<CardView> ActivateAsync(
        Guid customerId,
        Guid cardId,
        string? scaToken,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(scaToken))
            throw CardsErrors.ScaCodeInvalid();

        var card = await repository.GetCardAsync(customerId, cardId, ct)
            ?? throw CardsErrors.CardNotFound();
        if (card.Status != CardStatus.INACTIVE)
            throw CardsErrors.InvalidState();
        var customer = await crm.GetCustomerByIdAsync(customerId, ct)
            ?? throw CardsErrors.CustomerNotEligible();
        if (customer.Status != CustomerStatus.ACTIVE)
            throw CardsErrors.CustomerNotEligible();

        var validation = await cbs.ValidateScaTokenAsync(
            new ValidateScaTokenRequest(scaToken, OtpPurpose.CARD_ACTIVATION, cardId), ct);
        if (!validation.Valid)
            throw CardsErrors.ScaCodeInvalid();

        card.Status = CardStatus.ACTIVE;
        await repository.SaveChangesAsync(ct);
        return CardView.From(card);
    }
}

public sealed record CardOrderView(Guid Id, Guid CardId, CardOrderStatus Status, DateTimeOffset CreatedAt);

public sealed record CardView(
    Guid Id,
    CardType Type,
    string Last4,
    CardStatus Status,
    DateOnly ExpiresAt,
    Guid AccountId)
{
    public static CardView From(Card card) =>
        new(card.Id, card.Type, card.Last4, card.Status, card.ExpiresAt, card.AccountId);
}

public sealed record CardDetailsView(CardView Card, string PerTransactionAmount, string DailyAmount)
{
    public static CardDetailsView From(Card card)
    {
        var limit = card.Limit ?? throw CardsErrors.CardLimitMissing();
        return new CardDetailsView(
            CardView.From(card),
            limit.PerTransactionAmount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            limit.DailyAmount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
    }
}
