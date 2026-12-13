using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Time;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Domain;
using EBank.Crm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Crm.Application;

public sealed class CrmInternalApi(
    CrmDbContext db,
    PasswordService passwordService,
    IClock clock) : ICrmInternalApi
{
    public async Task<AuthenticateUserResponse> AuthenticateUserAsync(
        AuthenticateUserRequest request,
        CancellationToken ct = default)
    {
        var email = request.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

        // Ensure default bank employees (D-021) are available even if startup seeding hasn't run yet.
        if (user is null && DefaultCrmEmployees.FindByEmail(email) is { } defaultEmp)
        {
            var seedNow = clock.UtcNow;
            var empUser = new User
            {
                Id = defaultEmp.UserId,
                Email = defaultEmp.Email,
                Status = UserStatus.ACTIVE,
                CreatedAt = seedNow,
                UpdatedAt = seedNow
            };
            empUser.PasswordHash = passwordService.HashPassword(empUser, DefaultCrmEmployees.DefaultPassword);
            db.Users.Add(empUser);
            await db.SaveChangesAsync(ct);
            user = empUser;
        }

        var now = clock.UtcNow;

        if (user is not null && user.LockedUntil.HasValue && user.LockedUntil.Value > now)
        {
            throw new EBankException("USER_LOCKED", "User account is locked due to repeated failed login attempts.", 403);
        }

        if (user is null || !passwordService.VerifyPassword(user, request.Password))
        {
            if (user is not null)
            {
                user.FailedLogins++;
                if (user.FailedLogins >= 5)
                {
                    user.LockedUntil = now.AddMinutes(15);
                }
                user.UpdatedAt = now;
                await db.SaveChangesAsync(ct);
            }

            throw new EBankException("INVALID_CREDENTIALS", "Invalid email or password.", 401);
        }

        user.FailedLogins = 0;
        user.LockedUntil = null;
        user.UpdatedAt = now;

        var customer = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == user.Id && c.Type == CustomerType.INDIVIDUAL, ct);

        await db.SaveChangesAsync(ct);

        if (customer is null)
        {
            // Decision D-021: Bank employees authenticate via CRM without having an INDIVIDUAL customer record.
            if (DefaultCrmEmployees.IsDefaultEmployee(user.Id))
            {
                return new AuthenticateUserResponse(
                    user.Id,
                    user.Status,
                    Guid.Empty,
                    CustomerStatus.ACTIVE
                );
            }

            throw new EBankException("CUSTOMER_NOT_FOUND", "Customer profile was not found for this user.", 404);
        }

        return new AuthenticateUserResponse(
            user.Id,
            user.Status,
            customer.Id,
            customer.Status
        );
    }

    public async Task<CustomerSummaryResponse?> GetCustomerByIdAsync(
        Guid customerId,
        CancellationToken ct = default)
    {
        var customer = await db.Customers.FindAsync([customerId], ct);
        if (customer is null) return null;

        return new CustomerSummaryResponse(
            customer.Id,
            customer.Type,
            customer.Status,
            customer.KycStatus,
            customer.UserId,
            customer.DisplayName
        );
    }

    public async Task<IReadOnlyList<CompanyRepresentativeResponse>> GetCompanyRepresentativesAsync(
        Guid companyCustomerId,
        CancellationToken ct = default)
    {
        var reps = await db.Representatives
            .Where(r => r.CompanyCustomerId == companyCustomerId)
            .ToListAsync(ct);

        if (reps.Count == 0) return [];

        var personIds = reps.Select(r => r.PersonCustomerId).Distinct().ToList();
        var customers = await db.Customers
            .Where(c => personIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, ct);

        return reps
            .Where(r => customers.ContainsKey(r.PersonCustomerId))
            .Select(r =>
            {
                var person = customers[r.PersonCustomerId];
                return new CompanyRepresentativeResponse(
                    r.PersonCustomerId,
                    person.UserId,
                    person.DisplayName,
                    r.Role,
                    r.ValidFrom,
                    r.ValidTo
                );
            })
            .ToList();
    }
}

