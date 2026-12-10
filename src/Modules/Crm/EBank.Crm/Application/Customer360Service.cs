using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Time;
using EBank.Cards.Contracts.Internal;
using EBank.Cbs.Contracts.Internal;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Crm.Domain;
using EBank.Crm.Infrastructure;
using EBank.Loans.Contracts.Internal;
using Microsoft.EntityFrameworkCore;

namespace EBank.Crm.Application;

public sealed record CustomerSearchItem(
    Guid Id,
    CustomerType Type,
    CustomerStatus Status,
    KycStatus KycStatus,
    string DisplayName,
    string? Email,
    string? Identifier
);

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int TotalCount,
    int Page,
    int Size
);

public sealed record KycReplicaSummary(
    KycStatus KycStatus,
    RiskLevel RiskLevel,
    DateOnly? NextReviewDate
);

public sealed record Customer360Response(
    Guid Id,
    Guid UserId,
    CustomerType Type,
    CustomerStatus Status,
    string DisplayName,
    string? Email,
    long Version,
    PersonProfile? PersonProfile,
    CompanyProfile? CompanyProfile,
    IReadOnlyList<AddressDto> Addresses,
    IReadOnlyList<Representative> Representatives,
    IReadOnlyList<BeneficialOwner> Owners,
    IReadOnlyList<ConsentItemResponse> Consents,
    KycReplicaSummary KycReplica
);

public sealed record ProductPanel<T>(
    bool Available,
    IReadOnlyList<T> Items
);

public sealed record CustomerProductsResponse(
    ProductPanel<CustomerAccountResponse> Accounts,
    ProductPanel<CustomerCardResponse> Cards,
    ProductPanel<CustomerLoanResponse> Loans
);

public sealed record AddNoteRequest(string Text);

/// <summary>
/// CRM-06 (Customer 360, back-office search, resilient product panel lookups, history)
/// and CRM-07 (internal employee notes, never exposed to customers).
/// </summary>
public sealed class Customer360Service(
    CrmDbContext db,
    IClock clock,
    ICbsInternalApi? cbsApi = null,
    ICardsInternalApi? cardsApi = null,
    ILoansInternalApi? loansApi = null)
{
    public async Task<PagedResult<CustomerSearchItem>> SearchCustomersAsync(
        string? query,
        CustomerStatus? status,
        CustomerType? type,
        int page = 1,
        int size = 50,
        CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        size = Math.Clamp(size, 1, 50);

        var q = db.Customers.AsQueryable();
        if (status.HasValue) q = q.Where(c => c.Status == status.Value);
        if (type.HasValue) q = q.Where(c => c.Type == type.Value);

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            var lower = term.ToLowerInvariant();

            Guid? ibanCustomerId = null;
            // C-W1.1: If query looks like an IBAN, resolve via CBS GET /internal/cbs/accounts/by-iban/{iban}
            if (cbsApi is not null && term.Length >= 15 && char.IsLetter(term[0]) && char.IsLetter(term[1]))
            {
                try
                {
                    var byIban = await cbsApi.GetAccountByIbanAsync(term.Replace(" ", "").ToUpperInvariant(), ct);
                    ibanCustomerId = byIban?.CustomerId;
                }
                catch
                {
                    // CBS unavailable: fall back to CRM-only search
                }
            }

            var matchingUserIds = await db.Users
                .Where(u => u.Email.ToLower().Contains(lower))
                .Select(u => u.Id)
                .ToListAsync(ct);

            var matchingPersonIds = await db.PersonProfiles
                .Where(p => p.PersonalCode != null && p.PersonalCode.ToLower().Contains(lower))
                .Select(p => p.CustomerId)
                .ToListAsync(ct);

            var matchingCompanyIds = await db.CompanyProfiles
                .Where(p => p.RegistrationNumber.ToLower().Contains(lower) || p.LegalName.ToLower().Contains(lower))
                .Select(p => p.CustomerId)
                .ToListAsync(ct);

            q = q.Where(c =>
                c.DisplayName.ToLower().Contains(lower)
                || matchingUserIds.Contains(c.UserId)
                || matchingPersonIds.Contains(c.Id)
                || matchingCompanyIds.Contains(c.Id)
                || (ibanCustomerId.HasValue && c.Id == ibanCustomerId.Value));
        }

        var total = await q.CountAsync(ct);
        var customers = await q
            .OrderByDescending(c => c.CreatedAt)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        var userIds = customers.Select(c => c.UserId).Distinct().ToList();
        var customerIds = customers.Select(c => c.Id).ToList();

        var emails = await db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Email, ct);
        var personalCodes = await db.PersonProfiles.Where(p => customerIds.Contains(p.CustomerId)).ToDictionaryAsync(p => p.CustomerId, p => p.PersonalCode, ct);
        var regNumbers = await db.CompanyProfiles.Where(p => customerIds.Contains(p.CustomerId)).ToDictionaryAsync(p => p.CustomerId, p => p.RegistrationNumber, ct);

        var items = customers.Select(c =>
        {
            emails.TryGetValue(c.UserId, out var email);
            string? identifier = c.Type == CustomerType.INDIVIDUAL
                ? (personalCodes.TryGetValue(c.Id, out var pc) ? pc : null)
                : (regNumbers.TryGetValue(c.Id, out var rn) ? rn : null);

            return new CustomerSearchItem(c.Id, c.Type, c.Status, c.KycStatus, c.DisplayName, email, identifier);
        }).ToList();

        return new PagedResult<CustomerSearchItem>(items, total, page, size);
    }

    public async Task<Customer360Response> GetCustomer360Async(Guid customerId, CancellationToken ct = default)
    {
        var customer = await db.Customers.FindAsync([customerId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        var user = await db.Users.FindAsync([customer.UserId], ct);
        var personProfile = await db.PersonProfiles.FindAsync([customerId], ct);
        var companyProfile = await db.CompanyProfiles.FindAsync([customerId], ct);
        var addresses = await db.Addresses
            .Where(a => a.CustomerId == customerId)
            .Select(a => new AddressDto(a.Type, a.Street, a.City, a.PostalCode, a.Country))
            .ToListAsync(ct);
        var reps = await db.Representatives.Where(r => r.CompanyCustomerId == customerId).ToListAsync(ct);
        var owners = await db.BeneficialOwners.Where(o => o.CompanyCustomerId == customerId).ToListAsync(ct);
        var consents = await db.Consents
            .Where(c => c.CustomerId == customerId)
            .Select(c => new ConsentItemResponse(c.Purpose, c.Granted, c.GrantedAt))
            .ToListAsync(ct);

        return new Customer360Response(
            customer.Id,
            customer.UserId,
            customer.Type,
            customer.Status,
            customer.DisplayName,
            user?.Email,
            customer.Version,
            personProfile,
            companyProfile,
            addresses,
            reps,
            owners,
            consents,
            new KycReplicaSummary(customer.KycStatus, customer.RiskLevel, customer.NextReviewDate)
        );
    }

    public async Task<CustomerProductsResponse> GetCustomerProductsAsync(Guid customerId, CancellationToken ct = default)
    {
        var exists = await db.Customers.AnyAsync(c => c.Id == customerId, ct);
        if (!exists)
            throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        // Spec §7.10.2 & C-W1.4: If one module fails or is unavailable, only that panel is marked unavailable.
        ProductPanel<CustomerAccountResponse> accountsPanel;
        if (cbsApi is null)
        {
            accountsPanel = new ProductPanel<CustomerAccountResponse>(false, []);
        }
        else
        {
            try
            {
                var accounts = await cbsApi.GetCustomerAccountsAsync(customerId, ct);
                accountsPanel = new ProductPanel<CustomerAccountResponse>(true, accounts);
            }
            catch
            {
                accountsPanel = new ProductPanel<CustomerAccountResponse>(false, []);
            }
        }

        ProductPanel<CustomerCardResponse> cardsPanel;
        if (cardsApi is null)
        {
            cardsPanel = new ProductPanel<CustomerCardResponse>(false, []);
        }
        else
        {
            try
            {
                var cards = await cardsApi.GetCustomerCardsAsync(customerId, ct);
                cardsPanel = new ProductPanel<CustomerCardResponse>(true, cards);
            }
            catch
            {
                cardsPanel = new ProductPanel<CustomerCardResponse>(false, []);
            }
        }

        ProductPanel<CustomerLoanResponse> loansPanel;
        if (loansApi is null)
        {
            loansPanel = new ProductPanel<CustomerLoanResponse>(false, []);
        }
        else
        {
            try
            {
                var loans = await loansApi.GetCustomerLoansAsync(customerId, ct);
                loansPanel = new ProductPanel<CustomerLoanResponse>(true, loans);
            }
            catch
            {
                loansPanel = new ProductPanel<CustomerLoanResponse>(false, []);
            }
        }

        return new CustomerProductsResponse(accountsPanel, cardsPanel, loansPanel);
    }

    public async Task<PagedResult<CustomerChangeLog>> GetCustomerHistoryAsync(
        Guid customerId,
        int page = 1,
        int size = 50,
        CancellationToken ct = default)
    {
        var exists = await db.Customers.AnyAsync(c => c.Id == customerId, ct);
        if (!exists)
            throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        page = Math.Max(page, 1);
        size = Math.Clamp(size, 1, 50);

        var q = db.CustomerChangeLogs.Where(l => l.CustomerId == customerId);
        var total = await q.CountAsync(ct);
        var items = await q
            .OrderByDescending(l => l.CreatedAt)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return new PagedResult<CustomerChangeLog>(items, total, page, size);
    }

    public async Task<IReadOnlyList<CustomerNote>> GetNotesAsync(Guid customerId, CancellationToken ct = default)
    {
        var exists = await db.Customers.AnyAsync(c => c.Id == customerId, ct);
        if (!exists)
            throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        return await db.CustomerNotes
            .Where(n => n.CustomerId == customerId)
            .OrderByDescending(n => n.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<CustomerNote> AddNoteAsync(
        Guid customerId,
        string author,
        string text,
        CancellationToken ct = default)
    {
        var exists = await db.Customers.AnyAsync(c => c.Id == customerId, ct);
        if (!exists)
            throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length < 1 || trimmed.Length > 2000)
            throw new EBankException("VALIDATION_ERROR", "Note text must be between 1 and 2000 characters.", 400);

        var note = new CustomerNote
        {
            CustomerId = customerId,
            Author = author,
            Text = trimmed,
            CreatedAt = clock.UtcNow
        };
        db.CustomerNotes.Add(note);
        await db.SaveChangesAsync(ct);
        return note;
    }
}
