using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Notification.Application;
using EBank.Notification.Contracts.Providers;
using EBank.Notification.Domain;
using EBank.Notification.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EBank.Notification.Tests;

public sealed class NotificationEventBusIntegrationTests
{
    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public async Task InMemoryEventBus_RoutesCustomerRegisteredAndTransactionCompleted_ToNotificationDb()
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();

        services.AddSingleton<IClock, FixedClock>();
        services.AddDbContext<NotificationDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddScoped<INotificationRepository, EfNotificationRepository>();
        services.AddScoped<NotificationDispatcher>();
        services.AddScoped<NotificationPreferencesService>();
        services.AddSingleton<INotificationChannelAdapter, MockPushAdapter>();
        services.AddSingleton<INotificationChannelAdapter, MockEmailAdapter>();
        services.AddSingleton<INotificationChannelAdapter, MockSmsAdapter>();
        services.AddSingleton<ILogger<MockPushAdapter>>(NullLogger<MockPushAdapter>.Instance);
        services.AddSingleton<ILogger<MockEmailAdapter>>(NullLogger<MockEmailAdapter>.Instance);
        services.AddSingleton<ILogger<MockSmsAdapter>>(NullLogger<MockSmsAdapter>.Instance);

        services.AddScoped<NotificationEventHandlers>();
        services.AddScoped<IIntegrationEventHandler<CustomerRegisteredEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddScoped<IIntegrationEventHandler<TransactionCompletedEvent>>(sp => sp.GetRequiredService<NotificationEventHandlers>());
        services.AddSingleton<IEventBus, InMemoryEventBus>();

        await using var provider = services.BuildServiceProvider();
        var bus = provider.GetRequiredService<IEventBus>();

        var userId = Guid.NewGuid();
        var customerId = Guid.NewGuid();

        await bus.PublishAsync("Crm", new CustomerRegisteredEvent(
            customerId,
            userId,
            CustomerType.INDIVIDUAL,
            "Oscar Marin",
            "oscar@ebank.lt",
            "+37060011122",
            Language.LT));

        await bus.PublishAsync("Cbs", new TransactionCompletedEvent(
            userId,
            customerId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            TransactionType.SEPA,
            125.50m,
            "EUR",
            125.50m,
            TransactionDirection.INCOMING,
            "Vilnius Tech",
            "LT"));

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

        var contact = await db.Contacts.SingleAsync(x => x.UserId == userId);
        contact.Email.Should().Be("oscar@ebank.lt");
        (await db.Settings.SingleAsync(x => x.UserId == userId)).Language.Should().Be(NotificationLanguage.LT);

        var emailMsg = await db.Notifications.SingleAsync(x => x.UserId == userId && x.Channel == NotificationChannel.EMAIL);
        emailMsg.Status.Should().Be(DeliveryStatus.DELIVERED);
        emailMsg.Title.Should().Be("Gautas mokėjimas");
        emailMsg.Body.Should().Be("Gavote 125.50 EUR iš Vilnius Tech.");
    }
}
