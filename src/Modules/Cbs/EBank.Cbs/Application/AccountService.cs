using System.Security.Cryptography;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

/// <summary>An account with its available balance (BR-02) and the rights of the user who reads it.</summary>
public sealed record AccountView(Account Account, decimal AvailableBalance, IReadOnlyList<MandatePermission>? Permissions = null)
{
    public static IReadOnlyList<MandatePermission> AllPermissions { get; } =
        [MandatePermission.VIEW, MandatePermission.CREATE_PAYMENTS, MandatePermission.APPROVE_PAYMENTS];

    public static IReadOnlyList<MandatePermission> Of(AccountAccess access) =>
        access.IsOwner ? [MandatePermission.VIEW, MandatePermission.CREATE_PAYMENTS] : access.Mandate!.Permissions;
}

/// <summary>Available balance (BR-02) and daily limit (BR-03), shared by holds and payments.</summary>
public sealed class BalanceService(ICbsRepository repository, IClock clock)
{
    /// <summary>BR-02: available balance = balance - sum(ACTIVE holds).</summary>
    public async Task<decimal> GetAvailableBalanceAsync(Account account, CancellationToken ct = default) =>
        account.Balance - await repository.SumActiveHoldsAsync(account.Id, ct);

    /// <summary>
    /// BR-02 and BR-03: throws INSUFFICIENT_FUNDS if available &lt; amount, and DAILY_LIMIT_EXCEEDED if
    /// completed payments + ACTIVE holds of today (Europe/Vilnius) + amountEur exceed AccountSettings.dailyLimit.
    /// </summary>
    public async Task EnsureCanReserveAsync(Account account, decimal amount, decimal amountEur, CancellationToken ct = default)
    {
        if (await GetAvailableBalanceAsync(account, ct) < amount)
            throw CbsErrors.InsufficientFunds();

        var settings = await repository.GetSettingsAsync(account.Id, ct);
        var limit = settings?.DailyLimit ?? AccountSettings.DefaultDailyLimit;
        var (start, end) = VilniusDay.Of(clock.UtcNow);
        var used = await repository.SumCompletedDebitsAsync(account.Id, start, end, ct)
                   + await repository.SumActiveHoldsAsync(account.Id, ct);
        if (used + amountEur > limit)
            throw CbsErrors.DailyLimitExceeded();
    }
}

/// <summary>
/// CBS-01 / F1 steps 1-2: account opening with IBAN generation, account list and details.
/// A legal-entity account is opened by the company's registered user, who becomes its first ADMIN (decision D-017).
/// </summary>
public sealed class AccountService(
    ICbsRepository repository, BalanceService balances, AccessService access, IEventBus eventBus, IClock clock)
{
    public async Task<AccountView> OpenAsync(Guid customerId, AccountType type, string currency, CancellationToken ct = default) =>
        await OpenAsync(Guid.Empty, customerId, type, currency, null, ct);

    /// <param name="userId">The signed-in user.</param>
    /// <param name="customerId">The user's own (individual) customer.</param>
    /// <param name="companyCustomerId">Set to open an account of a legal entity (F1 step 1 for legal entities).</param>
    public async Task<AccountView> OpenAsync(Guid userId, Guid customerId, AccountType type, string currency,
        Guid? companyCustomerId, CancellationToken ct = default)
    {
        var ownerId = companyCustomerId ?? customerId;
        var customer = await repository.GetCustomerReplicaAsync(ownerId, ct);
        if (companyCustomerId is not null && (customer is null || !customer.IsLegalEntity || customer.UserId != userId))
            throw CbsErrors.PermissionDenied();
        CustomerRules.EnsureCanDebit(customer); // F1 alternative 1D: RESTRICTED is rejected
        if (customer!.Status != CustomerRules.Active || customer.KycStatus != CustomerRules.KycApproved)
            throw CbsErrors.CustomerNotActive();

        currency = Fields.Currency(currency);
        if (!Enum.IsDefined(type))
            throw CbsErrors.Validation("Account type must be CURRENT or SAVINGS.");

        var now = clock.UtcNow;
        var account = new Account
        {
            Id = Guid.NewGuid(),
            CustomerId = ownerId,
            Iban = await NewUniqueIbanAsync(ct),
            Currency = currency,
            Balance = 0m,
            Type = type,
            Status = AccountStatus.OPEN,
            OpenedAt = now
        };
        repository.Add(account, new AccountSettings { AccountId = account.Id });

        AccountMandate? adminMandate = null;
        if (customer.IsLegalEntity)
        {
            // F1 alternative 1C needs an ADMIN on every company account: the opener is the first one.
            adminMandate = new AccountMandate
            {
                Id = Guid.NewGuid(), AccountId = account.Id, UserId = customer.UserId, Role = MandateRole.ADMIN,
                Permissions = [.. AccountView.AllPermissions], CreatedAt = now
            };
            repository.Add(adminMandate);
        }
        await repository.SaveChangesAsync(ct);

        await eventBus.PublishAsync("cbs",
            new AccountOpenedEvent(customer.UserId, ownerId, account.Id, account.Iban, account.Currency, account.Type), ct);
        if (adminMandate is not null)
            await eventBus.PublishAsync("cbs", new MandateChangedEvent(adminMandate.UserId, account.Id, account.Iban,
                adminMandate.Role, adminMandate.Permissions), ct);

        return new AccountView(account, 0m, adminMandate?.Permissions ?? AccountView.Of(new AccountAccess(account, true, null)));
    }

    /// <summary>GET /api/v1/accounts: own accounts with availableBalance.</summary>
    public async Task<IReadOnlyList<AccountView>> ListAsync(Guid customerId, CancellationToken ct = default) =>
        await ListAsync(Guid.Empty, customerId, ct);

    /// <summary>GET /api/v1/accounts: own accounts and accounts with a mandate, with availableBalance.</summary>
    public async Task<IReadOnlyList<AccountView>> ListAsync(Guid userId, Guid customerId, CancellationToken ct = default)
    {
        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        var result = new List<AccountView>();
        foreach (var item in await access.ListAsync(userId, customerId, ct))
            result.Add(new AccountView(item.Account, await balances.GetAvailableBalanceAsync(item.Account, ct), AccountView.Of(item)));
        return result;
    }

    /// <summary>GET /api/v1/accounts/{id}: account details and settings. Another customer's account is ACCOUNT_NOT_FOUND.</summary>
    public async Task<(AccountView Account, AccountSettings Settings)> GetAsync(Guid customerId, Guid accountId, CancellationToken ct = default) =>
        await GetAsync(Guid.Empty, customerId, accountId, ct);

    public async Task<(AccountView Account, AccountSettings Settings)> GetAsync(Guid userId, Guid customerId, Guid accountId, CancellationToken ct = default)
    {
        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        var item = await access.GetAsync(userId, customerId, accountId, ct);
        var settings = await repository.GetSettingsAsync(accountId, ct) ?? new AccountSettings { AccountId = accountId };
        return (new AccountView(item.Account, await balances.GetAvailableBalanceAsync(item.Account, ct), AccountView.Of(item)), settings);
    }

    private async Task<string> NewUniqueIbanAsync(CancellationToken ct)
    {
        for (var i = 0; i < 10; i++)
        {
            var iban = Iban.Generate(() => RandomNumberGenerator.GetInt32(0, 10));
            if (!await repository.IbanExistsAsync(iban, ct)) return iban;
        }
        throw new InvalidOperationException("Could not generate a unique IBAN.");
    }
}
