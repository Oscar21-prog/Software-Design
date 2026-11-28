using System.Globalization;
using System.Security.Claims;
using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Api;

// Request and response bodies of spec §8.10.1. Money is a string with two decimals (§3.2).

public sealed record LoginRequest(string? Email, string? Password, string? DeviceName);
public sealed record LoginResponse(Guid ChallengeId);
public sealed record VerifyLoginRequest(Guid ChallengeId, string? Code);
public sealed record RefreshRequest(string? RefreshToken);
public sealed record CreateChallengeRequest(OtpPurpose Purpose, Guid ReferenceId);
public sealed record ChallengeResponse(Guid ChallengeId);
public sealed record VerifyChallengeRequest(string? Code);
public sealed record ScaTokenResponse(string ScaToken);

public sealed record OpenAccountRequest(AccountType Type, string? Currency);

public sealed record AccountDto(
    Guid Id, Guid CustomerId, string Iban, string Currency, string Balance, string AvailableBalance,
    AccountType Type, AccountStatus Status, DateTimeOffset OpenedAt)
{
    public static AccountDto From(AccountView v) => new(
        v.Account.Id, v.Account.CustomerId, v.Account.Iban, v.Account.Currency, Money.Format(v.Account.Balance),
        Money.Format(v.AvailableBalance), v.Account.Type, v.Account.Status, v.Account.OpenedAt);
}

public sealed record AccountSettingsDto(string DailyLimit, bool DualSignatureRequired);
public sealed record AccountDetailsDto(AccountDto Account, AccountSettingsDto Settings);

public sealed record CreatePaymentRequest(
    Guid SourceAccountId, PaymentType Type, string? BeneficiaryName, string? BeneficiaryIban,
    string? BeneficiaryBic, string? Amount, string? Currency, string? Purpose, bool SaveBeneficiary);

public sealed record PaymentDto(
    Guid Id, Guid SourceAccountId, PaymentType Type, string BeneficiaryName, string BeneficiaryIban,
    string? BeneficiaryBic, string Amount, string Currency, string Purpose, string Fee, string? FxRate,
    string TotalDebit, PaymentStatus Status, TransactionStatus? TransactionStatus, DateTimeOffset CreatedAt)
{
    public static PaymentDto From(PaymentView v) => new(
        v.Payment.Id, v.Payment.SourceAccountId, v.Payment.Type, v.Payment.BeneficiaryName, v.Payment.BeneficiaryIban,
        v.Payment.BeneficiaryBic, Money.Format(v.Payment.Amount), v.Payment.Currency, v.Payment.Purpose,
        Money.Format(v.Payment.Fee), v.Payment.FxRate?.ToString("0.######", CultureInfo.InvariantCulture),
        Money.Format(v.Payment.TotalDebit), v.Payment.Status, v.TransactionStatus, v.Payment.CreatedAt);
}

internal static class Money
{
    public static string Format(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);

    public static decimal Parse(string? value) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            ? amount
            : throw CbsErrors.Validation("Amount must be a string with up to two decimals, for example \"125.00\".");
}

/// <summary>Reads the claims written by <see cref="TokenService"/>.</summary>
internal sealed record CurrentUser(Guid UserId, Guid? CustomerId, Guid SessionId)
{
    public Guid RequireCustomerId() => CustomerId ?? throw CbsErrors.CustomerNotActive();

    public static CurrentUser From(ClaimsPrincipal principal)
    {
        var sub = principal.FindFirstValue(CbsClaims.Subject) ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var sid = principal.FindFirstValue(CbsClaims.SessionId);
        var customer = principal.FindFirstValue(CbsClaims.CustomerId);
        if (!Guid.TryParse(sub, out var userId) || !Guid.TryParse(sid, out var sessionId))
            throw CbsErrors.SessionExpired();
        return new CurrentUser(userId, Guid.TryParse(customer, out var c) ? c : null, sessionId);
    }
}
