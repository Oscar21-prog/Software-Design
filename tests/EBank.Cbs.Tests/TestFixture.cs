using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Internal;
using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;
using EBank.Cbs.Infrastructure;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;
using Microsoft.EntityFrameworkCore;

namespace EBank.Cbs.Tests;

public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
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

public sealed class FakeCrm : ICrmInternalApi
{
    public Func<AuthenticateUserRequest, AuthenticateUserResponse> Authenticate { get; set; } =
        _ => throw new EBankException("INVALID_CREDENTIALS", "wrong", 401);

    public Task<AuthenticateUserResponse> AuthenticateUserAsync(AuthenticateUserRequest request, CancellationToken ct = default) =>
        Task.FromResult(Authenticate(request));

    public Task<CustomerSummaryResponse?> GetCustomerByIdAsync(Guid customerId, CancellationToken ct = default) =>
        Task.FromResult<CustomerSummaryResponse?>(new CustomerSummaryResponse(
            customerId, CustomerType.INDIVIDUAL, CustomerStatus.ACTIVE, KycStatus.APPROVED, Guid.NewGuid(), "Jonas Jonaitis"));

    public Task<IReadOnlyList<CompanyRepresentativeResponse>> GetCompanyRepresentativesAsync(Guid companyCustomerId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CompanyRepresentativeResponse>>([]);
}

public sealed class FakeAml : IAmlInternalApi
{
    public Func<ScreeningRequest, Task<ScreeningResponse>> Screen { get; set; } =
        _ => Task.FromResult(new ScreeningResponse(ScreeningDecision.ALLOW, null, 0));
    public List<ScreeningRequest> Requests { get; } = [];

    public Task<ScreeningResponse> ScreenAsync(ScreeningRequest request, CancellationToken ct = default)
    {
        Requests.Add(request);
        return Screen(request);
    }
}

/// <summary>Builds the CBS services on the real EF repository with an in-memory database.</summary>
public sealed class TestFixture
{
    public FakeClock Clock { get; } = new();
    public FakeEventBus Bus { get; } = new();
    public FakeCrm Crm { get; } = new();
    public FakeAml Aml { get; } = new();
    public CbsDbContext Db { get; }
    public EfCbsRepository Repository { get; }
    public ScaService Sca { get; }
    public TokenService Tokens { get; }
    public AuthService Auth { get; }
    public BalanceService Balances { get; }
    public AccountService Accounts { get; }
    public CbsInternalApi Internal { get; }
    public PaymentService Payments { get; }

    public TestFixture()
    {
        Db = new CbsDbContext(new DbContextOptionsBuilder<CbsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        Repository = new EfCbsRepository(Db, Clock);
        Sca = new ScaService(Repository, Bus, Clock);
        Tokens = new TokenService(new CbsJwtOptions("EBank", "EBankClients", "TEST_SECRET_KEY_WITH_AT_LEAST_32_CHARACTERS!"), Clock);
        Auth = new AuthService(Repository, Crm, Sca, Tokens, Bus, Clock);
        Balances = new BalanceService(Repository, Clock);
        Accounts = new AccountService(Repository, Balances, Bus, Clock);
        Internal = new CbsInternalApi(Repository, Balances, Sca, Bus, Clock);
        Payments = new PaymentService(Repository, Balances, Sca, Aml, Crm, Bus, Clock);
    }

    public async Task<CustomerReplica> AddCustomerAsync(string status = "ACTIVE", string kyc = "APPROVED")
    {
        var replica = new CustomerReplica
        {
            CustomerId = Guid.NewGuid(), UserId = Guid.NewGuid(), Status = status, KycStatus = kyc, UpdatedAt = Clock.UtcNow
        };
        Repository.Add(replica);
        await Repository.SaveChangesAsync();
        return replica;
    }

    public async Task<Account> AddAccountAsync(CustomerReplica customer, decimal balance, AccountStatus status = AccountStatus.OPEN)
    {
        var account = new Account
        {
            Id = Guid.NewGuid(),
            CustomerId = customer.CustomerId,
            Iban = Iban.Generate(() => Random.Shared.Next(10)),
            Currency = "EUR",
            Balance = balance,
            Type = AccountType.CURRENT,
            Status = status,
            OpenedAt = Clock.UtcNow
        };
        Repository.Add(account, new AccountSettings { AccountId = account.Id });
        await Repository.SaveChangesAsync();
        return account;
    }

    /// <summary>Last OTP code published for a user (what Notification would send by SMS).</summary>
    public string LastCode(Guid userId) => Bus.OfType<OtpRequestedEvent>().Last(e => e.UserId == userId).Code;

    /// <summary>Gets a scaToken for an operation, as the app does before a payment above EUR 500.</summary>
    public async Task<string> ScaTokenAsync(Guid userId, OtpPurpose purpose, Guid referenceId)
    {
        var challengeId = await Sca.CreateOperationChallengeAsync(userId, purpose, referenceId);
        return await Sca.VerifyOperationChallengeAsync(userId, challengeId, LastCode(userId));
    }
}
