using System.Text.Json;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

public sealed record MandateItem(Guid UserId, MandateRole Role, IReadOnlyList<MandatePermission> Permissions);

/// <summary>
/// CBS-02 / F1 steps 3-4: corporate mandates and the dual-signature setting of a legal-entity account.
/// PUT replaces the whole list (§8.10.1) after a one-time code (purpose MANDATE_CHANGE, referenceId = account id).
/// </summary>
public sealed class MandateService(
    ICbsRepository repository, AccessService access, ScaService sca, IEventBus eventBus, IClock clock)
{
    /// <summary>GET /api/v1/accounts/{id}/mandates: any user with access to the account can read the list.</summary>
    public async Task<IReadOnlyList<AccountMandate>> ListAsync(Guid userId, Guid customerId, Guid accountId, CancellationToken ct = default)
    {
        await access.GetAsync(userId, customerId, accountId, ct);
        return await repository.ListActiveMandatesAsync(accountId, ct);
    }

    /// <summary>PUT /api/v1/accounts/{id}/mandates (SCA). Only a user with the role ADMIN on the account.</summary>
    public async Task<IReadOnlyList<AccountMandate>> ReplaceAsync(Guid userId, Guid customerId, Guid accountId,
        bool dualSignatureRequired, IReadOnlyList<MandateItem> items, string? scaToken, CancellationToken ct = default)
    {
        var rights = await access.GetAsync(userId, customerId, accountId, ct);
        if (!rights.IsMandateAdmin) throw CbsErrors.PermissionDenied();
        var owner = await repository.GetCustomerReplicaAsync(rights.Account.CustomerId, ct);
        if (owner is null || !owner.IsLegalEntity)
            throw CbsErrors.InvalidState("Mandates are available only for accounts of a legal entity.");
        if (rights.Account.Status == AccountStatus.CLOSED) throw CbsErrors.AccountNotOpen();

        // Field rules
        if (items is null || items.Count == 0) throw CbsErrors.LastAdmin("The account must keep at least one user with the role ADMIN.");
        if (items.Select(i => i.UserId).Distinct().Count() != items.Count)
            throw CbsErrors.Validation("Each user can have only one mandate on an account.");
        foreach (var item in items)
        {
            if (item.UserId == Guid.Empty || !Enum.IsDefined(item.Role) || item.Permissions is null
                || item.Permissions.Any(p => !Enum.IsDefined(p)))
                throw CbsErrors.Validation("Each mandate needs userId, role and permissions.");
        }

        // F1 alternative 1C: the account keeps an ADMIN, and an approver when dual signature is on.
        if (!items.Any(i => i.Role == MandateRole.ADMIN))
            throw CbsErrors.LastAdmin("The account must keep at least one user with the role ADMIN.");
        if (dualSignatureRequired && !items.Any(i => i.Permissions.Contains(MandatePermission.APPROVE_PAYMENTS)))
            throw CbsErrors.LastAdmin("Dual signature needs at least one user with the permission APPROVE_PAYMENTS.");

        // F1 alternative 1A: every mandate user is ACTIVE with KYC APPROVED (§8.4).
        foreach (var item in items)
        {
            var person = await repository.GetIndividualReplicaByUserIdAsync(item.UserId, ct);
            if (person is null || person.Status != CustomerRules.Active || person.KycStatus != CustomerRules.KycApproved)
                throw CbsErrors.MandateUserInvalid();
        }

        // F1 step 4 / alternative 1B: a wrong or expired code saves nothing.
        await sca.ConsumeScaTokenAsync(scaToken, OtpPurpose.MANDATE_CHANGE, accountId, userId, ct);

        var now = clock.UtcNow;
        var current = await repository.ListActiveMandatesAsync(accountId, ct);
        var changed = new List<(AccountMandate Mandate, bool Removed)>();

        foreach (var mandate in current.Where(m => items.All(i => i.UserId != m.UserId)))
        {
            mandate.RemovedAt = now;
            changed.Add((mandate, true));
            Audit.Write(repository, clock, userId, "MANDATE_REMOVED", accountId, Describe(mandate), null);
        }

        foreach (var item in items)
        {
            var permissions = item.Permissions.Distinct().OrderBy(p => p).ToList();
            var existing = current.FirstOrDefault(m => m.UserId == item.UserId);
            if (existing is null)
            {
                var mandate = new AccountMandate
                {
                    Id = Guid.NewGuid(), AccountId = accountId, UserId = item.UserId, Role = item.Role,
                    Permissions = permissions, CreatedAt = now
                };
                repository.Add(mandate);
                changed.Add((mandate, false));
                Audit.Write(repository, clock, userId, "MANDATE_ADDED", accountId, null, Describe(mandate));
            }
            else if (existing.Role != item.Role || !existing.Permissions.OrderBy(p => p).SequenceEqual(permissions))
            {
                var old = Describe(existing);
                existing.Role = item.Role;
                existing.Permissions = permissions;
                changed.Add((existing, false));
                Audit.Write(repository, clock, userId, "MANDATE_CHANGED", accountId, old, Describe(existing));
            }
        }

        var settings = await repository.GetSettingsAsync(accountId, ct)
                       ?? throw CbsErrors.InvalidState("The account has no settings.");
        if (settings.DualSignatureRequired != dualSignatureRequired)
        {
            Audit.Write(repository, clock, userId, "DUAL_SIGNATURE_CHANGED", accountId,
                settings.DualSignatureRequired.ToString(), dualSignatureRequired.ToString());
            settings.DualSignatureRequired = dualSignatureRequired;
        }
        await repository.SaveChangesAsync(ct);

        // MANDATE_CHANGED for every affected user; a removed mandate is sent with an empty permission list (D-020).
        foreach (var (mandate, removed) in changed)
        {
            await eventBus.PublishAsync("cbs", new MandateChangedEvent(mandate.UserId, accountId, rights.Account.Iban,
                mandate.Role, removed ? [] : mandate.Permissions), ct);
        }
        return await repository.ListActiveMandatesAsync(accountId, ct);
    }

    /// <summary>Checked before the MANDATE_CHANGE code is created, so a non-admin gets no code.</summary>
    public async Task EnsureCanChangeAsync(Guid userId, Guid customerId, Guid accountId, CancellationToken ct = default)
    {
        var rights = await access.GetAsync(userId, customerId, accountId, ct);
        if (!rights.IsMandateAdmin) throw CbsErrors.PermissionDenied();
    }

    private static string Describe(AccountMandate m) =>
        JsonSerializer.Serialize(new { m.UserId, Role = m.Role.ToString(), Permissions = m.Permissions.Select(p => p.ToString()) });
}
