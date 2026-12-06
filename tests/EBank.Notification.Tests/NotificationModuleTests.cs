using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Notification.Application;
using EBank.Notification.Contracts.Events;
using EBank.Notification.Contracts.Providers;
using EBank.Notification.Domain;
using EBank.Notification.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace EBank.Notification.Tests;

public sealed class NotificationModuleTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class RecordingEventBus : IEventBus
    {
        public List<object> Published { get; } = [];
        public Task PublishAsync<TEvent>(string sourceModule, TEvent @event, CancellationToken ct = default) where TEvent : IIntegrationEvent
        {
            Published.Add(@event!);
            return Task.CompletedTask;
        }
    }

    private static NotificationDbContext CreateDb()
    {
        var opts = new DbContextOptionsBuilder<NotificationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new NotificationDbContext(opts);
    }

    [Fact]
    public async Task OtpRequested_SendsOnlySms_AndMasksCodeInStoredMessage()
    {
        await using var db = CreateDb();
        var clock = new FakeClock();
        var bus = new RecordingEventBus();
        var userId = Guid.NewGuid();

        db.Contacts.Add(new RecipientContact
        {
            UserId = userId,
            CustomerId = Guid.NewGuid(),
            Email = "oscar@example.com",
            Phone = "+37060011223",
            UpdatedAt = clock.UtcNow
        });
        await db.SaveChangesAsync();

        var repo = new EfNotificationRepository(db);
        INotificationChannelAdapter[] adapters =
        [
            new MockPushAdapter(NullLogger<MockPushAdapter>.Instance),
            new MockEmailAdapter(NullLogger<MockEmailAdapter>.Instance),
            new MockSmsAdapter(NullLogger<MockSmsAdapter>.Instance)
        ];

        var dispatcher = new NotificationDispatcher(repo, adapters, bus, clock);
        var eventId = Guid.NewGuid();

        await dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            "OTP_REQUESTED",
            null,
            userId,
            new Dictionary<string, object?> { ["code"] = "482910" }
        ));

        var saved = await db.Notifications.ToListAsync();
        saved.Should().ContainSingle();
        saved[0].Channel.Should().Be(NotificationChannel.SMS);
        saved[0].Status.Should().Be(DeliveryStatus.DELIVERED);
        saved[0].Body.Should().Contain("******");
        saved[0].Body.Should().NotContain("482910");
    }

    [Fact]
    public async Task MandatoryNotification_FallsBackFromPushToSms_WhenPushFails()
    {
        await using var db = CreateDb();
        var clock = new FakeClock();
        var bus = new RecordingEventBus();
        var userId = Guid.NewGuid();

        db.Contacts.Add(new RecipientContact
        {
            UserId = userId,
            CustomerId = Guid.NewGuid(),
            Email = "user@example.com",
            Phone = "+37060099887",
            UpdatedAt = clock.UtcNow
        });
        db.PushTokens.Add(new PushToken
        {
            UserId = userId,
            DeviceId = "dev-1",
            Platform = DevicePlatform.IOS,
            Token = "token-fail-push", // deterministic failure trigger in BaseMockChannelAdapter
            UpdatedAt = clock.UtcNow
        });
        await db.SaveChangesAsync();

        var repo = new EfNotificationRepository(db);
        INotificationChannelAdapter[] adapters =
        [
            new MockPushAdapter(NullLogger<MockPushAdapter>.Instance),
            new MockEmailAdapter(NullLogger<MockEmailAdapter>.Instance),
            new MockSmsAdapter(NullLogger<MockSmsAdapter>.Instance)
        ];

        var dispatcher = new NotificationDispatcher(repo, adapters, bus, clock);
        await dispatcher.DispatchAsync(new DispatchNotificationCommand(
            Guid.NewGuid(),
            "CARD_BLOCKED",
            null,
            userId,
            new Dictionary<string, object?> { ["cardLast4"] = "4242" }
        ));

        var messages = await db.Notifications.OrderBy(x => x.CreatedAt).ToListAsync();
        messages.Should().HaveCount(2);
        messages[0].Channel.Should().Be(NotificationChannel.PUSH);
        messages[0].Status.Should().Be(DeliveryStatus.FAILED);
        messages[1].Channel.Should().Be(NotificationChannel.SMS);
        messages[1].Status.Should().Be(DeliveryStatus.DELIVERED);
        bus.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task PreferencesService_EnforcesSecurityAndMarketingConsentRules_AndPushTokenLifecycle()
    {
        await using var db = CreateDb();
        var clock = new FakeClock();
        var userId = Guid.NewGuid();

        db.Contacts.Add(new RecipientContact
        {
            UserId = userId,
            CustomerId = Guid.NewGuid(),
            Email = "user@example.com",
            MarketingConsent = false,
            UpdatedAt = clock.UtcNow
        });
        await db.SaveChangesAsync();

        var service = new NotificationPreferencesService(db, clock);

        // SECURITY is never editable
        var actSec = () => service.UpdatePreferenceAsync(
            userId, "SECURITY", new UpdateNotificationPreferenceRequest(false, false, false));
        (await actSec.Should().ThrowAsync<EBankException>())
            .Which.Code.Should().Be("CATEGORY_NOT_EDITABLE");

        // MARKETING requires MarketingConsent == true
        var actMkt = () => service.UpdatePreferenceAsync(
            userId, "MARKETING", new UpdateNotificationPreferenceRequest(true, false, false));
        (await actMkt.Should().ThrowAsync<EBankException>())
            .Which.Code.Should().Be("CATEGORY_NOT_EDITABLE");

        // Language switch LT / EN (NTF-09)
        var settings = await service.UpdateSettingsAsync(userId, new UpdateNotificationSettingsRequest("LT"));
        settings.Language.Should().Be("LT");

        // Push token register & remove (NTF-08)
        var token = await service.RegisterPushTokenAsync(userId, "iphone-15", new RegisterPushTokenRequest("IOS", "apns-xyz"));
        token.DeviceId.Should().Be("iphone-15");

        await service.RemovePushTokenAsync(userId, "iphone-15");
        (await db.PushTokens.CountAsync()).Should().Be(0);
    }
}
