using System.Globalization;
using EBank.BuildingBlocks.Audit;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

/// <summary>The account box of W-CBS-10: IBAN, status, customer, balance, number and total of ACTIVE holds.</summary>
public sealed record AdminAccountView(
    Account Account, AccountSettings Settings, decimal AvailableBalance, int ActiveHoldCount, decimal ActiveHoldTotal,
    IReadOnlyList<AuditLogEntry> AuditLog);

/// <summary>
/// CBS-05 / F5: account administration by employees with role SUPPORT or ADMIN: freeze, unfreeze, close and daily limit.
/// Every change needs a reason and is written to the audit log.
/// </summary>
public sealed class AdminAccountService(ICbsRepository repository, BalanceService balances, IEventBus eventBus, IClock clock)
{
    public static readonly string[] AllowedRoles = ["SUPPORT", "ADMIN"];
    public const decimal AdminOnlyLimit = 100_000m; // F5 alternative 5C
    public const int AuditRows = 20;

    public async Task<AdminAccountView> GetAsync(Guid accountId, CancellationToken ct = default)
    {
        var account = await repository.GetAccountAsync(accountId, ct) ?? throw CbsErrors.AccountNotFound();
        return await ViewAsync(account, ct);
    }

    public async Task<AdminAccountView> FindByIbanAsync(string iban, CancellationToken ct = default)
    {
        var account = Iban.IsValid(iban) ? await repository.GetAccountByIbanAsync(Iban.Normalize(iban), ct) : null;
        return account is null ? throw CbsErrors.AccountNotFound() : await ViewAsync(account, ct);
    }

    /// <summary>PATCH /api/v1/admin/accounts/{id}/status: FROZEN, OPEN (unfreeze) or CLOSED.</summary>
    public async Task<Account> ChangeStatusAsync(Guid employeeUserId, string role, Guid accountId, AccountStatus newStatus,
        string? reason, CancellationToken ct = default)
    {
        EnsureRole(role);
        var text = Reason(reason);
        var account = await repository.GetAccountAsync(accountId, ct) ?? throw CbsErrors.AccountNotFound();
        var old = account.Status;

        var allowed = (old, newStatus) switch
        {
            (AccountStatus.OPEN, AccountStatus.FROZEN) => true,
            (AccountStatus.FROZEN, AccountStatus.OPEN) => true,
            (AccountStatus.OPEN or AccountStatus.FROZEN, AccountStatus.CLOSED) => true,
            _ => false
        };
        if (!allowed) throw CbsErrors.InvalidState($"An account in status {old} cannot be changed to {newStatus}."); // 5B

        if (newStatus == AccountStatus.CLOSED
            && (account.Balance != 0m || await repository.CountActiveHoldsAsync(account.Id, ct) > 0))
            throw CbsErrors.AccountNotEmpty(); // BR-09, 5A

        account.Status = newStatus;
        account.Version++;
        Audit.Write(repository, clock, employeeUserId, "ACCOUNT_STATUS_CHANGED", account.Id, old.ToString(), $"{newStatus}: {text}");
        await repository.SaveChangesAsync(ct);

        var owner = await repository.GetCustomerReplicaAsync(account.CustomerId, ct);
        await eventBus.PublishAsync("cbs", new AccountStatusChangedEvent(owner?.UserId ?? Guid.Empty, account.CustomerId,
            account.Id, account.Iban, old, newStatus), ct);
        return account;
    }

    /// <summary>PATCH /api/v1/admin/accounts/{id}/settings: daily limit; above EUR 100,000 only ADMIN (5C).</summary>
    public async Task<AccountSettings> ChangeDailyLimitAsync(Guid employeeUserId, string role, Guid accountId,
        decimal dailyLimit, string? reason, CancellationToken ct = default)
    {
        EnsureRole(role);
        var text = Reason(reason);
        Amounts.EnsureValid(dailyLimit);
        if (dailyLimit > AdminOnlyLimit && role != "ADMIN") throw CbsErrors.PermissionDenied();

        var account = await repository.GetAccountAsync(accountId, ct) ?? throw CbsErrors.AccountNotFound();
        if (account.Status == AccountStatus.CLOSED) throw CbsErrors.AccountNotOpen();
        var settings = await repository.GetSettingsAsync(accountId, ct) ?? throw CbsErrors.InvalidState("The account has no settings.");

        var old = settings.DailyLimit;
        settings.DailyLimit = dailyLimit;
        Audit.Write(repository, clock, employeeUserId, "DAILY_LIMIT_CHANGED", account.Id,
            Money(old), $"{Money(dailyLimit)}: {text}");
        await repository.SaveChangesAsync(ct);
        return settings;
    }

    private async Task<AdminAccountView> ViewAsync(Account account, CancellationToken ct)
    {
        var settings = await repository.GetSettingsAsync(account.Id, ct) ?? new AccountSettings { AccountId = account.Id };
        var holdTotal = await repository.SumActiveHoldsAsync(account.Id, ct);
        return new AdminAccountView(account, settings, await balances.GetAvailableBalanceAsync(account, ct),
            await repository.CountActiveHoldsAsync(account.Id, ct), holdTotal,
            await repository.ListAuditAsync(account.Id, AuditRows, ct));
    }

    public static void EnsureRole(string? role)
    {
        if (role is null || !AllowedRoles.Contains(role)) throw CbsErrors.PermissionDenied();
    }

    private static string Reason(string? reason)
    {
        var text = reason?.Trim() ?? string.Empty;
        if (text.Length is < 1 or > 500) throw CbsErrors.Validation("A reason of 1-500 characters is required.");
        return text;
    }

    private static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
}
