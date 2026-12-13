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

/// <summary>Payment gateway test double: confirms by default; Result can force an error or a timeout.</summary>
public sealed class FakeGateway : IPaymentGateway
{
    public Func<GatewayMessage, Task<GatewayResult>> Result { get; set; } = _ => Task.FromResult(GatewayResult.CONFIRMED);
    public List<GatewayMessage> Sent { get; } = [];

    public Task<GatewayResult> SendAsync(GatewayMessage message, CancellationToken ct = default)
    {
        Sent.Add(message);
        return Result(message);
    }
}

/// <summary>Builds the CBS services on the real EF repository with an in-memory database.</summary>
public sealed class TestFixture
{
    public FakeClock Clock { get; } = new();
    public FakeEventBus Bus { get; } = new();
    public FakeCrm Crm { get; } = new();
    public FakeAml Aml { get; } = new();
    public FakeGateway Gateway { get; } = new();
    public CbsDbContext Db { get; }
    public EfCbsRepository Repository { get; }
    public ScaService Sca { get; }
    public TokenService Tokens { get; }
    public AuthService Auth { get; }
    public BalanceService Balances { get; }
    public AccessService Access { get; }
    public AccountService Accounts { get; }
    public PricingService Pricing { get; }
    public CbsInternalApi Internal { get; }
    public PaymentService Payments { get; }
    public MandateService Mandates { get; }
    public StatementService Statements { get; }
    public BeneficiaryService Beneficiaries { get; }
    public AdminAccountService Admin { get; }
    public IncomingPaymentService Incoming { get; }

    public TestFixture()
    {
        Db = new CbsDbContext(new DbContextOptionsBuilder<CbsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        Db.Database.EnsureCreated(); // loads the default data (EmployeeReplica)
        Repository = new EfCbsRepository(Db, Clock);
        Sca = new ScaService(Repository, Bus, Clock);
        Tokens = new TokenService(new CbsJwtOptions("EBank", "EBankClients", "TEST_SECRET_KEY_WITH_AT_LEAST_32_CHARACTERS!"), Clock);
        Auth = new AuthService(Repository, Crm, Sca, Tokens, Bus, Clock);
        Balances = new BalanceService(Repository, Clock);
        Access = new AccessService(Repository);
        Accounts = new AccountService(Repository, Balances, Access, Bus, Clock);
        Pricing = new PricingService(Repository, new MockFxRateProvider(), Clock);
        Internal = new CbsInternalApi(Repository, Balances, Pricing, Sca, Bus, Clock);
        Payments = new PaymentService(Repository, Balances, Pricing, Access, Sca, Aml, Gateway, Crm, Bus, Clock);
        Mandates = new MandateService(Repository, Access, Sca, Bus, Clock);
        Statements = new StatementService(Repository, Access);
        Beneficiaries = new BeneficiaryService(Repository, Clock);
        Admin = new AdminAccountService(Repository, Balances, Bus, Clock);
        Incoming = new IncomingPaymentService(Repository, Pricing, Bus, Clock);
    }

    public async Task<CustomerReplica> AddCustomerAsync(string status = "ACTIVE", string kyc = "APPROVED", bool legalEntity = false, Guid? userId = null)
    {
        var replica = new CustomerReplica
        {
            CustomerId = Guid.NewGuid(), UserId = userId ?? Guid.NewGuid(), Status = status, KycStatus = kyc,
            IsLegalEntity = legalEntity, UpdatedAt = Clock.UtcNow
        };
        Repository.Add(replica);
        await Repository.SaveChangesAsync();
        return replica;
    }

    public async Task<Account> AddAccountAsync(CustomerReplica customer, decimal balance, AccountStatus status = AccountStatus.OPEN, string currency = "EUR")
    {
        var account = new Account
        {
            Id = Guid.NewGuid(),
            CustomerId = customer.CustomerId,
            Iban = Iban.Generate(() => Random.Shared.Next(10)),
            Currency = currency,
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
