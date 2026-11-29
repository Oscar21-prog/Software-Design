using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Notification.Application;
using EBank.Notification.Contracts.Providers;
using EBank.Notification.Domain;
using FluentAssertions;
using Xunit;

namespace EBank.Notification.Tests;

public sealed class CbsEventHandlersTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeEventBus : IEventBus
    {
        public Task PublishAsync<TEvent>(string sourceModule, TEvent @event, CancellationToken ct = default)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    private sealed class SpyAdapter(NotificationChannel channel) : INotificationChannelAdapter
    {
        public NotificationChannel Channel => channel;
        public List<(string Recipient, string? Title, string Body)> Sent { get; } = [];

        public Task<DeliveryStatus> SendAsync(string recipient, string? title, string body, CancellationToken ct = default)
        {
            Sent.Add((recipient, title, body));
            return Task.FromResult(DeliveryStatus.DELIVERED);
        }
    }

    private sealed class StubRepo : INotificationRepository
    {
        public RecipientContact? Contact { get; set; }
        public NotificationLanguage Lang { get; set; } = NotificationLanguage.EN;
        public List<NotificationMessage> Saved { get; } = [];

        public Task<NotificationLanguage> GetUserLanguageAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(Lang);
        public Task<NotificationTemplate?> FindTemplateAsync(string eventType, string? variant, NotificationLanguage language, CancellationToken ct = default) =>
            Task.FromResult(DefaultTemplatesSeed.GetAll().FirstOrDefault(t => t.EventType == eventType && t.Variant == variant && t.Language == language));
        public Task<NotificationPreference?> GetPreferenceAsync(Guid userId, NotificationCategory category, CancellationToken ct = default) => Task.FromResult<NotificationPreference?>(null);
        public Task<RecipientContact?> GetContactAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(Contact);
        public Task<IReadOnlyList<PushToken>> GetPushTokensAsync(Guid userId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PushToken>>([]);
        public Task<bool> ExistsMessageAsync(Guid eventId, Guid userId, NotificationChannel channel, CancellationToken ct = default) => Task.FromResult(false);
        public Task SaveMessageAsync(NotificationMessage message, CancellationToken ct = default) { Saved.Add(message); return Task.CompletedTask; }
        public Task UpsertContactAndSettingsAsync(RecipientContact contact, NotificationLanguage? initialLanguage, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateMarketingConsentAsync(Guid userId, bool granted, DateTimeOffset updatedAt, CancellationToken ct = default) => Task.CompletedTask;
        public Task RemoveInvalidPushTokenAsync(Guid pushTokenId, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task CbsOtpRequestedEvent_DispatchesSmsWithRealCode_AndMasksStoredCopy()
    {
        var userId = Guid.NewGuid();
        var repo = new StubRepo
        {
            Contact = new RecipientContact { UserId = userId, Email = "victor@ebank.lt", Phone = "+37061111111" }
        };
        var sms = new SpyAdapter(NotificationChannel.SMS);
        var email = new SpyAdapter(NotificationChannel.EMAIL);
        var dispatcher = new NotificationDispatcher(repo, [sms, email], new FakeEventBus(), new FakeClock());
        var handler = new OtpRequestedHandler(dispatcher);

        await handler.HandleAsync(Guid.NewGuid(), new OtpRequestedEvent(userId, "918273", OtpPurpose.LOGIN));

        sms.Sent.Should().ContainSingle();
        sms.Sent[0].Body.Should().Contain("918273");
        email.Sent.Should().BeEmpty();
        repo.Saved.Should().ContainSingle();
        repo.Saved[0].Body.Should().Contain("******").And.NotContain("918273");
    }

    [Fact]
    public async Task CbsAccountOpenedEvent_DispatchesEmailWithIbanAndCurrency()
    {
        var userId = Guid.NewGuid();
        var repo = new StubRepo
        {
            Contact = new RecipientContact { UserId = userId, Email = "victor@ebank.lt", Phone = "+37061111111" }
        };
        var email = new SpyAdapter(NotificationChannel.EMAIL);
        var dispatcher = new NotificationDispatcher(repo, [email], new FakeEventBus(), new FakeClock());
        var handler = new AccountOpenedHandler(dispatcher);

        await handler.HandleAsync(Guid.NewGuid(), new AccountOpenedEvent(userId, Guid.NewGuid(), Guid.NewGuid(), "LT121000011101001000", "EUR", AccountType.CURRENT));

        email.Sent.Should().ContainSingle();
        email.Sent[0].Title.Should().Be("Account opened");
        email.Sent[0].Body.Should().Be("Your new EUR account LT121000011101001000 is ready.");
    }

    [Fact]
    public async Task CbsTransactionCompletedEvent_DispatchesIncomingVariant()
    {
        var userId = Guid.NewGuid();
        var repo = new StubRepo
        {
            Contact = new RecipientContact { UserId = userId, Email = "victor@ebank.lt", Phone = "+37061111111" }
        };
        var email = new SpyAdapter(NotificationChannel.EMAIL);
        var dispatcher = new NotificationDispatcher(repo, [email], new FakeEventBus(), new FakeClock());
        var handler = new TransactionCompletedHandler(dispatcher);

        await handler.HandleAsync(Guid.NewGuid(), new TransactionCompletedEvent(
            userId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), TransactionType.INTERNAL,
            50.00m, "EUR", 50.00m, TransactionDirection.INCOMING, "Oscar Marin", "LT"));

        email.Sent.Should().ContainSingle();
        email.Sent[0].Title.Should().Be("Payment received");
        email.Sent[0].Body.Should().Be("You received 50.00 EUR from Oscar Marin.");
    }
}
