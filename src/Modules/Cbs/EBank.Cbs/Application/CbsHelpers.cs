using System.Security.Cryptography;
using System.Text;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

internal static class Secrets
{
    public static string Sha256(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// <summary>Random URL-safe token (32 bytes).</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>BR-04: 6-digit one-time code.</summary>
    public static string NewOtpCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
}

/// <summary>Calendar day in Europe/Vilnius, as a UTC interval [Start, End) (BR-03).</summary>
internal static class VilniusDay
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vilnius");

    public static (DateTimeOffset Start, DateTimeOffset End) Of(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTime(instant, Zone);
        var midnight = new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified);
        var start = new DateTimeOffset(midnight, Zone.GetUtcOffset(midnight));
        var nextMidnight = midnight.AddDays(1);
        var end = new DateTimeOffset(nextMidnight, Zone.GetUtcOffset(nextMidnight));
        return (start.ToUniversalTime(), end.ToUniversalTime());
    }
}

/// <summary>Customer status rules (BR-08, F1, F6) applied on the CBS replica.</summary>
internal static class CustomerRules
{
    public const string Active = "ACTIVE";
    public const string Restricted = "RESTRICTED";
    public const string KycApproved = "APPROVED";

    /// <summary>Account and payment endpoints: no replica yet (onboarding) or BLOCKED/CLOSED gives CUSTOMER_NOT_ACTIVE.</summary>
    public static CustomerReplica EnsureCanUseBanking(CustomerReplica? customer)
    {
        if (customer is null || customer.Status is not (Active or Restricted))
            throw CbsErrors.CustomerNotActive();
        return customer;
    }

    /// <summary>Outgoing money and new accounts: RESTRICTED is rejected (BR-08).</summary>
    public static CustomerReplica EnsureCanDebit(CustomerReplica? customer)
    {
        EnsureCanUseBanking(customer);
        if (customer!.Status == Restricted) throw CbsErrors.CustomerRestricted();
        return customer;
    }
}

internal static class Amounts
{
    /// <summary>BR-10: amount above 0 with at most 2 decimals.</summary>
    public static void EnsureValid(decimal amount)
    {
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw CbsErrors.Validation("Amount must be above 0 with at most 2 decimals.");
    }
}

/// <summary>BR-10 field rules shared by payments and saved recipients.</summary>
internal static partial class Fields
{
    [System.Text.RegularExpressions.GeneratedRegex("^[A-Z]{4}[A-Z]{2}[A-Z0-9]{2}([A-Z0-9]{3})?$")]
    private static partial System.Text.RegularExpressions.Regex BicPattern();

    public static string Name(string? value)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.Length is < 1 or > 70) throw CbsErrors.Validation("Beneficiary name must have 1-70 characters.");
        return name;
    }

    public static string Purpose(string? value)
    {
        var purpose = value?.Trim() ?? string.Empty;
        if (purpose.Length is < 1 or > 140) throw CbsErrors.Validation("Purpose must have 1-140 characters.");
        return purpose;
    }

    public static string IbanOf(string? value)
    {
        if (!Iban.IsValid(value)) throw CbsErrors.InvalidIban(); // BR-01
        return Iban.Normalize(value!);
    }

    /// <summary>BR-10: BIC 8 or 11 characters. Null when empty.</summary>
    public static string? Bic(string? value, bool required)
    {
        var bic = value?.Replace(" ", "").Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(bic))
        {
            if (required) throw CbsErrors.Validation("A BIC of 8 or 11 characters is required for SWIFT.");
            return null;
        }
        if (!BicPattern().IsMatch(bic)) throw CbsErrors.Validation("The BIC must have 8 or 11 characters.");
        return bic;
    }

    public static string Currency(string? value)
    {
        var currency = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (!PricingService.Currencies.Contains(currency)) throw CbsErrors.Validation("Currency must be EUR, USD or GBP.");
        return currency;
    }
}

/// <summary>Writes the shared audit log (§8.8, F5). The action ends with the entity id so it can be filtered.</summary>
internal static class Audit
{
    public static void Write(ICbsRepository repository, IClock clock, Guid userId, string action, Guid entityId,
        string? oldValue, string? newValue) =>
        repository.Add(new EBank.BuildingBlocks.Audit.AuditLogEntry
        {
            Id = Guid.NewGuid(),
            Module = "cbs",
            UserId = userId.ToString(),
            OccurredAt = clock.UtcNow,
            Action = $"{action} {entityId}",
            OldValue = oldValue,
            NewValue = newValue
        });
}
