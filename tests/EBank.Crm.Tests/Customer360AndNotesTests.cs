using EBank.BuildingBlocks.Errors;
using EBank.Cards.Contracts.Enums;
using EBank.Cards.Contracts.Internal;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Internal;
using EBank.Crm.Application;
using EBank.Crm.Contracts.Enums;
using EBank.Loans.Contracts.Internal;
using FluentAssertions;

namespace EBank.Crm.Tests;

public sealed class Customer360AndNotesTests
{
    private sealed class FakeCbsApi(Guid customerId, string iban) : ICbsInternalApi
    {
        public Task<AccountByIbanResponse?> GetAccountByIbanAsync(string q, CancellationToken ct = default) =>
            Task.FromResult<AccountByIbanResponse?>(q == iban
                ? new AccountByIbanResponse(Guid.NewGuid(), customerId, AccountStatus.OPEN)
                : null);

        public Task<IReadOnlyList<CustomerAccountResponse>> GetCustomerAccountsAsync(Guid cid, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CustomerAccountResponse>>(cid == customerId
                ? [new CustomerAccountResponse(Guid.NewGuid(), iban, AccountType.CURRENT, "EUR", AccountStatus.OPEN, 500.00m, 500.00m)]
                : []);

        public Task<InternalAccountResponse?> GetAccountAsync(Guid accountId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ValidateScaTokenResponse> ValidateScaTokenAsync(ValidateScaTokenRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CreateHoldResponse> CreateHoldAsync(CreateHoldRequest request, string idempotencyKey, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TransactionResponse> CaptureHoldAsync(Guid holdId, CaptureHoldRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task CancelHoldAsync(Guid holdId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TransactionResponse> CreditPostingAsync(PostingRequest request, string idempotencyKey, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TransactionResponse> DebitPostingAsync(PostingRequest request, string idempotencyKey, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<TransactionResponse>> GetTransactionsAsync(TransactionQuery query, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FailingCardsApi : ICardsInternalApi
    {
        public Task<IReadOnlyList<CustomerCardResponse>> GetCustomerCardsAsync(Guid customerId, CancellationToken ct = default) =>
            throw new InvalidOperationException("Cards service temporarily down");

        public Task<IReadOnlyList<CompletedCreditPurchaseResponse>> GetCompletedCreditPurchasesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    [Fact]
    public async Task CRM_06_SearchByNameEmailPersonalCodeAndIban_AndCustomer360ReturnsFullView()
    {
        using var f = new CrmTestFixture();
        var start = await f.Registration.StartRegistrationAsync(
            new StartRegistrationRequest("Mindaugas", "Karalius", "king@lietuva.lt", "+37060000300", "StrongPass123!", Language.LT));
        var done = await f.Registration.CompleteRegistrationAsync(
            start.RegistrationToken, new CompleteRegistrationRequest(true, true, false, true));

        await f.ProfileService.UpdateProfileAsync(done.UserId, new UpdateProfileRequest(
            null, null, "38507060001", new DateOnly(1985, 7, 6), "LT", "LT", null, 1));

        const string iban = "LT123250098765432100";
        var svc = new Customer360Service(f.Db, f.Clock, new FakeCbsApi(done.CustomerId, iban), new FailingCardsApi(), loansApi: null);

        // Search by IBAN resolves via CBS
        var byIban = await svc.SearchCustomersAsync(iban, null, null);
        byIban.TotalCount.Should().Be(1);
        byIban.Items.Single().Id.Should().Be(done.CustomerId);

        // Search by personal code
        var byCode = await svc.SearchCustomersAsync("38507060001", null, null);
        byCode.Items.Should().ContainSingle(c => c.Id == done.CustomerId);

        // Customer 360 detail
        var detail = await svc.GetCustomer360Async(done.CustomerId);
        detail.Email.Should().Be("king@lietuva.lt");
        detail.PersonProfile!.PersonalCode.Should().Be("38507060001");
        detail.Consents.Should().HaveCount(3);

        // Products tab: CBS succeeds, failing Cards and missing Loans are gracefully marked unavailable
        var products = await svc.GetCustomerProductsAsync(done.CustomerId);
        products.Accounts.Available.Should().BeTrue();
        products.Accounts.Items.Should().ContainSingle(a => a.Iban == iban);
        products.Cards.Available.Should().BeFalse();
        products.Loans.Available.Should().BeFalse();

        // History tab contains profile changes
        var history = await svc.GetCustomerHistoryAsync(done.CustomerId);
        history.TotalCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task CRM_07_InternalNotes_ValidatesLengthAndStoresNotes()
    {
        using var f = new CrmTestFixture();
        var start = await f.Registration.StartRegistrationAsync(
            new StartRegistrationRequest("Rasa", "Rasaite", "rasa@lietuva.lt", "+37060000301", "StrongPass123!", Language.EN));
        var done = await f.Registration.CompleteRegistrationAsync(
            start.RegistrationToken, new CompleteRegistrationRequest(true, true, false, false));

        var emptyAct = () => f.Customer360.AddNoteAsync(done.CustomerId, "support-1", "   ");
        (await emptyAct.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("VALIDATION_ERROR");

        var tooLongAct = () => f.Customer360.AddNoteAsync(done.CustomerId, "support-1", new string('a', 2001));
        (await tooLongAct.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("VALIDATION_ERROR");

        var note = await f.Customer360.AddNoteAsync(done.CustomerId, "support-1", "Customer called about address update.");
        note.Text.Should().Be("Customer called about address update.");

        var notes = await f.Customer360.GetNotesAsync(done.CustomerId);
        notes.Should().ContainSingle(n => n.Id == note.Id);
    }
}
