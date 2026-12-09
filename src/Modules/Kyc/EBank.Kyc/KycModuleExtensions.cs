using EBank.Aml.Contracts.Events;
using EBank.BuildingBlocks.Events;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Application;
using EBank.Kyc.Contracts.Providers;
using EBank.Kyc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EBank.Kyc;

public static class KycModuleExtensions
{
    public static IServiceCollection AddKycModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connString = configuration.GetConnectionString("DefaultConnection");
        services.AddDbContext<KycDbContext>(options =>
            options.UseNpgsql(connString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "kyc")));

        // Mock external adapters (Spec §1.4, §6.10.5)
        services.AddScoped<IIdvProviderAdapter, MockIdvProviderAdapter>();
        services.AddScoped<ICompanyRegistryAdapter, MockCompanyRegistryAdapter>();

        // Application services
        services.AddScoped<KycCaseService>();
        services.AddScoped<KycReviewService>();
        services.AddScoped<KycLifecycleService>();

        // Event consumers (Spec §6.10.4)
        services.AddScoped<IIntegrationEventHandler<CustomerRegisteredEvent>, CustomerRegisteredKycHandler>();
        services.AddScoped<IIntegrationEventHandler<CustomerProfileUpdatedEvent>, CustomerProfileUpdatedKycHandler>();
        services.AddScoped<IIntegrationEventHandler<CustomerStatusChangedEvent>, CustomerStatusChangedKycHandler>();
        services.AddScoped<IIntegrationEventHandler<SensitiveDataChangedEvent>, SensitiveDataChangedKycHandler>();
        services.AddScoped<IIntegrationEventHandler<ScreeningCompletedEvent>, ScreeningCompletedKycHandler>();

        services.AddControllers().AddApplicationPart(typeof(KycModuleExtensions).Assembly);
        return services;
    }
}
