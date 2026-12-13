using System.Text.Json.Serialization;

namespace EBank.Crm.Contracts.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CustomerType
{
    INDIVIDUAL,
    LEGAL_ENTITY
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CustomerStatus
{
    PROSPECT,
    ONBOARDING,
    ACTIVE,
    RESTRICTED,
    BLOCKED,
    CLOSED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UserStatus
{
    PENDING,
    ACTIVE,
    BLOCKED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Language
{
    LT,
    EN
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AddressType
{
    RESIDENCE,
    REGISTERED,
    MAILING
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RepRole
{
    DIRECTOR,
    ACCOUNTANT,
    PROCURATOR
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConsentPurpose
{
    DATA_PROCESSING,
    MARKETING,
    E_STATEMENTS
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ChangeType
{
    STATUS,
    PROFILE,
    CONTACT,
    CONSENT,
    STRUCTURE
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum KycStatus
{
    NONE,
    IN_PROGRESS,
    APPROVED,
    REJECTED,
    EXPIRED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RiskLevel
{
    LOW,
    MEDIUM,
    HIGH
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StatusReason
{
    KYC_EXPIRED,
    KYC_APPROVED,
    AUTHORITY_REQUEST,
    SUSPECTED_FRAUD,
    CUSTOMER_REQUEST,
    DECEASED,
    OTHER
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SensitiveFieldGroup
{
    NAME,
    PERSONAL_CODE,
    DATE_OF_BIRTH,
    NATIONALITY,
    ADDRESS,
    STRUCTURE
}
