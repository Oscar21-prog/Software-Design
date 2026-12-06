using EBank.Aml.Contracts.Events;
using EBank.BuildingBlocks.Events;
using EBank.Cards.Contracts.Events;
using EBank.Cbs.Contracts.Events;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Contracts.Events;
using EBank.Loans.Contracts.Events;
using EBank.Notification.Application;
using EBank.Notification.Contracts.Providers;
using EBank.Notification.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EBank.Notification;

public static class NotificationModuleExtensions
{
    public static IServiceCollection AddNotificationModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connString = configuration.GetConnectionString("DefaultConnection");
        services.AddDbContext<NotificationDbContext>(options =>
            options.UseNpgsql(connString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "notification")));

        services.AddScoped<INotificationRepository, EfNotificationRepository>();
        services.AddScoped<NotificationDispatcher>();
        services.AddScoped<NotificationPreferencesService>();

        // Mock channel adapters (spec §12.8.6)
        services.AddSingleton<INotificationChannelAdapter, MockPushAdapter>();
        services.AddSingleton<INotificationChannelAdapter, MockEmailAdapter>();
        services.AddSingleton<INotificationChannelAdapter, MockSmsAdapter>();

        // Integration Event Handlers (spec §3.5 & §12.8.2)
        services.AddScoped<NotificationEventHandlers>();
        services.AddScoped<IIntegrationEventHandler<CustomerRegisteredEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<CustomerProfileUpdatedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<ConsentChangedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<KycApprovedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<KycInfoRequestedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<AccountOpenedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<AccountStatusChangedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<MandateChangedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<PaymentPendingApprovalEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<PaymentRejectedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<TransactionFailedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<TransactionCompletedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<OtpRequestedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<NewDeviceLoginEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<TransactionRejectedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<CardTransactionAuthorizedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<CardBlockedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<LoanInstallmentDueEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<LoanInstallmentMissedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());

        services.AddControllers().AddApplicationPart(typeof(NotificationModuleExtensions).Assembly);
        return services;
    }
}
