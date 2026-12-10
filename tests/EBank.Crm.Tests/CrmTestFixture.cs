using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Crm.Application;
using EBank.Crm.Contracts;
using EBank.Crm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Crm.Tests;

public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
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

public sealed class CrmTestFixture : IDisposable
{
    public CrmDbContext Db { get; }
    public FakeClock Clock { get; } = new();
    public FakeEventBus Bus { get; } = new();
    public PasswordService PasswordService { get; } = new();
    public RegistrationService Registration { get; }
    public CustomerStatusService StatusService { get; }
    public ProfileService ProfileService { get; }
    public CompanyService CompanyService { get; }
    public GdprService GdprService { get; }
    public Customer360Service Customer360 { get; }
    public ICrmInternalApi InternalApi { get; }

    public CrmTestFixture()
    {
        var options = new DbContextOptionsBuilder<CrmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        Db = new CrmDbContext(options);
        Registration = new RegistrationService(Db, PasswordService, Clock, Bus);
        StatusService = new CustomerStatusService(Db, Clock, Bus);
        ProfileService = new ProfileService(Db, PasswordService, Clock, Bus);
        CompanyService = new CompanyService(Db, Clock, Bus);
        GdprService = new GdprService(Db, Clock, Bus);
        Customer360 = new Customer360Service(Db, Clock);
        InternalApi = new CrmInternalApi(Db, PasswordService, Clock);
    }

    public void Dispose() => Db.Dispose();
}

