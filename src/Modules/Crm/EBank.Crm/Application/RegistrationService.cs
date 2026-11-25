using System.Security.Cryptography;
using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Crm.Domain;
using EBank.Crm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Crm.Application;

public sealed record StartRegistrationRequest(
    string FirstName,
    string LastName,
    string Email,
    string Phone,
    string Password,
    Language Language
);

public sealed record StartRegistrationResponse(
    string RegistrationToken,
    DateTimeOffset ExpiresAt
);

public sealed record CompleteRegistrationRequest(
    bool TermsAccepted,
    bool DataProcessing,
    bool Marketing,
    bool EStatements
);

public sealed record CompleteRegistrationResponse(
    Guid UserId,
    Guid CustomerId
);

public sealed class RegistrationService(
    CrmDbContext db,
    PasswordService passwordService,
    IClock clock,
    IEventBus eventBus)
{
    public async Task<StartRegistrationResponse> StartRegistrationAsync(
        StartRegistrationRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.FirstName) || string.IsNullOrWhiteSpace(request.LastName))
            throw new EBankException("VALIDATION_ERROR", "First name and last name are required.", 400);

        if (string.IsNullOrWhiteSpace(request.Email) || !request.Email.Contains('@'))
            throw new EBankException("VALIDATION_ERROR", "A valid email address is required.", 400);

        if (string.IsNullOrWhiteSpace(request.Phone))
            throw new EBankException("VALIDATION_ERROR", "Phone number is required.", 400);

        passwordService.ValidatePolicy(request.Password);

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var emailExists = await db.Users.AnyAsync(u => u.Email == normalizedEmail, ct);
        if (emailExists)
            throw new EBankException("EMAIL_ALREADY_USED", "Email address is already registered.", 409);

        var now = clock.UtcNow;
        var user = new User
        {
            Email = normalizedEmail,
            Status = UserStatus.PENDING,
            CreatedAt = now,
            UpdatedAt = now
        };
        user.PasswordHash = passwordService.HashPassword(user, request.Password);

        var customer = new Customer
        {
            UserId = user.Id,
            Type = CustomerType.INDIVIDUAL,
            Status = CustomerStatus.PROSPECT,
            DisplayName = $"{request.FirstName.Trim()} {request.LastName.Trim()}",
            CreatedAt = now,
            UpdatedAt = now
        };

        var profile = new PersonProfile
        {
            CustomerId = customer.Id,
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            Phone = request.Phone.Trim(),
            Language = request.Language
        };

        var tokenBytes = RandomNumberGenerator.GetBytes(32);
        var token = Convert.ToHexString(tokenBytes).ToLowerInvariant();
        var expiresAt = now.AddHours(24);

        var session = new RegistrationSession
        {
            Token = token,
            UserId = user.Id,
            CustomerId = customer.Id,
            ExpiresAt = expiresAt,
            IsCompleted = false
        };

        db.Users.Add(user);
        db.Customers.Add(customer);
        db.PersonProfiles.Add(profile);
        db.RegistrationSessions.Add(session);

        await db.SaveChangesAsync(ct);

        return new StartRegistrationResponse(token, expiresAt);
    }

    public async Task<CompleteRegistrationResponse> CompleteRegistrationAsync(
        string token,
        CompleteRegistrationRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new EBankException("REGISTRATION_TOKEN_INVALID", "Registration token is required.", 401);

        var now = clock.UtcNow;
        var session = await db.RegistrationSessions.FirstOrDefaultAsync(s => s.Token == token, ct);
        if (session is null || session.IsCompleted || session.ExpiresAt <= now)
            throw new EBankException("REGISTRATION_TOKEN_INVALID", "Registration token is invalid or has expired.", 401);

        if (!request.TermsAccepted)
            throw new EBankException("VALIDATION_ERROR", "Terms and conditions must be accepted.", 400);

        if (!request.DataProcessing)
            throw new EBankException("VALIDATION_ERROR", "Data processing consent is required.", 400);

        var user = await db.Users.FindAsync([session.UserId], ct)
            ?? throw new EBankException("USER_NOT_FOUND", "Associated user was not found.", 404);

        var customer = await db.Customers.FindAsync([session.CustomerId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Associated customer was not found.", 404);

        var profile = await db.PersonProfiles.FindAsync([session.CustomerId], ct)
            ?? throw new EBankException("PROFILE_NOT_FOUND", "Associated profile was not found.", 404);

        user.Status = UserStatus.ACTIVE;
        user.UpdatedAt = now;
        session.IsCompleted = true;

        var consentDp = new Consent
        {
            CustomerId = customer.Id,
            Purpose = ConsentPurpose.DATA_PROCESSING,
            Granted = true,
            GrantedAt = now
        };
        var consentMkt = new Consent
        {
            CustomerId = customer.Id,
            Purpose = ConsentPurpose.MARKETING,
            Granted = request.Marketing,
            GrantedAt = now
        };
        var consentEst = new Consent
        {
            CustomerId = customer.Id,
            Purpose = ConsentPurpose.E_STATEMENTS,
            Granted = request.EStatements,
            GrantedAt = now
        };

        db.Consents.AddRange(consentDp, consentMkt, consentEst);

        await db.SaveChangesAsync(ct);

        // Publish CUSTOMER_REGISTERED event
        var registeredEvent = new CustomerRegisteredEvent(
            CustomerId: customer.Id,
            UserId: user.Id,
            Type: customer.Type,
            DisplayName: customer.DisplayName,
            Email: user.Email,
            Phone: profile.Phone,
            Language: profile.Language
        );

        await eventBus.PublishAsync("CRM", registeredEvent, ct);

        return new CompleteRegistrationResponse(user.Id, customer.Id);
    }
}

