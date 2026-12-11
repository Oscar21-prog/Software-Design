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
    public Guid? ReplacesCardId { get; set; }
    public decimal? CreditLimit { get; set; }
    public decimal OutstandingAmount { get; set; }
    public decimal PendingAmount { get; set; }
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
    public Guid? CardId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public CardOrderStatus Status { get; set; } = CardOrderStatus.ISSUED;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CardAuthorization
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string NetworkRequestId { get; set; } = string.Empty;
    public Guid CardId { get; set; }
    public Guid CustomerId { get; set; }
    public decimal Amount { get; set; }
    public decimal? FinalAmount { get; set; }
    public string Currency { get; set; } = "EUR";
    public string MerchantName { get; set; } = string.Empty;
    public string MerchantCountry { get; set; } = string.Empty;
    public AuthorizationStatus Status { get; set; } = AuthorizationStatus.PENDING;
    public string? DeclineReason { get; set; }
    public Guid? HoldId { get; set; }
    public Guid? TransactionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class CardRepayment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CardId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid AccountId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public RepaymentStatus Status { get; set; } = RepaymentStatus.PENDING;
    public DateTimeOffset CreatedAt { get; set; }
}
