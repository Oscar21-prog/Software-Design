using EBank.Aml.Application;
using EBank.Aml.Contracts.Internal;
using EBank.Aml.Infrastructure;
using EBank.BuildingBlocks.Events;
using EBank.Cards.Contracts.Events;
using EBank.Cbs.Contracts.Events;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Contracts.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EBank.Aml;

public static class AmlModuleExtensions
{
    public static IServiceCollection AddAmlModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connString = configuration.GetConnectionString("DefaultConnection");
        services.AddDbContext<AmlDbContext>(options =>
            options.UseNpgsql(connString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "aml")));

        services.AddScoped<IAmlRepository, EfAmlRepository>();
        services.AddScoped<IAmlInternalApi, AmlScreeningService>();
        services.AddScoped<AmlAuditService>();
        services.AddScoped<IFiuClient, MockFiuClient>();
        services.AddScoped<AmlCaseService>();

        // Event consumers (spec §11.8.3)
        services.AddScoped<IIntegrationEventHandler<TransactionCompletedEvent>, TransactionCompletedHandler>();
        services.AddScoped<IIntegrationEventHandler<CardTransactionAuthorizedEvent>, CardTransactionAuthorizedHandler>();
        services.AddScoped<IIntegrationEventHandler<AmlScreeningFailedEvent>, AmlScreeningFailedHandler>();
        services.AddScoped<IIntegrationEventHandler<ScreeningRequestedEvent>, ScreeningRequestedHandler>();
        services.AddScoped<IIntegrationEventHandler<KycApprovedEvent>, KycApprovedHandler>();
        services.AddScoped<IIntegrationEventHandler<KycRejectedEvent>, KycRejectedHandler>();
        services.AddScoped<IIntegrationEventHandler<CustomerActivatedEvent>, CustomerActivatedHandler>();

        services.AddControllers().AddApplicationPart(typeof(AmlModuleExtensions).Assembly);
        return services;
    }
}
