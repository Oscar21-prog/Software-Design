using EBank.Cards.Contracts.Enums;

namespace EBank.Cards.Domain;

public sealed class Card
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Guid AccountId { get; set; }
    public CardType Type { get; set; } = CardType.DEBIT;
    public CardStatus Status { get; set; } = CardStatus.INACTIVE;
    public string PanEncrypted { get; set; } = string.Empty;
    public string PanHash { get; set; } = string.Empty;
    public string Last4 { get; set; } = string.Empty;
    public DateOnly ExpiresAt { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public CardLimit? Limit { get; set; }
}

public sealed class CardLimit
{
    public Guid CardId { get; set; }
    public decimal PerTransactionAmount { get; set; }
    public decimal DailyAmount { get; set; }
    public Card? Card { get; set; }
}

public sealed class CardOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Guid CardId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public CardOrderStatus Status { get; set; } = CardOrderStatus.ISSUED;
    public DateTimeOffset CreatedAt { get; set; }
}
