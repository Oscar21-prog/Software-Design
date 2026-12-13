using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

/// <summary>
/// What a signed-in user may do on one account. An individual owns their accounts and has every right. Accounts of a
/// legal entity are used only through an AccountMandate (CBS-02): role ACCOUNTANT, DIRECTOR or ADMIN and the
/// permissions VIEW, CREATE_PAYMENTS and APPROVE_PAYMENTS (§8.8). Decision D-016.
/// </summary>
public sealed record AccountAccess(Account Account, bool IsOwner, AccountMandate? Mandate)
{
    public bool CanView => IsOwner || Mandate is not null;
    public bool CanCreatePayments => IsOwner || (Mandate?.Has(MandatePermission.CREATE_PAYMENTS) ?? false);
    public bool CanApprovePayments => Mandate?.Has(MandatePermission.APPROVE_PAYMENTS) ?? false;
    public bool IsMandateAdmin => Mandate?.Role == MandateRole.ADMIN;
}

public sealed class AccessService(ICbsRepository repository)
{
    /// <summary>Returns the access of the user, or ACCOUNT_NOT_FOUND ("no such account or no access", §8.10.4).</summary>
    public async Task<AccountAccess> GetAsync(Guid userId, Guid? customerId, Guid accountId, CancellationToken ct = default)
    {
        var account = await repository.GetAccountAsync(accountId, ct) ?? throw CbsErrors.AccountNotFound();
        var isOwner = customerId is not null && account.CustomerId == customerId;
        var mandate = isOwner ? null : await repository.GetActiveMandateAsync(accountId, userId, ct);
        var access = new AccountAccess(account, isOwner, mandate);
        if (!access.CanView) throw CbsErrors.AccountNotFound();
        return access;
    }

    /// <summary>All accounts the user can see: own accounts and accounts with an active mandate.</summary>
    public async Task<IReadOnlyList<AccountAccess>> ListAsync(Guid userId, Guid? customerId, CancellationToken ct = default)
    {
        var result = new List<AccountAccess>();
        if (customerId is not null)
            result.AddRange((await repository.ListAccountsByCustomerAsync(customerId.Value, ct))
                .Select(a => new AccountAccess(a, true, null)));

        foreach (var mandate in await repository.ListActiveMandatesByUserAsync(userId, ct))
        {
            if (result.Any(r => r.Account.Id == mandate.AccountId)) continue;
            var account = await repository.GetAccountAsync(mandate.AccountId, ct);
            if (account is not null) result.Add(new AccountAccess(account, false, mandate));
        }
        return result.OrderBy(r => r.Account.OpenedAt).ToList();
    }
}
