using System.Security.Cryptography;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

public sealed record AccountView(Account Account, decimal AvailableBalance);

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

/// <summary>CBS-01 / F1 steps 1-2: account opening with IBAN generation, own account list and details.</summary>
public sealed class AccountService(ICbsRepository repository, BalanceService balances, IEventBus eventBus, IClock clock)
{
    private static readonly string[] Currencies = ["EUR", "USD", "GBP"];

    public async Task<AccountView> OpenAsync(Guid customerId, AccountType type, string currency, CancellationToken ct = default)
    {
        var customer = await repository.GetCustomerReplicaAsync(customerId, ct);
        CustomerRules.EnsureCanDebit(customer); // F1 alternative 1D: RESTRICTED is rejected
        if (customer!.Status != CustomerRules.Active || customer.KycStatus != CustomerRules.KycApproved)
            throw CbsErrors.CustomerNotActive();

        currency = (currency ?? string.Empty).Trim().ToUpperInvariant();
        if (!Currencies.Contains(currency))
            throw CbsErrors.Validation("Currency must be EUR, USD or GBP.");
        if (!Enum.IsDefined(type))
            throw CbsErrors.Validation("Account type must be CURRENT or SAVINGS.");

        var account = new Account
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            Iban = await NewUniqueIbanAsync(ct),
            Currency = currency,
            Balance = 0m,
            Type = type,
            Status = AccountStatus.OPEN,
            OpenedAt = clock.UtcNow
        };
        repository.Add(account, new AccountSettings { AccountId = account.Id });
        await repository.SaveChangesAsync(ct);

        await eventBus.PublishAsync("cbs",
            new AccountOpenedEvent(customer.UserId, customerId, account.Id, account.Iban, account.Currency, account.Type), ct);
        return new AccountView(account, 0m);
    }

    /// <summary>GET /api/v1/accounts: own accounts with availableBalance.</summary>
    public async Task<IReadOnlyList<AccountView>> ListAsync(Guid customerId, CancellationToken ct = default)
    {
        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        var result = new List<AccountView>();
        foreach (var account in await repository.ListAccountsByCustomerAsync(customerId, ct))
            result.Add(new AccountView(account, await balances.GetAvailableBalanceAsync(account, ct)));
        return result;
    }

    /// <summary>GET /api/v1/accounts/{id}: account details and settings. Another customer's account is ACCOUNT_NOT_FOUND.</summary>
    public async Task<(AccountView Account, AccountSettings Settings)> GetAsync(Guid customerId, Guid accountId, CancellationToken ct = default)
    {
        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        var account = await repository.GetAccountAsync(accountId, ct);
        if (account is null || account.CustomerId != customerId) throw CbsErrors.AccountNotFound();
        var settings = await repository.GetSettingsAsync(accountId, ct) ?? new AccountSettings { AccountId = accountId };
        return (new AccountView(account, await balances.GetAvailableBalanceAsync(account, ct)), settings);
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
