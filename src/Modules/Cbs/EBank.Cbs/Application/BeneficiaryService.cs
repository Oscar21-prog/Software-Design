using EBank.BuildingBlocks.Time;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

/// <summary>PAY-05 / Beneficiary Registry (§8.9): saved recipients of a customer, unique per (customerId, iban).</summary>
public sealed class BeneficiaryService(ICbsRepository repository, IClock clock)
{
    public async Task<IReadOnlyList<Beneficiary>> ListAsync(Guid customerId, string? search, CancellationToken ct = default)
    {
        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        return await repository.ListBeneficiariesAsync(customerId, search, ct);
    }

    public async Task<Beneficiary> CreateAsync(Guid customerId, string? name, string? iban, string? swiftBic, CancellationToken ct = default)
    {
        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        var beneficiary = new Beneficiary
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            Name = Fields.Name(name),
            Iban = Fields.IbanOf(iban),
            SwiftBic = Fields.Bic(swiftBic, required: false),
            CreatedAt = clock.UtcNow
        };
        await EnsureUniqueAsync(customerId, beneficiary.Iban, null, ct);
        repository.Add(beneficiary);
        await repository.SaveChangesAsync(ct);
        return beneficiary;
    }

    public async Task<Beneficiary> UpdateAsync(Guid customerId, Guid id, string? name, string? iban, string? swiftBic, CancellationToken ct = default)
    {
        var beneficiary = await GetOwnAsync(customerId, id, ct);
        var newIban = Fields.IbanOf(iban);
        await EnsureUniqueAsync(customerId, newIban, id, ct);
        beneficiary.Name = Fields.Name(name);
        beneficiary.Iban = newIban;
        beneficiary.SwiftBic = Fields.Bic(swiftBic, required: false);
        await repository.SaveChangesAsync(ct);
        return beneficiary;
    }

    public async Task DeleteAsync(Guid customerId, Guid id, CancellationToken ct = default)
    {
        repository.Remove(await GetOwnAsync(customerId, id, ct));
        await repository.SaveChangesAsync(ct);
    }

    private async Task<Beneficiary> GetOwnAsync(Guid customerId, Guid id, CancellationToken ct)
    {
        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        var beneficiary = await repository.GetBeneficiaryAsync(id, ct);
        if (beneficiary is null || beneficiary.CustomerId != customerId)
            throw new EBank.BuildingBlocks.Errors.EBankException("NOT_FOUND", "Saved recipient not found.", 404);
        return beneficiary;
    }

    private async Task EnsureUniqueAsync(Guid customerId, string iban, Guid? exceptId, CancellationToken ct)
    {
        var existing = await repository.GetBeneficiaryByIbanAsync(customerId, iban, ct);
        if (existing is not null && existing.Id != exceptId)
            throw CbsErrors.InvalidState("A saved recipient with this IBAN already exists.");
    }
}
