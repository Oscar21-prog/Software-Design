using System.Globalization;
using EBank.Aml.Application;
using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Internal;
using EBank.Aml.Domain;
using EBank.Aml.Infrastructure;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using Microsoft.EntityFrameworkCore;

namespace EBank.Aml.Tests;

public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    public void Advance(TimeSpan by) => UtcNow += by;
}

public sealed record PublishedEvent(string SourceModule, object Event);

public sealed class FakeEventBus : IEventBus
{
    public List<PublishedEvent> Published { get; } = [];

    public Task PublishAsync<TEvent>(string sourceModule, TEvent @event, CancellationToken ct = default)
        where TEvent : IIntegrationEvent
    {
        Published.Add(new PublishedEvent(sourceModule, @event!));
        return Task.CompletedTask;
    }

    public IReadOnlyList<TEvent> OfType<TEvent>() =>
        Published.Select(p => p.Event).OfType<TEvent>().ToList();
}

public sealed class StubFiuClient : IFiuClient
{
    public Func<FiuReportSubmission, CancellationToken, Task<FiuSubmissionResult>> Handler { get; set; } =
        (_, _) => Task.FromResult(new FiuSubmissionResult("FNTT-2026-000123"));

    public List<FiuReportSubmission> Submissions { get; } = [];

    public Task<FiuSubmissionResult> SubmitReportAsync(FiuReportSubmission submission, CancellationToken ct = default)
    {
        Submissions.Add(submission);
        return Handler(submission, ct);
    }
}

public sealed class AmlTestFixture : IDisposable
{
    public FakeClock Clock { get; } = new();
    public FakeEventBus EventBus { get; } = new();
    public StubFiuClient FiuClient { get; } = new();
    public AmlDbContext Db { get; }
    public EfAmlRepository Repository { get; }
    public AmlScreeningService Screening { get; }
    public AmlAuditService Audit { get; }
    public AmlCaseService Cases { get; }
    public TransactionCompletedHandler OnTransactionCompleted { get; }
    public CardTransactionAuthorizedHandler OnCardTransactionAuthorized { get; }
    public AmlScreeningFailedHandler OnAmlScreeningFailed { get; }
    public ScreeningRequestedHandler OnScreeningRequested { get; }
    public KycApprovedHandler OnKycApproved { get; }
    public KycRejectedHandler OnKycRejected { get; }
    public CustomerActivatedHandler OnCustomerActivated { get; }

    public AmlTestFixture()
    {
        var options = new DbContextOptionsBuilder<AmlDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        Db = new AmlDbContext(options);
        Db.Database.EnsureCreated(); // Applies HasData seed (R1..R3, KP/IR, AmlConfig, WatchlistEntry).
        Repository = new EfAmlRepository(Db, Clock);
        Screening = new AmlScreeningService(Repository, Clock);
        Audit = new AmlAuditService(Repository, Clock);
        Cases = new AmlCaseService(Repository, Audit, FiuClient, EventBus, Clock);
        OnTransactionCompleted = new TransactionCompletedHandler(Repository, Clock);
        OnCardTransactionAuthorized = new CardTransactionAuthorizedHandler(Repository, Clock);
        OnAmlScreeningFailed = new AmlScreeningFailedHandler(Repository, Clock);
        OnScreeningRequested = new ScreeningRequestedHandler(Repository, EventBus, Clock);
        OnKycApproved = new KycApprovedHandler(Repository, Clock);
        OnKycRejected = new KycRejectedHandler(Repository, Clock);
        OnCustomerActivated = new CustomerActivatedHandler(Repository, Clock);
    }

    public async Task<AmlCustomer> AddCustomerAsync(
        RiskLevel? riskLevel = RiskLevel.LOW,
        AmlKycStatus? kycStatus = AmlKycStatus.APPROVED,
        string name = "Jonas Jonaitis")
    {
        var customer = new AmlCustomer
        {
            CustomerId = Guid.NewGuid(),
            Name = name,
            Type = AmlCustomerType.INDIVIDUAL,
            IdentificationCode = "39001010001",
            KycRiskLevel = riskLevel,
            KycStatus = kycStatus,
            CustomerSince = DateOnly.FromDateTime(Clock.UtcNow.UtcDateTime),
            UpdatedAt = Clock.UtcNow
        };
        Db.Customers.Add(customer);
        await Db.SaveChangesAsync();
        return customer;
    }

    public async Task<AmlTransaction> AddCompletedOutgoingAsync(
        Guid customerId,
        decimal amountEur,
        DateTimeOffset createdAt,
        string country = "LT")
    {
        var tx = new AmlTransaction
        {
            Id = Guid.NewGuid(),
            Source = ScreeningSource.PAYMENT,
            CustomerId = customerId,
            AccountId = Guid.NewGuid(),
            InitiatedByUserId = Guid.NewGuid(),
            Direction = TransactionDirection.OUTGOING,
            Amount = amountEur,
            Currency = "EUR",
            AmountEur = amountEur,
            CounterpartyName = "Receiver UAB",
            CounterpartyIban = "LT121000011101001000",
            CounterpartyCountry = country,
            Status = AmlTransactionStatus.COMPLETED,
            CreatedAt = createdAt
        };
        Db.Transactions.Add(tx);
        await Db.SaveChangesAsync();
        return tx;
    }

    public ScreeningRequest BuildRequest(
        Guid customerId,
        decimal amountEur = 100.00m,
        string country = "LT",
        ScreeningSource source = ScreeningSource.PAYMENT,
        Guid? referenceId = null,
        DateTimeOffset? createdAt = null,
        string currency = "EUR",
        Guid? initiatedByUserId = null,
        string? counterpartyIban = null)
    {
        var formatted = amountEur.ToString("F2", CultureInfo.InvariantCulture);
        return new ScreeningRequest(
            ReferenceId: referenceId ?? Guid.NewGuid(),
            Source: source,
            CustomerId: customerId,
            AccountId: source == ScreeningSource.CARD ? null : Guid.NewGuid(),
            InitiatedByUserId: initiatedByUserId ?? Guid.NewGuid(),
            Direction: "OUTGOING",
            Amount: formatted,
            Currency: currency,
            AmountEur: formatted,
            CounterpartyName: "Beneficiary",
            CounterpartyIban: source == ScreeningSource.CARD ? null : (counterpartyIban ?? "LT121000011101001000"),
            CounterpartyCountry: country,
            CreatedAt: createdAt ?? Clock.UtcNow);
    }

    public void Dispose() => Db.Dispose();
}
