using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using EBank.BuildingBlocks.Time;
using EBank.Cards.Api;
using EBank.Cards.Application;
using EBank.Cards.Contracts.Enums;
using EBank.Cards.Domain;
using EBank.Accounting.Contracts.External;
using EBank.BuildingBlocks.Events;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Internal;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EBank.Cards.Tests;

public sealed class CardApiTests
{
    [Fact]
    public async Task ACC01_AccountingAdapter_ProvidesOnlyCompletedEurCreditPurchases()
    {
        var repository = new FakeCardsRepository();
        var completedAt = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
        var creditCardId = Guid.NewGuid();
        var debitCardId = Guid.NewGuid();
        repository.Cards.Add(new Card { Id = creditCardId, Type = CardType.CREDIT });
        repository.Cards.Add(new Card { Id = debitCardId, Type = CardType.DEBIT });
        repository.Add(new CardAuthorization
        {
            Id = Guid.NewGuid(),
            CardId = creditCardId,
            CustomerId = Guid.NewGuid(),
            Amount = 45m,
            FinalAmount = 42.50m,
            Currency = "EUR",
            MerchantName = "Local Shop",
            Status = AuthorizationStatus.COMPLETED,
            CreatedAt = completedAt.AddMinutes(-2),
            CompletedAt = completedAt
        });
        repository.Add(new CardAuthorization
        {
            Id = Guid.NewGuid(),
            CardId = debitCardId,
            CustomerId = Guid.NewGuid(),
            Amount = 20m,
            Currency = "EUR",
            MerchantName = "Debit Shop",
            Status = AuthorizationStatus.COMPLETED,
            CreatedAt = completedAt.AddMinutes(-1),
            CompletedAt = completedAt
        });

        var adapter = new CardsCreditPurchasesAccountingAdapter(repository);
        var purchases = await adapter.GetCompletedCreditPurchasesAsync(
            completedAt.AddHours(-1),
            completedAt.AddHours(1));

        var purchase = Assert.Single(purchases);
        Assert.Equal(42.50m, purchase.AmountEur);
        Assert.Equal("Local Shop", purchase.MerchantName);
        Assert.Equal(creditCardId, purchase.CardId);
        Assert.Equal(completedAt, purchase.CompletedAt);
    }

    [Fact]
    public async Task CARD01_OrderListViewAndActivateDebitCard()
    {
        var repository = new FakeCardsRepository();
        var cbs = new FakeCbsApi();
        using var app = await StartServerAsync(repository, cbs);
        using var client = app.GetTestClient();

        var orderRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/cards/orders")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { type = "DEBIT", accountId = FakeCbsApi.AccountId }),
                Encoding.UTF8,
                "application/json")
        };
        orderRequest.Headers.Add("Idempotency-Key", "order-card-1");
        var orderResponse = await client.SendAsync(orderRequest);
        Assert.Equal(HttpStatusCode.Created, orderResponse.StatusCode);

        using var orderJson = JsonDocument.Parse(await orderResponse.Content.ReadAsStringAsync());
        var cardId = orderJson.RootElement.GetProperty("cardId").GetGuid();
        Assert.Equal("ISSUED", orderJson.RootElement.GetProperty("status").GetString());

        var repeatOrder = new HttpRequestMessage(HttpMethod.Post, "/api/v1/cards/orders")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { type = "DEBIT", accountId = FakeCbsApi.AccountId }),
                Encoding.UTF8,
                "application/json")
        };
        repeatOrder.Headers.Add("Idempotency-Key", "order-card-1");
        using var repeatResponse = await client.SendAsync(repeatOrder);
        using var repeatJson = JsonDocument.Parse(await repeatResponse.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, repeatResponse.StatusCode);
        Assert.Equal(cardId, repeatJson.RootElement.GetProperty("cardId").GetGuid());

        var listResponse = await client.GetAsync("/api/v1/cards");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        using var listJson = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
        Assert.Equal(cardId, listJson.RootElement[0].GetProperty("id").GetGuid());
        Assert.Equal("INACTIVE", listJson.RootElement[0].GetProperty("status").GetString());
        Assert.Equal("2029-12-31", listJson.RootElement[0].GetProperty("expiresAt").GetString());
        Assert.DoesNotContain("pan", listJson.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var detailsResponse = await client.GetAsync($"/api/v1/cards/{cardId}");
        Assert.Equal(HttpStatusCode.OK, detailsResponse.StatusCode);
        using var detailsJson = JsonDocument.Parse(await detailsResponse.Content.ReadAsStringAsync());
        Assert.Equal("500.00", detailsJson.RootElement.GetProperty("perTransactionAmount").GetString());
        Assert.Equal("1500.00", detailsJson.RootElement.GetProperty("dailyAmount").GetString());
        Assert.DoesNotContain("pan", detailsJson.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var activationRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/cards/{cardId}/activate");
        activationRequest.Headers.Add("X-SCA-Token", "single-use-test-token");
        var activationResponse = await client.SendAsync(activationRequest);

        Assert.Equal(HttpStatusCode.OK, activationResponse.StatusCode);
        using var activationJson = JsonDocument.Parse(await activationResponse.Content.ReadAsStringAsync());
        Assert.Equal("ACTIVE", activationJson.RootElement.GetProperty("status").GetString());
        Assert.Equal(OtpPurpose.CARD_ACTIVATION, cbs.ValidatedPurpose);
        Assert.Equal(cardId, cbs.ValidatedReferenceId);
        Assert.Single(repository.Cards);
    }

    [Fact]
    public void CD_BR_02_GeneratedPanIsLuhnValidAndOnlyEncryptedAndHashed()
    {
        var key = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();
        var generator = new CardPanGenerator(Convert.ToBase64String(key));
        var generated = generator.Generate();
        var packed = Convert.FromBase64String(generated.EncryptedPan);
        var nonce = packed[..12];
        var tag = packed[12..28];
        var cipherText = packed[28..];
        var clearText = new byte[16];
        using (var aes = new System.Security.Cryptography.AesGcm(key, tag.Length))
            aes.Decrypt(nonce, cipherText, tag, clearText);
        var pan = Encoding.ASCII.GetString(clearText);

        Assert.Equal(4, generated.Last4.Length);
        Assert.Equal(64, generated.PanHash.Length);
        Assert.Equal(60, generated.EncryptedPan.Length);
        Assert.StartsWith("400000", pan);
        Assert.Equal(generated.Last4, pan[^4..]);
        Assert.Equal(0, pan.Select((value, index) =>
        {
            var digit = value - '0';
            if ((pan.Length - index) % 2 == 0)
            {
                digit *= 2;
                if (digit > 9) digit -= 9;
            }
            return digit;
        }).Sum() % 10);
        Assert.Equal(44, packed.Length);
        Assert.DoesNotContain(pan, generated.EncryptedPan);
    }

    [Fact]
    public async Task CD_BR_04_LimitsRejectAboveMaximumAndInconsistentValues()
    {
        var repository = new FakeCardsRepository();
        var cbs = new FakeCbsApi();
        var panGenerator = new CardPanGenerator(Convert.ToBase64String(new byte[32]));
        var service = new CardService(
            repository,
            new FakeCrmApi(),
            cbs,
            panGenerator,
            new FrozenClock(),
            new FakeEventBus());

        var order = await service.OrderDebitCardAsync(
            FakeCbsApi.CustomerId,
            "limit-test",
            FakeCbsApi.AccountId);
        var error = await Assert.ThrowsAsync<EBank.BuildingBlocks.Errors.EBankException>(() =>
            service.UpdateLimitsAsync(
                FakeCbsApi.CustomerId,
                order.CardId!.Value,
                5001m,
                10_000m));

        Assert.Equal("VALIDATION_ERROR", error.Code);
    }

    [Fact]
    public async Task CARD03_BlockAndUnblockCard()
    {
        var repository = new FakeCardsRepository();
        var cbs = new FakeCbsApi();
        var service = new CardService(
            repository,
            new FakeCrmApi(),
            cbs,
            new CardPanGenerator(Convert.ToBase64String(new byte[32])),
            new FrozenClock(),
            new FakeEventBus());
        var order = await service.OrderDebitCardAsync(
            FakeCbsApi.CustomerId,
            "block-test",
            FakeCbsApi.AccountId);
        await service.ActivateAsync(
            FakeCbsApi.CustomerId,
            order.CardId!.Value,
            "single-use-test-token");

        var blocked = await service.BlockAsync(FakeCbsApi.CustomerId, order.CardId.Value);
        Assert.Equal(CardStatus.TEMP_BLOCKED, blocked.Status);

        var active = await service.UnblockAsync(FakeCbsApi.CustomerId, order.CardId.Value);
        Assert.Equal(CardStatus.ACTIVE, active.Status);
    }

    [Fact]
    public async Task CARD03_RepeatedBlockDoesNotChangeCard()
    {
        var repository = new FakeCardsRepository();
        var service = new CardService(
            repository,
            new FakeCrmApi(),
            new FakeCbsApi(),
            new CardPanGenerator(Convert.ToBase64String(new byte[32])),
            new FrozenClock(),
            new FakeEventBus());
        var order = await service.OrderDebitCardAsync(
            FakeCbsApi.CustomerId, "repeat-block-test", FakeCbsApi.AccountId);
        await service.ActivateAsync(FakeCbsApi.CustomerId, order.CardId!.Value, "single-use-test-token");

        await service.BlockAsync(FakeCbsApi.CustomerId, order.CardId.Value);
        var repeated = await service.BlockAsync(FakeCbsApi.CustomerId, order.CardId.Value);

        Assert.Equal(CardStatus.TEMP_BLOCKED, repeated.Status);
    }

    [Fact]
    public async Task CARD03_ReportedLostCardCannotBeUnblocked()
    {
        var repository = new FakeCardsRepository();
        var service = new CardService(
            repository,
            new FakeCrmApi(),
            new FakeCbsApi(),
            new CardPanGenerator(Convert.ToBase64String(new byte[32])),
            new FrozenClock(),
            new FakeEventBus());
        var order = await service.OrderDebitCardAsync(
            FakeCbsApi.CustomerId, "lost-card-test", FakeCbsApi.AccountId);
        await service.ActivateAsync(FakeCbsApi.CustomerId, order.CardId!.Value, "single-use-test-token");
        await service.ReportLostAsync(FakeCbsApi.CustomerId, order.CardId.Value);

        var error = await Assert.ThrowsAsync<EBank.BuildingBlocks.Errors.EBankException>(() =>
            service.UnblockAsync(FakeCbsApi.CustomerId, order.CardId.Value));

        Assert.Equal("INVALID_STATE", error.Code);
    }

    [Theory]
    [InlineData(5001, 5000)]
    [InlineData(600, 500)]
    [InlineData(-1, 100)]
    public async Task CD_BR_04_InvalidLimitsAreRejected(decimal perTransaction, decimal daily)
    {
        var repository = new FakeCardsRepository();
        var service = new CardService(
            repository,
            new FakeCrmApi(),
            new FakeCbsApi(),
            new CardPanGenerator(Convert.ToBase64String(new byte[32])),
            new FrozenClock(),
            new FakeEventBus());
        var order = await service.OrderDebitCardAsync(
            FakeCbsApi.CustomerId, $"invalid-limit-{perTransaction}", FakeCbsApi.AccountId);

        var error = await Assert.ThrowsAsync<EBank.BuildingBlocks.Errors.EBankException>(() =>
            service.UpdateLimitsAsync(
                FakeCbsApi.CustomerId,
                order.CardId!.Value,
                perTransaction,
                daily));

        Assert.Equal("VALIDATION_ERROR", error.Code);
    }

    [Fact]
    public async Task CARD01_MissingIdempotencyKeyIsRejected()
    {
        var repository = new FakeCardsRepository();
        var service = new CardService(
            repository,
            new FakeCrmApi(),
            new FakeCbsApi(),
            new CardPanGenerator(Convert.ToBase64String(new byte[32])),
            new FrozenClock(),
            new FakeEventBus());

        var error = await Assert.ThrowsAsync<EBank.BuildingBlocks.Errors.EBankException>(() =>
            service.OrderDebitCardAsync(
                FakeCbsApi.CustomerId, null, FakeCbsApi.AccountId));

        Assert.Equal("VALIDATION_ERROR", error.Code);
        Assert.Empty(repository.Cards);
    }

    private static async Task<WebApplication> StartServerAsync(FakeCardsRepository repository, FakeCbsApi cbs)
    {
        var panGenerator = new CardPanGenerator(Convert.ToBase64String(new byte[32]));
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, CustomerTestAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(CardsController).Assembly);
        builder.Services.AddSingleton<ICardsRepository>(repository);
        builder.Services.AddSingleton<ICbsInternalApi>(cbs);
        builder.Services.AddSingleton<ICrmInternalApi>(new FakeCrmApi());
        builder.Services.AddSingleton<IClock>(new FrozenClock());
        builder.Services.AddSingleton(panGenerator);
        builder.Services.AddSingleton<IEventBus>(new FakeEventBus());
        builder.Services.AddScoped<CardService>();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private sealed class FakeCardsRepository : ICardsRepository
    {
        public List<Card> Cards { get; } = [];
        public List<CardAuthorization> Authorizations { get; } = [];
        private readonly List<CardOrder> _orders = [];

        public Task<CardOrder?> GetOrderByIdempotencyKeyAsync(Guid customerId, string idempotencyKey, CancellationToken ct = default) =>
            Task.FromResult(_orders.SingleOrDefault(order =>
                order.CustomerId == customerId && order.IdempotencyKey == idempotencyKey));

        public Task<Card?> GetCardAsync(Guid customerId, Guid cardId, CancellationToken ct = default) =>
            Task.FromResult(Cards.SingleOrDefault(card => card.CustomerId == customerId && card.Id == cardId));

        public Task<Card?> GetCardByPanHashAsync(string panHash, CancellationToken ct = default) =>
            Task.FromResult(Cards.SingleOrDefault(card => card.PanHash == panHash));

        public Task<IReadOnlyList<Card>> ListCardsAsync(Guid customerId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Card>>(Cards.Where(card => card.CustomerId == customerId).ToArray());

        public void Add(Card card, CardLimit limit, CardOrder order)
        {
            card.Limit = limit;
            Cards.Add(card);
            _orders.Add(order);
        }

        public void Add(CardAuthorization authorization) => Authorizations.Add(authorization);
        public void Add(CardRepayment repayment) { }
        public void Add(CardOrder order) { }
        public Task<CardAuthorization?> GetAuthorizationByNetworkRequestIdAsync(string networkRequestId, CancellationToken ct = default) =>
            Task.FromResult<CardAuthorization?>(null);
        public Task<CardAuthorization?> GetAuthorizationAsync(Guid authorizationId, CancellationToken ct = default) =>
            Task.FromResult<CardAuthorization?>(null);
        public Task<CardRepayment?> GetRepaymentAsync(Guid cardId, Guid repaymentId, CancellationToken ct = default) =>
            Task.FromResult<CardRepayment?>(null);
        public Task<CardRepayment?> GetRepaymentByIdempotencyKeyAsync(Guid customerId, string idempotencyKey, CancellationToken ct = default) =>
            Task.FromResult<CardRepayment?>(null);
        public Task<decimal> GetDailyApprovedAndCompletedAmountAsync(Guid cardId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default) =>
            Task.FromResult(0m);
        public Task<IReadOnlyList<Card>> GetCardsWithExpiredStatusAsync(DateOnly today, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Card>>([]);
        public Task<IReadOnlyList<CardAuthorization>> GetExpiredAuthorizationsAsync(DateTimeOffset expiredAt, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CardAuthorization>>([]);
        public Task<IReadOnlyList<CardAuthorization>> GetCompletedCreditPurchasesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CardAuthorization>>(Authorizations
                .Where(item => item.Status == AuthorizationStatus.COMPLETED
                    && item.Currency == "EUR"
                    && item.CompletedAt >= from
                    && item.CompletedAt < to
                    && Cards.Any(card => card.Id == item.CardId && card.Type == CardType.CREDIT))
                .ToArray());

        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeCbsApi : ICbsInternalApi
    {
        public static readonly Guid AccountId = Guid.NewGuid();
        public static readonly Guid CustomerId = Guid.Parse("96f8a117-cf99-4c22-8d58-120507bc1913");
        public OtpPurpose? ValidatedPurpose { get; private set; }
        public Guid? ValidatedReferenceId { get; private set; }

        public Task<InternalAccountResponse?> GetAccountAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult<InternalAccountResponse?>(accountId == AccountId
                ? new InternalAccountResponse(AccountId, CustomerId, "EUR", AccountStatus.OPEN, 5000m, 5000m)
                : null);
        public Task<ValidateScaTokenResponse> ValidateScaTokenAsync(ValidateScaTokenRequest request, CancellationToken ct = default)
        {
            ValidatedPurpose = request.Purpose;
            ValidatedReferenceId = request.ReferenceId;
            return Task.FromResult(new ValidateScaTokenResponse(request.ScaToken == "single-use-test-token"));
        }
        public Task<AccountByIbanResponse?> GetAccountByIbanAsync(string iban, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CustomerAccountResponse>> GetCustomerAccountsAsync(Guid customerId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CreateHoldResponse> CreateHoldAsync(CreateHoldRequest request, string idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TransactionResponse> CaptureHoldAsync(Guid holdId, CaptureHoldRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CancelHoldAsync(Guid holdId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TransactionResponse> CreditPostingAsync(PostingRequest request, string idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TransactionResponse> DebitPostingAsync(PostingRequest request, string idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<TransactionResponse>> GetTransactionsAsync(TransactionQuery query, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeCrmApi : ICrmInternalApi
    {
        public Task<CustomerSummaryResponse?> GetCustomerByIdAsync(Guid customerId, CancellationToken ct = default) =>
            Task.FromResult<CustomerSummaryResponse?>(new CustomerSummaryResponse(
                customerId, CustomerType.INDIVIDUAL, CustomerStatus.ACTIVE, KycStatus.APPROVED,
                Guid.NewGuid(), "Test customer"));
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
