using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Kyc.Application;
using EBank.Kyc.Contracts.Providers;
using EBank.Kyc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Kyc.Tests;

public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    public void Advance(TimeSpan by) => UtcNow += by;
}

public sealed class FakeEventBus : IEventBus
{
    public List<object> Published { get; } = [];
    public IEnumerable<T> OfType<T>() => Published.OfType<T>();

    public Task PublishAsync<TEvent>(string sourceModule, TEvent @event, CancellationToken ct = default)
        where TEvent : IIntegrationEvent
    {
        Published.Add(@event!);
        return Task.CompletedTask;
    }
}

public sealed class KycTestFixture : IDisposable
{
    public KycDbContext Db { get; }
    public FakeClock Clock { get; } = new();
    public FakeEventBus Bus { get; } = new();
    public IIdvProviderAdapter Idv { get; }
    public ICompanyRegistryAdapter Registry { get; }
    public KycCaseService CaseService { get; }
    public KycReviewService ReviewService { get; }
    public KycLifecycleService LifecycleService { get; }
    public CustomerRegisteredKycHandler RegisteredHandler { get; }
    public CustomerProfileUpdatedKycHandler ProfileUpdatedHandler { get; }
    public SensitiveDataChangedKycHandler SensitiveDataChangedHandler { get; }
    public ScreeningCompletedKycHandler ScreeningCompletedHandler { get; }

    public KycTestFixture()
    {
        var options = new DbContextOptionsBuilder<KycDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        Db = new KycDbContext(options);
        Idv = new MockIdvProviderAdapter(Clock);
        Registry = new MockCompanyRegistryAdapter(Clock);
        CaseService = new KycCaseService(Db, Idv, Registry, Clock, Bus);
        ReviewService = new KycReviewService(Db, Clock, Bus);
        LifecycleService = new KycLifecycleService(Db, Clock, Bus);
        RegisteredHandler = new CustomerRegisteredKycHandler(Db, Clock, Bus);
        ProfileUpdatedHandler = new CustomerProfileUpdatedKycHandler(Db, Clock);
        SensitiveDataChangedHandler = new SensitiveDataChangedKycHandler(Db, Clock, Bus);
        ScreeningCompletedHandler = new ScreeningCompletedKycHandler(Db, CaseService, Clock);
    }

    public void Dispose() => Db.Dispose();
}
