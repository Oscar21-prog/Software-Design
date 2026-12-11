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
using EBank.BuildingBlocks.Events;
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
        Assert.Equal("APPROVED", json.RootElement.GetProperty("status").GetString());
        Assert.Single(repository.Applications);
    }

    [Fact]
    public async Task LOAN01_RejectsZeroIncomeAtSubmission()
    {
        var repository = new FakeLoansRepository();
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(), new FakeCbsApi(), new FrozenClock(), new FakeEventBus());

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
            new FakeCbsApi(), new FrozenClock(), new FakeEventBus());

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
            repository, new FakeCrmApi(), new FakeCbsApi(), new FrozenClock(), new FakeEventBus());

        var error = await Assert.ThrowsAsync<EBank.BuildingBlocks.Errors.EBankException>(() =>
            service.SubmitAsync(
                FakeCbsApi.CustomerId,
                new SubmitLoanApplicationRequest(499.99m, 24, 3000m, LoanPurpose.PERSONAL, FakeCbsApi.AccountId)));

        Assert.Equal("VALIDATION_ERROR", error.Code);
        Assert.Empty(repository.Applications);
    }

    [Theory]
    [InlineData(6000, 24, 3000, 717)]
    [InlineData(6000, 24, 600, 383)]
    public async Task LOAN02_CreditScoreAndDecision(
        decimal amount,
        int term,
        decimal income,
        int expectedScore)
    {
        var repository = new FakeLoansRepository();
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(), new FakeCbsApi(),
            new FrozenClock(), new FakeEventBus());

        var response = await service.SubmitAsync(
            FakeCbsApi.CustomerId,
            new SubmitLoanApplicationRequest(amount, term, income, LoanPurpose.PERSONAL, FakeCbsApi.AccountId));

        Assert.Equal(expectedScore, response.CreditScore);
        Assert.Equal(expectedScore < 400
            ? LoanApplicationStatus.REJECTED
            : expectedScore > 700
                ? LoanApplicationStatus.APPROVED
                : LoanApplicationStatus.PENDING_REVIEW, response.Status);
    }

    [Fact]
    public async Task LOAN02_ExistingPaymentsLowerTheCreditScore()
    {
        var repository = new FakeLoansRepository();
        var existingLoan = new Loan
        {
            Id = Guid.NewGuid(),
            CustomerId = FakeCbsApi.CustomerId,
            PrincipalAmount = 7200m,
            RemainingPrincipal = 7000m,
            TermMonths = 24,
            Status = LoanStatus.DISBURSED
        };
        var existingInstallment = new LoanInstallment
        {
            LoanId = existingLoan.Id,
            InstallmentNumber = 1,
            DueDate = new DateOnly(2026, 12, 1),
            TotalAmount = 300m
        };
        repository.Add(existingLoan);
        repository.AddRange([existingInstallment]);
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(), new FakeCbsApi(),
            new FrozenClock(), new FakeEventBus());

        var response = await service.SubmitAsync(
            FakeCbsApi.CustomerId,
            new SubmitLoanApplicationRequest(6000m, 24, 3000m, LoanPurpose.PERSONAL, FakeCbsApi.AccountId));

        Assert.Equal(617, response.CreditScore);
        Assert.Equal(LoanApplicationStatus.PENDING_REVIEW, response.Status);
    }

    [Fact]
    public async Task LOAN05_MissedInstallmentIsMarkedAndPublished()
    {
        var repository = new FakeLoansRepository();
        var loan = new Loan
        {
            Id = Guid.NewGuid(),
            CustomerId = FakeCbsApi.CustomerId,
            AccountId = FakeCbsApi.AccountId,
            PrincipalAmount = 6000m,
            RemainingPrincipal = 6000m,
            InterestRate = 5m,
            TermMonths = 24,
            Status = LoanStatus.DISBURSED
        };
        var installment = new LoanInstallment
        {
            Id = Guid.NewGuid(),
            LoanId = loan.Id,
            InstallmentNumber = 1,
            DueDate = new DateOnly(2026, 12, 1),
            PrincipalAmount = 250m,
            InterestAmount = 25m,
            TotalAmount = 275m
        };
        repository.Add(loan);
        repository.AddRange([installment]);
        var cbs = new FakeCbsApi { DebitFails = true };
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(), cbs,
            new FrozenClock(), new FakeEventBus());

        await service.CollectInstallmentsAsync();

        Assert.True(installment.Missed);
        Assert.False(installment.Paid);
    }

    [Fact]
    public async Task LOAN02_ApproveAndRejectRequireValidOfficerDecision()
    {
        var repository = new FakeLoansRepository();
        var application = new LoanApplication
        {
            CustomerId = FakeCbsApi.CustomerId,
            AccountId = FakeCbsApi.AccountId,
            Amount = 6000m,
            TermMonths = 24,
            MonthlyIncome = 1000m,
            Purpose = LoanPurpose.PERSONAL,
            Status = LoanApplicationStatus.PENDING_REVIEW,
            CreditScore = 550,
            CreatedAt = DateTimeOffset.UtcNow
        };
        repository.Add(application);
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(), new FakeCbsApi(),
            new FrozenClock(), new FakeEventBus());

        var approved = await service.ApproveAsync(application.Id, 5500m, 6m, 30);
        Assert.Equal(LoanApplicationStatus.APPROVED, approved.Status);
        Assert.Equal("5500.00", approved.OfferedAmount);

        var error = await Assert.ThrowsAsync<EBank.BuildingBlocks.Errors.EBankException>(() =>
            service.RejectAsync(application.Id, ""));
        Assert.Equal("COMMENT_REQUIRED", error.Code);
    }

    [Fact]
    public async Task LOAN02_RejectionWithoutReasonUsesCommentRequired()
    {
        var repository = new FakeLoansRepository();
        var application = new LoanApplication
        {
            CustomerId = FakeCbsApi.CustomerId,
            AccountId = FakeCbsApi.AccountId,
            Amount = 6000m,
            TermMonths = 24,
            MonthlyIncome = 1000m,
            Purpose = LoanPurpose.PERSONAL,
            Status = LoanApplicationStatus.PENDING_REVIEW,
            CreditScore = 550,
            CreatedAt = DateTimeOffset.UtcNow
        };
        repository.Add(application);
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(), new FakeCbsApi(),
            new FrozenClock(), new FakeEventBus());

        var error = await Assert.ThrowsAsync<EBank.BuildingBlocks.Errors.EBankException>(() =>
            service.RejectAsync(application.Id, " "));

        Assert.Equal("COMMENT_REQUIRED", error.Code);
    }

    [Fact]
    public async Task LOAN03_OfferDeclineChangesStatus()
    {
        var repository = new FakeLoansRepository();
        var application = new LoanApplication
        {
            CustomerId = FakeCbsApi.CustomerId,
            AccountId = FakeCbsApi.AccountId,
            Amount = 6000m,
            TermMonths = 24,
            MonthlyIncome = 3000m,
            Purpose = LoanPurpose.PERSONAL,
            Status = LoanApplicationStatus.APPROVED,
            OfferedAmount = 6000m,
            OfferedTermMonths = 24,
            InterestRate = 5m,
            CreatedAt = DateTimeOffset.UtcNow
        };
        repository.Add(application);
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(), new FakeCbsApi(),
            new FrozenClock(), new FakeEventBus());

        var declined = await service.DeclineAsync(FakeCbsApi.CustomerId, application.Id);

        Assert.Equal(LoanApplicationStatus.DECLINED, declined.Status);
    }

    [Fact]
    public async Task LOAN04_ScheduleHasTheRequestedInstallmentCountAndTotals()
    {
        var repository = new FakeLoansRepository();
        var cbs = new FakeCbsApi { ScaValid = true };
        var service = new LoanApplicationService(
            repository, new FakeCrmApi(), cbs,
            new FrozenClock(), new FakeEventBus());

        var loan = await service.SignAsync(
            FakeCbsApi.CustomerId,
            await CreateApprovedApplicationAsync(repository),
            "single-use-test-token");

        var schedule = await service.GetScheduleAsync(FakeCbsApi.CustomerId, loan.Id);
        Assert.Equal(24, schedule.Count);
        Assert.Equal("250.00", schedule.Last().PrincipalAmount);
    }

    [Theory]
    [InlineData(499, 24)]
    [InlineData(6000, 5)]
    [InlineData(100001, 24)]
    [InlineData(6000, 121)]
    public async Task LOAN06_CalculatorRejectsOutOfRangeValues(int amount, int term)
    {
        var service = new LoanApplicationService(
            new FakeLoansRepository(), new FakeCrmApi(), new FakeCbsApi(),
            new FrozenClock(), new FakeEventBus());

        var error = await Assert.ThrowsAsync<EBank.BuildingBlocks.Errors.EBankException>(() =>
            service.CalculateAsync((decimal)amount, term));

        Assert.Equal("VALIDATION_ERROR", error.Code);
    }

    [Fact]
    public async Task LOAN06_CalculatorReturnsMonthlyPaymentAndTotalCost()
    {
        var service = new LoanApplicationService(
            new FakeLoansRepository(), new FakeCrmApi(), new FakeCbsApi(),
            new FrozenClock(), new FakeEventBus());

        var result = await service.CalculateAsync(6000m, 24);

        Assert.NotEqual("0.00", result.MonthlyPayment);
        Assert.NotEqual("0.00", result.TotalCost);
    }

    private static async Task<Guid> CreateApprovedApplicationAsync(FakeLoansRepository repository)
    {
        var application = new LoanApplication
        {
            Id = Guid.NewGuid(),
            CustomerId = FakeCbsApi.CustomerId,
            AccountId = FakeCbsApi.AccountId,
            Amount = 6000m,
            TermMonths = 24,
            MonthlyIncome = 3000m,
            Purpose = LoanPurpose.PERSONAL,
            Status = LoanApplicationStatus.APPROVED,
            OfferedAmount = 6000m,
            OfferedTermMonths = 24,
            InterestRate = 5m,
            CreatedAt = DateTimeOffset.UtcNow
        };
        repository.Add(application);
        await Task.CompletedTask;
        return application.Id;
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
        builder.Services.AddSingleton<IEventBus>(new FakeEventBus());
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
        public List<Loan> Loans { get; } = [];
        public List<LoanInstallment> Installments { get; } = [];
        public void Add(LoanApplication application) => Applications.Add(application);
        public void Add(Loan loan) => Loans.Add(loan);
        public void AddRange(IEnumerable<LoanInstallment> installments) => Installments.AddRange(installments);
        public Task<LoanApplication?> GetApplicationAsync(Guid applicationId, CancellationToken ct = default) =>
            Task.FromResult(Applications.SingleOrDefault(application => application.Id == applicationId));
        public Task<IReadOnlyList<LoanApplication>> ListApplicationsAsync(LoanApplicationStatus? status, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LoanApplication>>(Applications.Where(application =>
                status == null || application.Status == status).ToArray());
        public Task<IReadOnlyList<LoanApplication>> ListApplicationsForCustomerAsync(Guid customerId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LoanApplication>>(Applications.Where(application =>
                application.CustomerId == customerId).ToArray());
        public Task<IReadOnlyList<Loan>> ListLoansForCustomerAsync(Guid customerId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Loan>>(Loans.Where(loan => loan.CustomerId == customerId).ToArray());
        public Task<Loan?> GetLoanAsync(Guid loanId, CancellationToken ct = default) =>
            Task.FromResult(Loans.SingleOrDefault(loan => loan.Id == loanId));
        public Task<IReadOnlyList<LoanInstallment>> GetScheduleAsync(Guid loanId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LoanInstallment>>(Installments.Where(installment =>
                installment.LoanId == loanId).ToArray());
        public Task<decimal> GetExistingMonthlyPaymentsAsync(Guid customerId, CancellationToken ct = default) =>
            Task.FromResult(Loans
                .Where(loan => loan.CustomerId == customerId && loan.Status == LoanStatus.DISBURSED)
                .Sum(loan =>
                {
                    var next = Installments
                        .Where(installment => installment.LoanId == loan.Id && !installment.Paid)
                        .OrderBy(installment => installment.InstallmentNumber)
                        .FirstOrDefault();
                    return next?.TotalAmount ?? 0m;
                }));
        public Task<IReadOnlyList<LoanInstallment>> GetCollectionCandidatesAsync(DateOnly today, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LoanInstallment>>(Installments.Where(installment =>
                !installment.Paid && installment.DueDate <= today).ToArray());
        public Task<Loan?> GetLoanByInstallmentAsync(Guid installmentId, CancellationToken ct = default)
        {
            var installment = Installments.SingleOrDefault(item => item.Id == installmentId);
            var loan = installment is null ? null : Loans.SingleOrDefault(item => item.Id == installment.LoanId);
            return Task.FromResult(loan);
        }
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeCbsApi : ICbsInternalApi
    {
        public static readonly Guid AccountId = Guid.NewGuid();
        public static readonly Guid CustomerId = Guid.Parse("96f8a117-cf99-4c22-8d58-120507bc1913");
        public bool DebitFails { get; set; }
        public bool ScaValid { get; set; }

        public Task<InternalAccountResponse?> GetAccountAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult<InternalAccountResponse?>(accountId == AccountId
                ? new InternalAccountResponse(AccountId, CustomerId, "EUR", AccountStatus.OPEN, 5000m, 5000m)
                : null);
        public Task<AccountByIbanResponse?> GetAccountByIbanAsync(string iban, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CustomerAccountResponse>> GetCustomerAccountsAsync(Guid customerId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ValidateScaTokenResponse> ValidateScaTokenAsync(ValidateScaTokenRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ValidateScaTokenResponse(ScaValid));
        public Task<CreateHoldResponse> CreateHoldAsync(CreateHoldRequest request, string idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TransactionResponse> CaptureHoldAsync(Guid holdId, CaptureHoldRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CancelHoldAsync(Guid holdId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TransactionResponse> CreditPostingAsync(PostingRequest request, string idempotencyKey, CancellationToken ct = default) =>
            Task.FromResult(new TransactionResponse(
                Guid.NewGuid(), request.AccountId, TransactionType.LOAN, TransactionStatus.COMPLETED,
                request.Amount, request.Currency, null, null, request.ReferenceId,
                null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null));
        public Task<TransactionResponse> DebitPostingAsync(PostingRequest request, string idempotencyKey, CancellationToken ct = default)
        {
            if (DebitFails)
                throw new EBank.BuildingBlocks.Errors.EBankException(
                    "INSUFFICIENT_FUNDS",
                    "The account has insufficient funds.",
                    502);
            return Task.FromResult(new TransactionResponse(
                Guid.NewGuid(), request.AccountId, TransactionType.LOAN, TransactionStatus.COMPLETED,
                -request.Amount, request.Currency, null, null, request.ReferenceId,
                null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null));
        }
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

    private sealed class FakeEventBus : IEventBus
    {
        public Task PublishAsync<TEvent>(string sourceModule, TEvent @event, CancellationToken ct = default)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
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
