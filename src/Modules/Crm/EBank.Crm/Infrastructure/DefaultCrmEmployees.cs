using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Crm.Application;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Crm.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EBank.Crm.Infrastructure;

public sealed record DefaultEmployeeSeed(
    Guid UserId,
    string Email,
    string FullName,
    string Role,
    string Phone
);

/// <summary>
/// Default bank employee users owned by CRM (Decision D-021).
/// User IDs match CBS DefaultEmployees and AML DefaultAmlEmployees so back-office login
/// (POST /api/v1/auth/login -> POST /internal/crm/users/authenticate) works end-to-end.
/// </summary>
public static class DefaultCrmEmployees
{
    public const string DefaultPassword = "Employee123!";

    public static readonly Guid SupportUserId = Guid.Parse("e0000000-0000-0000-0000-000000000001");
    public static readonly Guid ComplianceUserId = Guid.Parse("e0000000-0000-0000-0000-000000000002");
    public static readonly Guid LoanOfficerUserId = Guid.Parse("e0000000-0000-0000-0000-000000000003");
    public static readonly Guid AccountantUserId = Guid.Parse("e0000000-0000-0000-0000-000000000004");
    public static readonly Guid AdminUserId = Guid.Parse("e0000000-0000-0000-0000-000000000005");

    public static readonly IReadOnlyList<DefaultEmployeeSeed> All =
    [
        new(SupportUserId, "support@ebank.lt", "Support Employee", "SUPPORT", "+37060000001"),
        new(ComplianceUserId, "compliance@ebank.lt", "Compliance Officer", "COMPLIANCE", "+37060000002"),
        new(LoanOfficerUserId, "loans@ebank.lt", "Loan Officer", "LOAN_OFFICER", "+37060000003"),
        new(AccountantUserId, "accountant@ebank.lt", "Bank Accountant", "ACCOUNTANT", "+37060000004"),
        new(AdminUserId, "admin@ebank.lt", "Bank Administrator", "ADMIN", "+37060000005"),
    ];

    public static bool IsDefaultEmployee(Guid userId) => All.Any(e => e.UserId == userId);

    public static DefaultEmployeeSeed? FindByEmail(string email) =>
        All.FirstOrDefault(e => string.Equals(e.Email, email, StringComparison.OrdinalIgnoreCase));
}

public static class CrmEmployeeSeeder
{
    public static async Task SeedAsync(
        CrmDbContext db,
        PasswordService passwordService,
        IClock clock,
        IEventBus? eventBus = null,
        CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var added = new List<DefaultEmployeeSeed>();

        foreach (var emp in DefaultCrmEmployees.All)
        {
            var exists = await db.Users.AnyAsync(u => u.Id == emp.UserId || u.Email == emp.Email, ct);
            if (!exists)
            {
                var user = new User
                {
                    Id = emp.UserId,
                    Email = emp.Email,
                    Status = UserStatus.ACTIVE,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                user.PasswordHash = passwordService.HashPassword(user, DefaultCrmEmployees.DefaultPassword);
                db.Users.Add(user);
                added.Add(emp);
            }
        }

        if (added.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        // Sync employee email and phone to Notification so login OTP SMS delivery works for back-office employees.
        if (eventBus is not null)
        {
            foreach (var emp in DefaultCrmEmployees.All)
            {
                await eventBus.PublishAsync("CRM", new CustomerProfileUpdatedEvent(
                    CustomerId: emp.UserId,
                    UserId: emp.UserId,
                    Version: 1,
                    Type: CustomerType.INDIVIDUAL,
                    DisplayName: emp.FullName,
                    Email: emp.Email,
                    Phone: emp.Phone,
                    Language: Language.EN,
                    Address: null,
                    Representatives: [],
                    Owners: []
                ), ct);
            }
        }
    }
}

public sealed class CrmEmployeeSeederHostedService(
    IServiceScopeFactory scopeFactory,
    ILogger<CrmEmployeeSeederHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
            var passwordService = scope.ServiceProvider.GetRequiredService<PasswordService>();
            var clock = scope.ServiceProvider.GetRequiredService<IClock>();
            var eventBus = scope.ServiceProvider.GetService<IEventBus>();

            await CrmEmployeeSeeder.SeedAsync(db, passwordService, clock, eventBus, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Skipping default CRM employee seeding during startup.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
