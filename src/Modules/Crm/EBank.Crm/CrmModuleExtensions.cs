using EBank.BuildingBlocks.Events;
using EBank.Crm.Application;
using EBank.Crm.Contracts;
using EBank.Crm.Infrastructure;
using EBank.Kyc.Contracts.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EBank.Crm;

public static class CrmModuleExtensions
{
    public static IServiceCollection AddCrmModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connString = configuration.GetConnectionString("DefaultConnection");
        services.AddDbContext<CrmDbContext>(options =>
            options.UseNpgsql(connString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "crm")));

        services.AddSingleton<PasswordService>();
        services.AddScoped<RegistrationService>();
        services.AddScoped<CustomerStatusService>();
        services.AddScoped<ProfileService>();
        services.AddScoped<CompanyService>();
        services.AddScoped<GdprService>();
        services.AddScoped<Customer360Service>();
        services.AddScoped<ICrmInternalApi, CrmInternalApi>();
        services.AddHostedService<CrmEmployeeSeederHostedService>();

        // Event consumers
        services.AddScoped<IIntegrationEventHandler<KycCaseOpenedEvent>, KycCaseOpenedHandler>();
        services.AddScoped<IIntegrationEventHandler<KycApprovedEvent>, KycApprovedHandler>();
        services.AddScoped<IIntegrationEventHandler<KycRejectedEvent>, KycRejectedHandler>();
        services.AddScoped<IIntegrationEventHandler<KycExpiredEvent>, KycExpiredHandler>();

        services.AddControllers().AddApplicationPart(typeof(CrmModuleExtensions).Assembly);
        return services;
    }
}
