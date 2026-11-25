using EBank.Crm.Contracts.Enums;

namespace EBank.Crm.Domain;

public sealed class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public UserStatus Status { get; set; } = UserStatus.PENDING;
    public int FailedLogins { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Customer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public CustomerType Type { get; set; } = CustomerType.INDIVIDUAL;
    public CustomerStatus Status { get; set; } = CustomerStatus.PROSPECT;
    public CustomerStatus? StatusBeforeBlock { get; set; }
    public KycStatus KycStatus { get; set; } = KycStatus.NONE;
    public RiskLevel RiskLevel { get; set; } = RiskLevel.LOW;
    public string DisplayName { get; set; } = string.Empty;
    public long Version { get; set; } = 1;
    public StatusReason? StatusReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PersonProfile
{
    public Guid CustomerId { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? PersonalCode { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public string? Nationality { get; set; }
    public string? ResidenceCountry { get; set; }
    public string Phone { get; set; } = string.Empty;
    public Language Language { get; set; } = Language.EN;
}

public sealed class Address
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public AddressType Type { get; set; } = AddressType.RESIDENCE;
    public string Street { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string PostalCode { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
}

public sealed class Consent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public ConsentPurpose Purpose { get; set; }
    public bool Granted { get; set; }
    public DateTimeOffset GrantedAt { get; set; }
}

public sealed class RegistrationSession
{
    public string Token { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    public Guid CustomerId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public bool IsCompleted { get; set; }
}

public enum ActorType
{
    CUSTOMER,
    EMPLOYEE,
    SYSTEM
}

public sealed class CustomerChangeLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public ChangeType ChangeType { get; set; }
    public string Field { get; set; } = string.Empty;
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string? Reason { get; set; }
    public string Actor { get; set; } = string.Empty;
    public ActorType ActorType { get; set; } = ActorType.CUSTOMER;
    public DateTimeOffset CreatedAt { get; set; }
}

