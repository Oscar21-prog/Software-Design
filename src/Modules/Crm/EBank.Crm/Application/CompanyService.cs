using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Crm.Domain;
using EBank.Crm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Crm.Application;

public sealed record CreateCompanyRequest(
    string LegalName,
    string RegistrationNumber,
    string RegistrationCountry,
    string LegalForm,
    ProfileAddressRequest RegisteredAddress,
    RepRole OwnRole
);

public sealed record AddRepresentativeRequest(
    string PersonalCode,
    RepRole Role,
    DateOnly ValidFrom
);

public sealed record EndRepresentativeRequest(DateOnly ValidTo);

public sealed record AddBeneficialOwnerRequest(
    string Name,
    string? PersonalCode,
    string Country,
    decimal SharePercent,
    DateOnly ValidFrom
);

public sealed record UpdateBeneficialOwnerRequest(
    decimal? SharePercent,
    DateOnly? ValidTo
);

public sealed record MyCompanySummary(
    Guid CompanyCustomerId,
    string LegalName,
    string RegistrationNumber,
    string RegistrationCountry,
    CustomerStatus Status,
    RepRole Role
);

public sealed record CompanyDetailsResponse(
    Guid CustomerId,
    string LegalName,
    string RegistrationNumber,
    string RegistrationCountry,
    string LegalForm,
    CustomerStatus Status,
    KycStatus KycStatus,
    AddressDto? RegisteredAddress,
    IReadOnlyList<Representative> Representatives,
    IReadOnlyList<BeneficialOwner> Owners
);

/// <summary>
/// CRM-03: Legal-entity registration, representatives (C-BR-09) and beneficial owners (C-BR-10).
/// </summary>
public sealed class CompanyService(
    CrmDbContext db,
    IClock clock,
    IEventBus eventBus)
{
    public async Task<IReadOnlyList<MyCompanySummary>> GetMyCompaniesAsync(Guid userId, CancellationToken ct = default)
    {
        var person = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Individual customer not found.", 404);

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var activeReps = await db.Representatives
            .Where(r => r.PersonCustomerId == person.Id && (r.ValidTo == null || r.ValidTo >= today))
            .ToListAsync(ct);

        var companyIds = activeReps.Select(r => r.CompanyCustomerId).Distinct().ToList();
        var customers = await db.Customers.Where(c => companyIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var profiles = await db.CompanyProfiles.Where(p => companyIds.Contains(p.CustomerId)).ToDictionaryAsync(p => p.CustomerId, ct);

        return activeReps
            .Where(r => customers.ContainsKey(r.CompanyCustomerId) && profiles.ContainsKey(r.CompanyCustomerId))
            .Select(r =>
            {
                var c = customers[r.CompanyCustomerId];
                var p = profiles[r.CompanyCustomerId];
                return new MyCompanySummary(c.Id, p.LegalName, p.RegistrationNumber, p.RegistrationCountry, c.Status, r.Role);
            })
            .ToList();
    }

    public async Task<CompanyDetailsResponse> CreateCompanyAsync(
        Guid userId,
        CreateCompanyRequest request,
        CancellationToken ct = default)
    {
        var callerUser = await db.Users.FindAsync([userId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "User not found.", 404);

        var callerCustomer = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Individual customer not found.", 404);

        var callerProfile = await db.PersonProfiles.FindAsync([callerCustomer.Id], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Caller profile not found.", 404);

        // Flow 2 (2A): Caller must be ACTIVE with KYC APPROVED.
        if (callerCustomer.Status != CustomerStatus.ACTIVE || callerCustomer.KycStatus != KycStatus.APPROVED)
            throw new EBankException("KYC_NOT_APPROVED", "Complete your own verification before adding a company.", 422);

        if (string.IsNullOrWhiteSpace(request.LegalName) ||
            string.IsNullOrWhiteSpace(request.RegistrationNumber) ||
            string.IsNullOrWhiteSpace(request.RegistrationCountry))
            throw new EBankException("VALIDATION_ERROR", "Legal name, registration number, and country are required.", 400);

        var regNum = request.RegistrationNumber.Trim();
        var country = request.RegistrationCountry.Trim().ToUpperInvariant();

        // C-BR-01 / Flow 2 (2B): Registration number + country is unique across LEGAL_ENTITY customers.
        var exists = await db.CompanyProfiles.AnyAsync(
            p => p.RegistrationNumber == regNum && p.RegistrationCountry == country, ct);
        if (exists)
            throw new EBankException("COMPANY_ALREADY_REGISTERED", "Company is already registered.", 409);

        var now = clock.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        var companyCustomer = new Customer
        {
            UserId = userId,
            Type = CustomerType.LEGAL_ENTITY,
            Status = CustomerStatus.PROSPECT,
            DisplayName = request.LegalName.Trim(),
            CreatedAt = now,
            UpdatedAt = now
        };

        var companyProfile = new CompanyProfile
        {
            CustomerId = companyCustomer.Id,
            LegalName = request.LegalName.Trim(),
            RegistrationNumber = regNum,
            RegistrationCountry = country,
            LegalForm = request.LegalForm.Trim(),
            CreatedByCustomerId = callerCustomer.Id
        };

        var registeredAddress = new Address
        {
            CustomerId = companyCustomer.Id,
            Type = AddressType.REGISTERED,
            Street = request.RegisteredAddress.Street.Trim(),
            City = request.RegisteredAddress.City.Trim(),
            PostalCode = request.RegisteredAddress.PostalCode.Trim(),
            Country = request.RegisteredAddress.Country.Trim().ToUpperInvariant()
        };

        var firstRep = new Representative
        {
            CompanyCustomerId = companyCustomer.Id,
            PersonCustomerId = callerCustomer.Id,
            Role = request.OwnRole,
            ValidFrom = today
        };

        db.Customers.Add(companyCustomer);
        db.CompanyProfiles.Add(companyProfile);
        db.Addresses.Add(registeredAddress);
        db.Representatives.Add(firstRep);
        await db.SaveChangesAsync(ct);

        await eventBus.PublishAsync("CRM", new CustomerRegisteredEvent(
            CustomerId: companyCustomer.Id,
            UserId: userId,
            Type: CustomerType.LEGAL_ENTITY,
            DisplayName: companyCustomer.DisplayName,
            Email: callerUser.Email,
            Phone: callerProfile.Phone,
            Language: callerProfile.Language,
            RegistrationNumber: regNum,
            RegistrationCountry: country,
            RepresentativeCustomerId: callerCustomer.Id
        ), ct);

        return await BuildCompanyDetailsAsync(companyCustomer.Id, ct);
    }

    public async Task<CompanyDetailsResponse> GetCompanyAsync(Guid userId, Guid companyCustomerId, CancellationToken ct = default)
    {
        await EnsureActiveRepresentativeAsync(userId, companyCustomerId, requireDirector: false, ct);
        return await BuildCompanyDetailsAsync(companyCustomerId, ct);
    }

    public async Task<Representative> AddRepresentativeAsync(
        Guid userId,
        Guid companyCustomerId,
        AddRepresentativeRequest request,
        CancellationToken ct = default)
    {
        await EnsureActiveRepresentativeAsync(userId, companyCustomerId, requireDirector: true, ct);

        var company = await db.Customers.FindAsync([companyCustomerId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Company not found.", 404);

        var trimmedCode = request.PersonalCode?.Trim() ?? string.Empty;
        var personProfile = await db.PersonProfiles.FirstOrDefaultAsync(p => p.PersonalCode == trimmedCode, ct);
        if (personProfile is null)
            throw new EBankException("PERSON_NOT_CUSTOMER", "This person must first register as a customer.", 422);

        var personCustomer = await db.Customers.FindAsync([personProfile.CustomerId], ct);
        if (personCustomer is null ||
            personCustomer.Type != CustomerType.INDIVIDUAL ||
            personCustomer.Status is not (CustomerStatus.ONBOARDING or CustomerStatus.ACTIVE))
        {
            throw new EBankException("PERSON_NOT_CUSTOMER", "Representative must be an ONBOARDING or ACTIVE individual customer.", 422);
        }

        var rep = new Representative
        {
            CompanyCustomerId = companyCustomerId,
            PersonCustomerId = personCustomer.Id,
            Role = request.Role,
            ValidFrom = request.ValidFrom
        };

        var now = clock.UtcNow;
        db.Representatives.Add(rep);
        company.Version++;
        company.UpdatedAt = now;

        db.CustomerChangeLogs.Add(new CustomerChangeLog
        {
            CustomerId = companyCustomerId,
            ChangeType = ChangeType.STRUCTURE,
            Field = "Representative",
            OldValue = null,
            NewValue = $"{personCustomer.DisplayName} ({request.Role})",
            Actor = userId.ToString(),
            ActorType = ActorType.CUSTOMER,
            CreatedAt = now
        });

        await db.SaveChangesAsync(ct);
        await PublishCompanyStructureUpdatedAsync(company, now, ct);

        return rep;
    }

    public async Task<Representative> EndRepresentativeRoleAsync(
        Guid userId,
        Guid companyCustomerId,
        Guid repId,
        DateOnly validTo,
        CancellationToken ct = default)
    {
        await EnsureActiveRepresentativeAsync(userId, companyCustomerId, requireDirector: true, ct);

        var company = await db.Customers.FindAsync([companyCustomerId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Company not found.", 404);

        var rep = await db.Representatives.FirstOrDefaultAsync(
            r => r.Id == repId && r.CompanyCustomerId == companyCustomerId, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Representative not found.", 404);

        // C-BR-09: validTo is empty or not before validFrom.
        if (validTo < rep.ValidFrom)
            throw new EBankException("VALIDATION_ERROR", "validTo cannot be before validFrom.", 400);

        // C-BR-09 / Flow 2 (2D): A company always has at least one active DIRECTOR.
        if (rep.Role == RepRole.DIRECTOR)
        {
            var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
            var otherActiveDirectors = await db.Representatives.CountAsync(
                r => r.CompanyCustomerId == companyCustomerId
                     && r.Id != rep.Id
                     && r.Role == RepRole.DIRECTOR
                     && (r.ValidTo == null || r.ValidTo > today), ct);

            if (otherActiveDirectors == 0)
                throw new EBankException("LAST_DIRECTOR", "A company must always have at least one active director.", 409);
        }

        var now = clock.UtcNow;
        rep.ValidTo = validTo;
        company.Version++;
        company.UpdatedAt = now;

        db.CustomerChangeLogs.Add(new CustomerChangeLog
        {
            CustomerId = companyCustomerId,
            ChangeType = ChangeType.STRUCTURE,
            Field = "Representative.ValidTo",
            OldValue = null,
            NewValue = validTo.ToString("yyyy-MM-dd"),
            Actor = userId.ToString(),
            ActorType = ActorType.CUSTOMER,
            CreatedAt = now
        });

        await db.SaveChangesAsync(ct);
        await PublishCompanyStructureUpdatedAsync(company, now, ct);

        return rep;
    }

    public async Task<BeneficialOwner> AddBeneficialOwnerAsync(
        Guid userId,
        Guid companyCustomerId,
        AddBeneficialOwnerRequest request,
        CancellationToken ct = default)
    {
        await EnsureActiveRepresentativeAsync(userId, companyCustomerId, requireDirector: true, ct);

        var company = await db.Customers.FindAsync([companyCustomerId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Company not found.", 404);

        // C-BR-10: sharePercent from 25.01 to 100.00; sum of active shares <= 100.00.
        if (request.SharePercent < 25.01m || request.SharePercent > 100.00m)
            throw new EBankException("INVALID_SHARE", "Beneficial owner share must be between 25.01% and 100.00%.", 400);

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var currentActiveShares = await db.BeneficialOwners
            .Where(o => o.CompanyCustomerId == companyCustomerId && (o.ValidTo == null || o.ValidTo >= today))
            .Select(o => o.SharePercent)
            .ToListAsync(ct);

        if (currentActiveShares.Sum() + request.SharePercent > 100.00m)
            throw new EBankException("INVALID_SHARE", "Sum of active beneficial owner shares cannot exceed 100.00%.", 400);

        Guid? linkedPersonId = null;
        if (!string.IsNullOrWhiteSpace(request.PersonalCode))
        {
            var matched = await db.PersonProfiles.FirstOrDefaultAsync(p => p.PersonalCode == request.PersonalCode.Trim(), ct);
            linkedPersonId = matched?.CustomerId;
        }

        var owner = new BeneficialOwner
        {
            CompanyCustomerId = companyCustomerId,
            PersonCustomerId = linkedPersonId,
            Name = request.Name.Trim(),
            PersonalCode = request.PersonalCode?.Trim(),
            Country = request.Country.Trim().ToUpperInvariant(),
            SharePercent = decimal.Round(request.SharePercent, 2),
            ValidFrom = request.ValidFrom
        };

        var now = clock.UtcNow;
        db.BeneficialOwners.Add(owner);
        company.Version++;
        company.UpdatedAt = now;

        db.CustomerChangeLogs.Add(new CustomerChangeLog
        {
            CustomerId = companyCustomerId,
            ChangeType = ChangeType.STRUCTURE,
            Field = "BeneficialOwner",
            OldValue = null,
            NewValue = $"{owner.Name} ({owner.SharePercent:F2}%)",
            Actor = userId.ToString(),
            ActorType = ActorType.CUSTOMER,
            CreatedAt = now
        });

        await db.SaveChangesAsync(ct);
        await PublishCompanyStructureUpdatedAsync(company, now, ct);

        return owner;
    }

    public async Task<BeneficialOwner> UpdateBeneficialOwnerAsync(
        Guid userId,
        Guid companyCustomerId,
        Guid ownerId,
        UpdateBeneficialOwnerRequest request,
        CancellationToken ct = default)
    {
        await EnsureActiveRepresentativeAsync(userId, companyCustomerId, requireDirector: true, ct);

        var company = await db.Customers.FindAsync([companyCustomerId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Company not found.", 404);

        var owner = await db.BeneficialOwners.FirstOrDefaultAsync(
            o => o.Id == ownerId && o.CompanyCustomerId == companyCustomerId, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Beneficial owner not found.", 404);

        var now = clock.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        if (request.ValidTo.HasValue)
        {
            if (request.ValidTo.Value < owner.ValidFrom)
                throw new EBankException("VALIDATION_ERROR", "validTo cannot be before validFrom.", 400);
            owner.ValidTo = request.ValidTo.Value;
        }

        if (request.SharePercent.HasValue)
        {
            if (request.SharePercent.Value < 25.01m || request.SharePercent.Value > 100.00m)
                throw new EBankException("INVALID_SHARE", "Beneficial owner share must be between 25.01% and 100.00%.", 400);

            var otherActiveShares = await db.BeneficialOwners
                .Where(o => o.CompanyCustomerId == companyCustomerId && o.Id != owner.Id && (o.ValidTo == null || o.ValidTo >= today))
                .Select(o => o.SharePercent)
                .ToListAsync(ct);

            if (otherActiveShares.Sum() + request.SharePercent.Value > 100.00m)
                throw new EBankException("INVALID_SHARE", "Sum of active beneficial owner shares cannot exceed 100.00%.", 400);

            owner.SharePercent = decimal.Round(request.SharePercent.Value, 2);
        }

        company.Version++;
        company.UpdatedAt = now;

        db.CustomerChangeLogs.Add(new CustomerChangeLog
        {
            CustomerId = companyCustomerId,
            ChangeType = ChangeType.STRUCTURE,
            Field = "BeneficialOwner",
            OldValue = null,
            NewValue = $"{owner.Name} ({owner.SharePercent:F2}%, validTo={owner.ValidTo?.ToString("yyyy-MM-dd") ?? "active"})",
            Actor = userId.ToString(),
            ActorType = ActorType.CUSTOMER,
            CreatedAt = now
        });

        await db.SaveChangesAsync(ct);
        await PublishCompanyStructureUpdatedAsync(company, now, ct);

        return owner;
    }

    private async Task EnsureActiveRepresentativeAsync(
        Guid userId,
        Guid companyCustomerId,
        bool requireDirector,
        CancellationToken ct)
    {
        var person = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("PERMISSION_DENIED", "Caller is not an individual customer.", 403);

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var rep = await db.Representatives.FirstOrDefaultAsync(
            r => r.CompanyCustomerId == companyCustomerId
                 && r.PersonCustomerId == person.Id
                 && (r.ValidTo == null || r.ValidTo >= today), ct);

        if (rep is null)
            throw new EBankException("PERMISSION_DENIED", "Caller is not an active representative of this company.", 403);

        if (requireDirector && rep.Role != RepRole.DIRECTOR)
            throw new EBankException("PERMISSION_DENIED", "Only an active director can modify company structure.", 403);
    }

    private async Task<CompanyDetailsResponse> BuildCompanyDetailsAsync(Guid companyCustomerId, CancellationToken ct)
    {
        var customer = await db.Customers.FindAsync([companyCustomerId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Company not found.", 404);
        var profile = await db.CompanyProfiles.FindAsync([companyCustomerId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Company profile not found.", 404);
        var address = await db.Addresses
            .FirstOrDefaultAsync(a => a.CustomerId == companyCustomerId && a.Type == AddressType.REGISTERED, ct);
        var reps = await db.Representatives.Where(r => r.CompanyCustomerId == companyCustomerId).ToListAsync(ct);
        var owners = await db.BeneficialOwners.Where(o => o.CompanyCustomerId == companyCustomerId).ToListAsync(ct);

        return new CompanyDetailsResponse(
            customer.Id,
            profile.LegalName,
            profile.RegistrationNumber,
            profile.RegistrationCountry,
            profile.LegalForm,
            customer.Status,
            customer.KycStatus,
            address is null ? null : new AddressDto(address.Type, address.Street, address.City, address.PostalCode, address.Country),
            reps,
            owners
        );
    }

    private async Task PublishCompanyStructureUpdatedAsync(Customer company, DateTimeOffset now, CancellationToken ct)
    {
        var reps = await db.Representatives.Where(r => r.CompanyCustomerId == company.Id).ToListAsync(ct);
        var repPersonIds = reps.Select(r => r.PersonCustomerId).Distinct().ToList();
        var repProfiles = await db.PersonProfiles
            .Where(p => repPersonIds.Contains(p.CustomerId))
            .ToDictionaryAsync(p => p.CustomerId, ct);

        var repDtos = reps.Select(r =>
        {
            repProfiles.TryGetValue(r.PersonCustomerId, out var p);
            return new RepresentativeDto(
                r.PersonCustomerId,
                p is null ? string.Empty : $"{p.FirstName} {p.LastName}",
                p?.PersonalCode ?? string.Empty,
                r.Role,
                r.ValidFrom,
                r.ValidTo);
        }).ToList();

        var owners = await db.BeneficialOwners
            .Where(o => o.CompanyCustomerId == company.Id)
            .Select(o => new BeneficialOwnerDto(o.Name, o.PersonalCode, o.Country, o.SharePercent))
            .ToListAsync(ct);

        var address = await db.Addresses
            .FirstOrDefaultAsync(a => a.CustomerId == company.Id && a.Type == AddressType.REGISTERED, ct);

        var mainUser = await db.Users.FindAsync([company.UserId], ct);

        await eventBus.PublishAsync("CRM", new CustomerProfileUpdatedEvent(
            CustomerId: company.Id,
            UserId: company.UserId,
            Version: company.Version,
            Type: company.Type,
            DisplayName: company.DisplayName,
            Email: mainUser?.Email,
            Phone: null,
            Language: Language.LT,
            Address: address is null ? null : new AddressDto(address.Type, address.Street, address.City, address.PostalCode, address.Country),
            Representatives: repDtos,
            Owners: owners
        ), ct);

        if (company.Status is CustomerStatus.ACTIVE or CustomerStatus.RESTRICTED)
        {
            await eventBus.PublishAsync("CRM", new SensitiveDataChangedEvent(
                CustomerId: company.Id,
                UserId: company.UserId,
                Version: company.Version,
                FieldGroups: [SensitiveFieldGroup.STRUCTURE],
                ChangedAt: now
            ), ct);
        }
    }
}
