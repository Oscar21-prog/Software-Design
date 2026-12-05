using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Crm.Domain;
using EBank.Crm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Crm.Application;

public sealed record ProfileAddressRequest(
    string Street,
    string City,
    string PostalCode,
    string Country
);

public sealed record UpdateProfileRequest(
    string? FirstName,
    string? LastName,
    string? PersonalCode,
    DateOnly? DateOfBirth,
    string? Nationality,
    string? ResidenceCountry,
    ProfileAddressRequest? Address,
    long Version
);

public sealed record AdminUpdateProfileRequest(
    string? FirstName,
    string? LastName,
    string? PersonalCode,
    DateOnly? DateOfBirth,
    string? Nationality,
    string? ResidenceCountry,
    ProfileAddressRequest? Address,
    string Reason,
    long Version
);

public sealed record UpdateContactsRequest(
    string? Email,
    string? Phone,
    string CurrentPassword
);

public sealed record UpdateLanguageRequest(Language Language);

public sealed record CustomerProfileResponse(
    Guid CustomerId,
    Guid UserId,
    string FirstName,
    string LastName,
    string? PersonalCode,
    DateOnly? DateOfBirth,
    string? Nationality,
    string? ResidenceCountry,
    AddressDto? Address,
    string Email,
    string Phone,
    Language Language,
    CustomerStatus Status,
    KycStatus KycStatus,
    long Version,
    IReadOnlyList<ConsentItemResponse> Consents
);

public sealed record ConsentItemResponse(
    ConsentPurpose Purpose,
    bool Granted,
    DateTimeOffset GrantedAt
);

/// <summary>
/// CRM-02: Profile maintenance, contacts, language, and sensitive field detection (C-BR-01, C-BR-07, C-BR-08, C-BR-12).
/// </summary>
public sealed class ProfileService(
    CrmDbContext db,
    PasswordService passwordService,
    IClock clock,
    IEventBus eventBus)
{
    public async Task<CustomerProfileResponse> GetProfileAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await db.Users.FindAsync([userId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "User not found.", 404);

        var customer = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        var profile = await db.PersonProfiles.FindAsync([customer.Id], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Profile not found.", 404);

        var address = await db.Addresses
            .FirstOrDefaultAsync(a => a.CustomerId == customer.Id && a.Type == AddressType.RESIDENCE, ct);

        var consents = await db.Consents
            .Where(c => c.CustomerId == customer.Id)
            .OrderBy(c => c.Purpose)
            .Select(c => new ConsentItemResponse(c.Purpose, c.Granted, c.GrantedAt))
            .ToListAsync(ct);

        return new CustomerProfileResponse(
            customer.Id,
            user.Id,
            profile.FirstName,
            profile.LastName,
            profile.PersonalCode,
            profile.DateOfBirth,
            profile.Nationality,
            profile.ResidenceCountry,
            address is null ? null : new AddressDto(address.Type, address.Street, address.City, address.PostalCode, address.Country),
            user.Email,
            profile.Phone,
            profile.Language,
            customer.Status,
            customer.KycStatus,
            customer.Version,
            consents
        );
    }

    public async Task<CustomerProfileResponse> UpdateProfileAsync(
        Guid userId,
        UpdateProfileRequest request,
        CancellationToken ct = default)
    {
        var customer = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        return await ApplyProfileUpdateAsync(
            customer,
            request.FirstName,
            request.LastName,
            request.PersonalCode,
            request.DateOfBirth,
            request.Nationality,
            request.ResidenceCountry,
            request.Address,
            request.Version,
            isSupportOverride: false,
            reason: null,
            actor: userId.ToString(),
            actorType: ActorType.CUSTOMER,
            ct);
    }

    public async Task<CustomerProfileResponse> AdminUpdateProfileAsync(
        Guid customerId,
        AdminUpdateProfileRequest request,
        string actor,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new EBankException("COMMENT_REQUIRED", "A reason is required for back-office profile changes.", 422);

        var customer = await db.Customers.FindAsync([customerId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        return await ApplyProfileUpdateAsync(
            customer,
            request.FirstName,
            request.LastName,
            request.PersonalCode,
            request.DateOfBirth,
            request.Nationality,
            request.ResidenceCountry,
            request.Address,
            request.Version,
            isSupportOverride: true,
            reason: request.Reason.Trim(),
            actor: actor,
            actorType: ActorType.EMPLOYEE,
            ct);
    }

    private async Task<CustomerProfileResponse> ApplyProfileUpdateAsync(
        Customer customer,
        string? firstName,
        string? lastName,
        string? personalCode,
        DateOnly? dateOfBirth,
        string? nationality,
        string? residenceCountry,
        ProfileAddressRequest? addressReq,
        long expectedVersion,
        bool isSupportOverride,
        string? reason,
        string actor,
        ActorType actorType,
        CancellationToken ct)
    {
        if (customer.Version != expectedVersion)
            throw new EBankException("VERSION_CONFLICT", "Customer profile was modified concurrently.", 409);

        var user = await db.Users.FindAsync([customer.UserId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "User not found.", 404);

        var profile = await db.PersonProfiles.FindAsync([customer.Id], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Profile not found.", 404);

        var now = clock.UtcNow;
        var sensitiveGroups = new HashSet<SensitiveFieldGroup>();

        // C-BR-07: Personal code and date of birth can be edited by the customer only while PROSPECT or ONBOARDING.
        var canCustomerEditLockedFields = customer.Status is CustomerStatus.PROSPECT or CustomerStatus.ONBOARDING;

        if (personalCode is not null)
        {
            var trimmedCode = personalCode.Trim();
            if (!string.Equals(profile.PersonalCode, trimmedCode, StringComparison.Ordinal))
            {
                if (!isSupportOverride && !canCustomerEditLockedFields)
                    throw new EBankException("PERMISSION_DENIED", "Personal code can only be changed by support after activation.", 403);

                // C-BR-01: Personal code is unique across INDIVIDUAL customers.
                var codeUsed = await db.PersonProfiles.AnyAsync(
                    p => p.PersonalCode == trimmedCode && p.CustomerId != customer.Id, ct);
                if (codeUsed)
                    throw new EBankException("PERSONAL_CODE_ALREADY_USED", "Personal code is already registered.", 409);

                LogChange(customer.Id, ChangeType.PROFILE, "PersonalCode", profile.PersonalCode, trimmedCode, reason, actor, actorType, now);
                profile.PersonalCode = trimmedCode;
                sensitiveGroups.Add(SensitiveFieldGroup.PERSONAL_CODE);
            }
        }

        if (dateOfBirth.HasValue && profile.DateOfBirth != dateOfBirth.Value)
        {
            if (!isSupportOverride && !canCustomerEditLockedFields)
                throw new EBankException("PERMISSION_DENIED", "Date of birth can only be changed by support after activation.", 403);

            LogChange(customer.Id, ChangeType.PROFILE, "DateOfBirth", profile.DateOfBirth?.ToString("yyyy-MM-dd"), dateOfBirth.Value.ToString("yyyy-MM-dd"), reason, actor, actorType, now);
            profile.DateOfBirth = dateOfBirth.Value;
            sensitiveGroups.Add(SensitiveFieldGroup.DATE_OF_BIRTH);
        }

        if (!string.IsNullOrWhiteSpace(firstName) && !string.Equals(profile.FirstName, firstName.Trim(), StringComparison.Ordinal))
        {
            LogChange(customer.Id, ChangeType.PROFILE, "FirstName", profile.FirstName, firstName.Trim(), reason, actor, actorType, now);
            profile.FirstName = firstName.Trim();
            sensitiveGroups.Add(SensitiveFieldGroup.NAME);
        }

        if (!string.IsNullOrWhiteSpace(lastName) && !string.Equals(profile.LastName, lastName.Trim(), StringComparison.Ordinal))
        {
            LogChange(customer.Id, ChangeType.PROFILE, "LastName", profile.LastName, lastName.Trim(), reason, actor, actorType, now);
            profile.LastName = lastName.Trim();
            sensitiveGroups.Add(SensitiveFieldGroup.NAME);
        }

        if (!string.IsNullOrWhiteSpace(nationality))
        {
            var iso = nationality.Trim().ToUpperInvariant();
            if (!string.Equals(profile.Nationality, iso, StringComparison.Ordinal))
            {
                LogChange(customer.Id, ChangeType.PROFILE, "Nationality", profile.Nationality, iso, reason, actor, actorType, now);
                profile.Nationality = iso;
                sensitiveGroups.Add(SensitiveFieldGroup.NATIONALITY);
            }
        }

        if (!string.IsNullOrWhiteSpace(residenceCountry))
        {
            var iso = residenceCountry.Trim().ToUpperInvariant();
            if (!string.Equals(profile.ResidenceCountry, iso, StringComparison.Ordinal))
            {
                LogChange(customer.Id, ChangeType.PROFILE, "ResidenceCountry", profile.ResidenceCountry, iso, reason, actor, actorType, now);
                profile.ResidenceCountry = iso;
                sensitiveGroups.Add(SensitiveFieldGroup.ADDRESS);
            }
        }

        Address? address = await db.Addresses
            .FirstOrDefaultAsync(a => a.CustomerId == customer.Id && a.Type == AddressType.RESIDENCE, ct);

        if (addressReq is not null)
        {
            var newCountry = addressReq.Country.Trim().ToUpperInvariant();
            var oldAddr = address is null ? null : $"{address.Street}, {address.City}, {address.PostalCode}, {address.Country}";
            var newAddr = $"{addressReq.Street.Trim()}, {addressReq.City.Trim()}, {addressReq.PostalCode.Trim()}, {newCountry}";

            if (!string.Equals(oldAddr, newAddr, StringComparison.Ordinal))
            {
                if (address is null)
                {
                    address = new Address
                    {
                        CustomerId = customer.Id,
                        Type = AddressType.RESIDENCE
                    };
                    db.Addresses.Add(address);
                }

                address.Street = addressReq.Street.Trim();
                address.City = addressReq.City.Trim();
                address.PostalCode = addressReq.PostalCode.Trim();
                address.Country = newCountry;
                profile.ResidenceCountry ??= newCountry;

                LogChange(customer.Id, ChangeType.PROFILE, "Address", oldAddr, newAddr, reason, actor, actorType, now);
                sensitiveGroups.Add(SensitiveFieldGroup.ADDRESS);
            }
        }

        customer.DisplayName = $"{profile.FirstName} {profile.LastName}";
        customer.Version++;
        customer.UpdatedAt = now;

        await db.SaveChangesAsync(ct);

        var addressDto = address is null
            ? null
            : new AddressDto(address.Type, address.Street, address.City, address.PostalCode, address.Country);

        await eventBus.PublishAsync("CRM", new CustomerProfileUpdatedEvent(
            CustomerId: customer.Id,
            UserId: user.Id,
            Version: customer.Version,
            Type: customer.Type,
            DisplayName: customer.DisplayName,
            Email: user.Email,
            Phone: profile.Phone,
            Language: profile.Language,
            Address: addressDto,
            Representatives: [],
            Owners: []
        ), ct);

        if (sensitiveGroups.Count > 0 && customer.Status is CustomerStatus.ACTIVE or CustomerStatus.RESTRICTED)
        {
            await eventBus.PublishAsync("CRM", new SensitiveDataChangedEvent(
                CustomerId: customer.Id,
                UserId: user.Id,
                Version: customer.Version,
                FieldGroups: sensitiveGroups.ToList(),
                ChangedAt: now
            ), ct);
        }

        return await GetProfileAsync(user.Id, ct);
    }

    public async Task<(string Email, string Phone)> UpdateContactsAsync(
        Guid userId,
        UpdateContactsRequest request,
        CancellationToken ct = default)
    {
        var user = await db.Users.FindAsync([userId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "User not found.", 404);

        // C-BR-08: Changing e-mail or phone requires the current password.
        if (string.IsNullOrEmpty(request.CurrentPassword) || !passwordService.VerifyPassword(user, request.CurrentPassword))
            throw new EBankException("INVALID_CREDENTIALS", "Current password is incorrect.", 401);

        var customer = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        var profile = await db.PersonProfiles.FindAsync([customer.Id], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Profile not found.", 404);

        var now = clock.UtcNow;

        if (!string.IsNullOrWhiteSpace(request.Email))
        {
            var normalizedEmail = request.Email.Trim().ToLowerInvariant();
            if (!normalizedEmail.Contains('@'))
                throw new EBankException("VALIDATION_ERROR", "Invalid email address.", 400);

            if (!string.Equals(user.Email, normalizedEmail, StringComparison.Ordinal))
            {
                var exists = await db.Users.AnyAsync(u => u.Email == normalizedEmail && u.Id != user.Id, ct);
                if (exists)
                    throw new EBankException("EMAIL_ALREADY_USED", "Email address is already in use.", 409);

                LogChange(customer.Id, ChangeType.CONTACT, "Email", user.Email, normalizedEmail, null, userId.ToString(), ActorType.CUSTOMER, now);
                user.Email = normalizedEmail;
                user.UpdatedAt = now;
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Phone))
        {
            var trimmedPhone = request.Phone.Trim();
            if (!string.Equals(profile.Phone, trimmedPhone, StringComparison.Ordinal))
            {
                LogChange(customer.Id, ChangeType.CONTACT, "Phone", profile.Phone, trimmedPhone, null, userId.ToString(), ActorType.CUSTOMER, now);
                profile.Phone = trimmedPhone;
            }
        }

        customer.Version++;
        customer.UpdatedAt = now;
        await db.SaveChangesAsync(ct);

        await eventBus.PublishAsync("CRM", new CustomerProfileUpdatedEvent(
            CustomerId: customer.Id,
            UserId: user.Id,
            Version: customer.Version,
            Type: customer.Type,
            DisplayName: customer.DisplayName,
            Email: user.Email,
            Phone: profile.Phone,
            Language: profile.Language,
            Address: null,
            Representatives: [],
            Owners: []
        ), ct);

        return (user.Email, profile.Phone);
    }

    public async Task UpdateLanguageAsync(Guid userId, Language language, CancellationToken ct = default)
    {
        var user = await db.Users.FindAsync([userId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "User not found.", 404);

        var customer = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        var profile = await db.PersonProfiles.FindAsync([customer.Id], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Profile not found.", 404);

        var now = clock.UtcNow;
        if (profile.Language != language)
        {
            LogChange(customer.Id, ChangeType.PROFILE, "Language", profile.Language.ToString(), language.ToString(), null, userId.ToString(), ActorType.CUSTOMER, now);
            profile.Language = language;
            customer.Version++;
            customer.UpdatedAt = now;
            await db.SaveChangesAsync(ct);

            await eventBus.PublishAsync("CRM", new CustomerProfileUpdatedEvent(
                CustomerId: customer.Id,
                UserId: user.Id,
                Version: customer.Version,
                Type: customer.Type,
                DisplayName: customer.DisplayName,
                Email: user.Email,
                Phone: profile.Phone,
                Language: profile.Language,
                Address: null,
                Representatives: [],
                Owners: []
            ), ct);
        }
    }

    private void LogChange(
        Guid customerId,
        ChangeType changeType,
        string field,
        string? oldValue,
        string? newValue,
        string? reason,
        string actor,
        ActorType actorType,
        DateTimeOffset now)
    {
        db.CustomerChangeLogs.Add(new CustomerChangeLog
        {
            CustomerId = customerId,
            ChangeType = changeType,
            Field = field,
            OldValue = oldValue,
            NewValue = newValue,
            Reason = reason,
            Actor = actor,
            ActorType = actorType,
            CreatedAt = now
        });
    }
}
