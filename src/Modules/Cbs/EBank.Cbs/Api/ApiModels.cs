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

/// <summary>CustomerId is set only to open an account of a legal entity (decision D-017).</summary>
public sealed record OpenAccountRequest(AccountType Type, string? Currency, Guid? CustomerId = null);

/// <summary>Permissions is an added field: the rights of the signed-in user on the account (W-CBS-04 hides Transfer).</summary>
public sealed record AccountDto(
    Guid Id, Guid CustomerId, string Iban, string Currency, string Balance, string AvailableBalance,
    AccountType Type, AccountStatus Status, DateTimeOffset OpenedAt, IReadOnlyList<MandatePermission> Permissions)
{
    public static AccountDto From(AccountView v) => new(
        v.Account.Id, v.Account.CustomerId, v.Account.Iban, v.Account.Currency, Money.Format(v.Account.Balance),
        Money.Format(v.AvailableBalance), v.Account.Type, v.Account.Status, v.Account.OpenedAt,
        v.Permissions ?? []);
}

public sealed record TransactionRowDto(
    Guid Id, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, TransactionType Type, TransactionStatus Status,
    string Amount, string Currency, string? CounterpartyName, string? CounterpartyIban, string? CounterpartyCountry,
    string? Fee, string? FxRate, string? Purpose, Guid? PaymentId, Guid? ReferenceId)
{
    public static TransactionRowDto From(HistoryRow r) => new(
        r.TransactionId, r.CreatedAt, r.CompletedAt, r.Type, r.Status, Money.Format(r.Amount), r.Currency,
        r.CounterpartyName, r.CounterpartyIban, r.CounterpartyCountry, r.Fee is null ? null : Money.Format(r.Fee.Value),
        r.FxRate?.ToString("0.######", CultureInfo.InvariantCulture), r.Purpose, r.PaymentId, r.ReferenceId);
}

public sealed record PageDto<T>(IReadOnlyList<T> Items, int Page, int Size, int Total);

public sealed record MandateDto(Guid Id, Guid UserId, MandateRole Role, IReadOnlyList<MandatePermission> Permissions, DateTimeOffset CreatedAt)
{
    public static MandateDto From(AccountMandate m) => new(m.Id, m.UserId, m.Role, m.Permissions, m.CreatedAt);
}

public sealed record MandateItemRequest(Guid UserId, MandateRole Role, IReadOnlyList<MandatePermission>? Permissions);
public sealed record ReplaceMandatesRequest(bool DualSignatureRequired, IReadOnlyList<MandateItemRequest>? Mandates);

public sealed record RejectPaymentRequest(string? Reason);

public sealed record BeneficiaryRequest(string? Name, string? Iban, string? SwiftBic);
public sealed record BeneficiaryDto(Guid Id, string Name, string Iban, string? SwiftBic, DateTimeOffset CreatedAt)
{
    public static BeneficiaryDto From(Beneficiary b) => new(b.Id, b.Name, b.Iban, b.SwiftBic, b.CreatedAt);
}

public sealed record AdminStatusRequest(AccountStatus Status, string? Reason);
public sealed record AdminSettingsRequest(string? DailyLimit, string? Reason);
public sealed record AuditEntryDto(DateTimeOffset OccurredAt, string UserId, string Action, string? OldValue, string? NewValue);
public sealed record AdminAccountDto(
    AccountDto Account, AccountSettingsDto Settings, int ActiveHoldCount, string ActiveHoldTotal,
    IReadOnlyList<AuditEntryDto> AuditLog)
{
    public static AdminAccountDto From(AdminAccountView v) => new(
        AccountDto.From(new AccountView(v.Account, v.AvailableBalance)),
        new AccountSettingsDto(Money.Format(v.Settings.DailyLimit), v.Settings.DualSignatureRequired),
        v.ActiveHoldCount, Money.Format(v.ActiveHoldTotal),
        v.AuditLog.Select(e => new AuditEntryDto(e.OccurredAt, e.UserId, e.Action.Split(' ')[0], e.OldValue, e.NewValue)).ToList());
}

public sealed record IncomingPaymentRequest(
    PaymentType Type, string? TargetIban, string? Amount, string? Currency, string? SenderName, string? SenderIban,
    string? SenderBic, string? Purpose, string? MessageId);

public sealed record AccountSettingsDto(string DailyLimit, bool DualSignatureRequired);
public sealed record AccountDetailsDto(AccountDto Account, AccountSettingsDto Settings);

public sealed record CreatePaymentRequest(
    Guid SourceAccountId, PaymentType Type, string? BeneficiaryName, string? BeneficiaryIban,
    string? BeneficiaryBic, string? Amount, string? Currency, string? Purpose, bool SaveBeneficiary);

/// <summary>
/// Payment with fee, fxRate and totalDebit (PAY-06). CreatedById, ExpiresAt, ApprovedById and RejectionReason are
/// added for the Pending approvals screen (W-CBS-08: creator, creation time and expiry).
/// </summary>
public sealed record PaymentDto(
    Guid Id, Guid SourceAccountId, PaymentType Type, string BeneficiaryName, string BeneficiaryIban,
    string? BeneficiaryBic, string Amount, string Currency, string Purpose, string Fee, string? FxRate,
    string TotalDebit, PaymentStatus Status, TransactionStatus? TransactionStatus, DateTimeOffset CreatedAt,
    Guid CreatedById, DateTimeOffset? ExpiresAt, Guid? ApprovedById, string? RejectionReason)
{
    public static PaymentDto From(PaymentView v) => new(
        v.Payment.Id, v.Payment.SourceAccountId, v.Payment.Type, v.Payment.BeneficiaryName, v.Payment.BeneficiaryIban,
        v.Payment.BeneficiaryBic, Money.Format(v.Payment.Amount), v.Payment.Currency, v.Payment.Purpose,
        Money.Format(v.Payment.Fee), v.Payment.FxRate?.ToString("0.######", CultureInfo.InvariantCulture),
        Money.Format(v.Payment.TotalDebit), v.Payment.Status, v.TransactionStatus, v.Payment.CreatedAt,
        v.Payment.CreatedById, v.Payment.ExpiresAt, v.Payment.ApprovedById, v.Payment.RejectionReason);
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
internal sealed record CurrentUser(Guid UserId, Guid? CustomerId, Guid SessionId, string? Role = null)
{
    public Guid RequireCustomerId() => CustomerId ?? throw CbsErrors.CustomerNotActive();

    public static CurrentUser From(ClaimsPrincipal principal)
    {
        var sub = principal.FindFirstValue(CbsClaims.Subject) ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var sid = principal.FindFirstValue(CbsClaims.SessionId);
        var customer = principal.FindFirstValue(CbsClaims.CustomerId);
        var role = principal.FindFirstValue(CbsClaims.Role) ?? principal.FindFirstValue(ClaimTypes.Role);
        if (!Guid.TryParse(sub, out var userId) || !Guid.TryParse(sid, out var sessionId))
            throw CbsErrors.SessionExpired();
        return new CurrentUser(userId, Guid.TryParse(customer, out var c) ? c : null, sessionId, role);
    }
}
