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

        // Mock channel adapters (Spec §12.8.2)
        services.AddSingleton<INotificationChannelAdapter, MockPushAdapter>();
        services.AddSingleton<INotificationChannelAdapter, MockEmailAdapter>();
        services.AddSingleton<INotificationChannelAdapter, MockSmsAdapter>();

        // CRM & KYC event handlers
        services.AddScoped<IIntegrationEventHandler<CustomerRegisteredEvent>, CustomerRegisteredHandler>();
        services.AddScoped<IIntegrationEventHandler<CustomerProfileUpdatedEvent>, CustomerProfileUpdatedHandler>();
        services.AddScoped<IIntegrationEventHandler<ConsentChangedEvent>, ConsentChangedHandler>();
        services.AddScoped<IIntegrationEventHandler<KycApprovedEvent>, KycApprovedHandler>();
        services.AddScoped<IIntegrationEventHandler<KycInfoRequestedEvent>, KycInfoRequestedHandler>();

        // CBS event handlers
        services.AddScoped<IIntegrationEventHandler<OtpRequestedEvent>, OtpRequestedHandler>();
        services.AddScoped<IIntegrationEventHandler<NewDeviceLoginEvent>, NewDeviceLoginHandler>();
        services.AddScoped<IIntegrationEventHandler<AccountOpenedEvent>, AccountOpenedHandler>();
        services.AddScoped<IIntegrationEventHandler<AccountStatusChangedEvent>, AccountStatusChangedHandler>();
        services.AddScoped<IIntegrationEventHandler<MandateChangedEvent>, MandateChangedHandler>();
        services.AddScoped<IIntegrationEventHandler<PaymentPendingApprovalEvent>, PaymentPendingApprovalHandler>();
        services.AddScoped<IIntegrationEventHandler<PaymentRejectedEvent>, PaymentRejectedHandler>();
        services.AddScoped<IIntegrationEventHandler<TransactionCompletedEvent>, TransactionCompletedHandler>();
        services.AddScoped<IIntegrationEventHandler<TransactionFailedEvent>, TransactionFailedHandler>();

        // Cards, Loans & AML event handlers
        services.AddScoped<IIntegrationEventHandler<CardTransactionAuthorizedEvent>, CardTransactionAuthorizedHandler>();
        services.AddScoped<IIntegrationEventHandler<CardBlockedEvent>, CardBlockedHandler>();
        services.AddScoped<IIntegrationEventHandler<LoanInstallmentDueEvent>, LoanInstallmentDueHandler>();
        services.AddScoped<IIntegrationEventHandler<LoanInstallmentMissedEvent>, LoanInstallmentMissedHandler>();
        services.AddScoped<IIntegrationEventHandler<TransactionRejectedEvent>, AmlTransactionRejectedHandler>();

        return services;
    }
}
