using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Internal;
using FluentAssertions;
using Xunit;

namespace EBank.Cbs.Tests;

/// <summary>ACC-01 data source: completed CBS transactions handed to the Accounting end-of-day batch (§10.4.2).</summary>
public class AccountingSourceTests
{
    [Fact]
    public async Task ACC01_CompletedTransactions_AreSentInEurWithDirection()
    {
        var f = new TestFixture();
        var customer = await f.AddCustomerAsync();
        var eur = await f.AddAccountAsync(customer, 1_000m);
        var usd = await f.AddAccountAsync(customer, 0m, currency: "USD");
        var loanId = Guid.NewGuid();
        await f.Internal.CreditPostingAsync(new PostingRequest(usd.Id, 108m, "USD", TransactionType.LOAN, loanId), loanId.ToString());
        await f.Internal.DebitPostingAsync(new PostingRequest(eur.Id, 40m, "EUR", TransactionType.LOAN, loanId), "repay-" + loanId);
        var source = new AccountingTransactionsSource(f.Internal, f.Pricing);

        var items = await source.GetCompletedTransactionsAsync(f.Clock.UtcNow.AddHours(-1), f.Clock.UtcNow.AddHours(1));

        items.Should().HaveCount(2);
        items.Should().ContainSingle(i => i.AccountId == usd.Id && i.Direction == "INCOMING" && i.Amount == 100m && i.Currency == "EUR");
        items.Should().ContainSingle(i => i.AccountId == eur.Id && i.Direction == "OUTGOING" && i.Amount == 40m && i.Type == "LOAN");
    }

    [Fact]
    public async Task ACC01_TransactionsOutsideTheDay_AreNotSent()
    {
        var f = new TestFixture();
        var customer = await f.AddCustomerAsync();
        var account = await f.AddAccountAsync(customer, 0m);
        var loanId = Guid.NewGuid();
        await f.Internal.CreditPostingAsync(new PostingRequest(account.Id, 10m, "EUR", TransactionType.LOAN, loanId), loanId.ToString());
        var source = new AccountingTransactionsSource(f.Internal, f.Pricing);

        var items = await source.GetCompletedTransactionsAsync(f.Clock.UtcNow.AddDays(1), f.Clock.UtcNow.AddDays(2));

        items.Should().BeEmpty();
    }
}
