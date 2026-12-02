using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Internal;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;
using EBank.Loans.Api;
using EBank.Loans.Application;
using EBank.Loans.Contracts.Enums;
using EBank.Loans.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EBank.Loans.Tests;

public sealed class LoanApplicationApiTests
{
    [Fact]
    public async Task LOAN01_SubmitLoanApplicationForActiveKycApprovedCustomer()
    {
        var repository = new FakeLoansRepository();
        using var app = await StartServerAsync(repository, new FakeCrmApi(), new FakeCbsApi());
        using var client = app.GetTestClient();
        var body = new
        {
            amount = "6000.00",
            termMonths = 24,
            income = "3000.00",
            purpose = "PERSONAL",
            accountId = FakeCbsApi.AccountId
        };

        var response = await client.PostAsync(
            "/api/v1/loans/applications",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(FakeCbsApi.CustomerId, json.RootElement.GetProperty("customerId").GetGuid());
        Assert.Equal("6000.00", json.RootElement.GetProperty("amount").GetString());
        Assert.Equal("3000.00", json.RootElement.GetProperty("income").GetString());
        Assert.Equal("PENDING_REVIEW", json.RootElement.GetProperty("status").GetString());
        Assert.Single(repository.Applications);
    }

    [Fact]
    public async Task LOAN01_RejectsZeroIncomeAtSubmission()
    {
        var repository = new FakeLoansRepository();
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(), new FakeCbsApi(), new FrozenClock());

        var response = await service.SubmitAsync(
            FakeCbsApi.CustomerId,
            new SubmitLoanApplicationRequest(6000m, 24, 0m, LoanPurpose.PERSONAL, FakeCbsApi.AccountId));

        Assert.Equal(LoanApplicationStatus.REJECTED, response.Status);
        Assert.False(string.IsNullOrWhiteSpace(response.RejectionReason));
        Assert.Single(repository.Applications);
    }

    [Fact]
    public async Task LOAN01_RequiresActiveCustomerWithApprovedKyc()
    {
        var repository = new FakeLoansRepository();
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(CustomerStatus.ACTIVE, KycStatus.IN_PROGRESS),
            new FakeCbsApi(), new FrozenClock());

        var error = await Assert.ThrowsAsync<EBank.BuildingBlocks.Errors.EBankException>(() =>
            service.SubmitAsync(
                FakeCbsApi.CustomerId,
                new SubmitLoanApplicationRequest(6000m, 24, 3000m, LoanPurpose.PERSONAL, FakeCbsApi.AccountId)));

        Assert.Equal("CUSTOMER_NOT_ELIGIBLE", error.Code);
        Assert.Empty(repository.Applications);
    }

    [Fact]
    public async Task LOAN01_RejectsAmountBelowMinimum()
    {
        var repository = new FakeLoansRepository();
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(), new FakeCbsApi(), new FrozenClock());

        var error = await Assert.ThrowsAsync<EBank.BuildingBlocks.Errors.EBankException>(() =>
            service.SubmitAsync(
                FakeCbsApi.CustomerId,
                new SubmitLoanApplicationRequest(499.99m, 24, 3000m, LoanPurpose.PERSONAL, FakeCbsApi.AccountId)));

        Assert.Equal("VALIDATION_ERROR", error.Code);
        Assert.Empty(repository.Applications);
    }

    private static async Task<WebApplication> StartServerAsync(
        FakeLoansRepository repository,
        FakeCrmApi crm,
        FakeCbsApi cbs)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, CustomerTestAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(LoanApplicationsController).Assembly);
        builder.Services.AddSingleton<ILoansRepository>(repository);
        builder.Services.AddSingleton<ICrmInternalApi>(crm);
        builder.Services.AddSingleton<ICbsInternalApi>(cbs);
        builder.Services.AddSingleton<IClock>(new FrozenClock());
        builder.Services.AddScoped<LoanApplicationService>();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private sealed class FakeLoansRepository : ILoansRepository
    {
        public List<LoanApplication> Applications { get; } = [];
        public void Add(LoanApplication application) => Applications.Add(application);
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeCbsApi : ICbsInternalApi
    {
        public static readonly Guid AccountId = Guid.NewGuid();
        public static readonly Guid CustomerId = Guid.Parse("96f8a117-cf99-4c22-8d58-120507bc1913");

        public Task<InternalAccountResponse?> GetAccountAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult<InternalAccountResponse?>(accountId == AccountId
                ? new InternalAccountResponse(AccountId, CustomerId, "EUR", AccountStatus.OPEN, 5000m, 5000m)
                : null);
        public Task<AccountByIbanResponse?> GetAccountByIbanAsync(string iban, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CustomerAccountResponse>> GetCustomerAccountsAsync(Guid customerId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ValidateScaTokenResponse> ValidateScaTokenAsync(ValidateScaTokenRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CreateHoldResponse> CreateHoldAsync(CreateHoldRequest request, string idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TransactionResponse> CaptureHoldAsync(Guid holdId, CaptureHoldRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CancelHoldAsync(Guid holdId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TransactionResponse> CreditPostingAsync(PostingRequest request, string idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TransactionResponse> DebitPostingAsync(PostingRequest request, string idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<TransactionResponse>> GetTransactionsAsync(TransactionQuery query, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeCrmApi(CustomerStatus status = CustomerStatus.ACTIVE, KycStatus kycStatus = KycStatus.APPROVED)
        : ICrmInternalApi
    {
        public Task<CustomerSummaryResponse?> GetCustomerByIdAsync(Guid customerId, CancellationToken ct = default) =>
            Task.FromResult<CustomerSummaryResponse?>(new CustomerSummaryResponse(
                customerId, CustomerType.INDIVIDUAL, status, kycStatus, Guid.NewGuid(), "Test customer"));
        public Task<AuthenticateUserResponse> AuthenticateUserAsync(AuthenticateUserRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CompanyRepresentativeResponse>> GetCompanyRepresentativesAsync(Guid companyCustomerId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FrozenClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class CustomerTestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
                [new Claim("customer_id", FakeCbsApi.CustomerId.ToString())],
                Scheme.Name);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
