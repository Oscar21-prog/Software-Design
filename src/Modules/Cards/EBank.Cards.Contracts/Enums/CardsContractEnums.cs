using System.Text.Json.Serialization;

namespace EBank.Cards.Contracts.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CardType
{
    DEBIT,
    CREDIT
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CardStatus
{
    INACTIVE,
    ACTIVE,
    TEMP_BLOCKED,
    PERM_BLOCKED,
    EXPIRED,
    CANCELLED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CardOrderStatus
{
    ISSUED,
    SUBMITTED,
    REJECTED,
    FAILED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AuthorizationStatus
{
    PENDING,
    APPROVED,
    DECLINED,
    COMPLETED,
    CANCELLED,
    EXPIRED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RepaymentStatus
{
    PENDING,
    COMPLETED,
    FAILED
}
