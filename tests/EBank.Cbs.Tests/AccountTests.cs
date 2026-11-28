using EBank.BuildingBlocks.Errors;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;
using FluentAssertions;

namespace EBank.Cbs.Tests;

public sealed class AccountTests
{
    [Fact]
    public async Task CBS01_Open_CreatesOpenAccountWithIbanDefaultLimitAndPublishesAccountOpened()
    {
        var f = new TestFixture();
        var customer = await f.AddCustomerAsync();

        var view = await f.Accounts.OpenAsync(customer.CustomerId, AccountType.CURRENT, "eur");

        view.Account.Status.Should().Be(AccountStatus.OPEN);
        view.Account.Currency.Should().Be("EUR");
        view.Account.Balance.Should().Be(0m);
        Iban.IsValid(view.Account.Iban).Should().BeTrue();
        (await f.Repository.GetSettingsAsync(view.Account.Id))!.DailyLimit.Should().Be(10_000m);

        var evt = f.Bus.OfType<AccountOpenedEvent>().Single();
        evt.UserId.Should().Be(customer.UserId);
        evt.Iban.Should().Be(view.Account.Iban);
    }

    [Fact]
    public async Task CBS01_F1_1D_RestrictedCustomer_IsRejected()
    {
        var f = new TestFixture();
        var customer = await f.AddCustomerAsync(status: "RESTRICTED");

        var ex = (await f.Invoking(x => x.Accounts.OpenAsync(customer.CustomerId, AccountType.CURRENT, "EUR"))
            .Should().ThrowAsync<EBankException>()).Which;
        ex.Code.Should().Be("CUSTOMER_RESTRICTED");
        ex.Message.Should().Be("Your profile is restricted. Contact support.");
    }

    [Fact]
    public async Task CBS01_F6_CustomerWithoutReplica_GetsCustomerNotActive()
    {
        var f = new TestFixture();
        await f.Invoking(x => x.Accounts.OpenAsync(Guid.NewGuid(), AccountType.CURRENT, "EUR"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "CUSTOMER_NOT_ACTIVE");
    }

    [Fact]
    public async Task CBS01_KycNotApproved_IsRejected()
    {
        var f = new TestFixture();
        var customer = await f.AddCustomerAsync(kyc: "IN_PROGRESS");
        await f.Invoking(x => x.Accounts.OpenAsync(customer.CustomerId, AccountType.SAVINGS, "EUR"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "CUSTOMER_NOT_ACTIVE");
    }

    [Fact]
    public async Task CBS01_UnsupportedCurrency_IsRejected()
    {
        var f = new TestFixture();
        var customer = await f.AddCustomerAsync();
        await f.Invoking(x => x.Accounts.OpenAsync(customer.CustomerId, AccountType.CURRENT, "PLN"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
    }

    [Fact]
    public async Task CBS01_AnotherCustomersAccount_IsNotFound()
    {
        var f = new TestFixture();
        var owner = await f.AddCustomerAsync();
        var other = await f.AddCustomerAsync();
        var account = await f.AddAccountAsync(owner, 100m);

        await f.Invoking(x => x.Accounts.GetAsync(other.CustomerId, account.Id))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "ACCOUNT_NOT_FOUND");
    }
}
