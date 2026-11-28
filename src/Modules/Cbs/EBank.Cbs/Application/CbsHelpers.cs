using System.Security.Cryptography;
using System.Text;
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

    /// <summary>
    /// Amount in EUR without markup (BR-14). Exchange rates arrive with PAY-06; until then only EUR is supported.
    /// </summary>
    public static decimal ToEur(decimal amount, string currency) =>
        currency == "EUR"
            ? amount
            : throw CbsErrors.Validation("Only EUR amounts are supported until exchange rates (PAY-06) are available.");
}
