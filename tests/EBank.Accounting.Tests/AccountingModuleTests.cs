using EBank.Accounting.Application;
using EBank.Accounting.Contracts.Events;
using EBank.Accounting.Contracts.External;
using EBank.Accounting.Domain;
using EBank.Accounting.Infrastructure;
using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EBank.Accounting.Tests;

public sealed class AccountingModuleTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 26, 0, 5, 0, TimeSpan.Zero);
    }

    private sealed class RecordingEventBus : IEventBus
    {
        public List<object> Published { get; } = [];
        public Task PublishAsync<TEvent>(string sourceModule, TEvent @event, CancellationToken ct = default) where TEvent : IIntegrationEvent
        {
            Published.Add(@event!);
            return Task.CompletedTask;
        }
    }

    private sealed class StubCbsApi(IReadOnlyList<CompletedCbsTransactionDto> items) : ICbsTransactionsQueryApi
    {
        public Task<IReadOnlyList<CompletedCbsTransactionDto>> GetCompletedTransactionsAsync(
            DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) => Task.FromResult(items);
    }

    private sealed class StubCardsApi(IReadOnlyList<CompletedCreditCardPurchaseDto> items) : ICardsCreditPurchasesQueryApi
    {
        public Task<IReadOnlyList<CompletedCreditCardPurchaseDto>> GetCompletedCreditPurchasesAsync(
            DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) => Task.FromResult(items);
    }

    private static AccountingDbContext CreateDb()
    {
        var opts = new DbContextOptionsBuilder<AccountingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new AccountingDbContext(opts);
    }

    [Fact]
    public async Task EndOfDayBatch_PostsBalancedDoubleEntries_AndFlagsUnmappedTransaction()
    {
        await using var db = CreateDb();
        var clock = new FakeClock();
        var bus = new RecordingEventBus();
        var targetDate = new DateOnly(2026, 11, 25);

        var sepaTxId = Guid.NewGuid();
        var unknownTxId = Guid.NewGuid();
        var creditCardAuthId = Guid.NewGuid();

        var cbsApi = new StubCbsApi(
        [
            new CompletedCbsTransactionDto(sepaTxId, Guid.NewGuid(), null, "SEPA", "OUTGOING", 250.00m, "EUR", clock.UtcNow.AddHours(-2)),
            new CompletedCbsTransactionDto(unknownTxId, Guid.NewGuid(), null, "CRYPTO_EXOTIC", "OUTGOING", 99.50m, "EUR", clock.UtcNow.AddHours(-1))
        ]);
        var cardsApi = new StubCardsApi(
        [
            new CompletedCreditCardPurchaseDto(creditCardAuthId, Guid.NewGuid(), Guid.NewGuid(), 45.00m, "Maxima LT", clock.UtcNow.AddHours(-3))
        ]);

        var eod = new EndOfDayPostingService(db, cbsApi, cardsApi, bus, clock);
        var run = await eod.RunEndOfDayAsync(targetDate);

        run.Status.Should().Be(ReconciliationStatus.DISCREPANCY);
        run.PostedCount.Should().Be(2);
        run.FlaggedCount.Should().Be(1);
        run.TotalDebit.Should().Be(295.00m);
        run.TotalCredit.Should().Be(295.00m);

        // Every posted transaction has balanced Debit == Credit (LA-NFR-2)
        var entries = await db.LedgerEntries.ToListAsync();
        entries.Should().HaveCount(4);
        entries.Sum(e => e.Debit).Should().Be(entries.Sum(e => e.Credit));

        // Discrepancy event published for the unmapped transaction (§10.8.3)
        bus.Published.Should().ContainSingle()
            .Which.Should().BeOfType<ReconciliationDiscrepancyEvent>()
            .Which.ExternalTransactionId.Should().Be(unknownTxId);

        // Resolving without comment throws 422 COMMENT_REQUIRED (§10.8.4)
        var ledgerService = new GeneralLedgerService(db, eod, clock);
        var employeeId = Guid.NewGuid();
        var actNoComment = () => ledgerService.ResolveDiscrepancyAsync(run.Id, new ResolveDiscrepancyRequest(""), employeeId);
        (await actNoComment.Should().ThrowAsync<EBankException>())
            .Which.Code.Should().Be("COMMENT_REQUIRED");

        // Resolving with comment succeeds
        var resolved = await ledgerService.ResolveDiscrepancyAsync(
            run.Id, new ResolveDiscrepancyRequest("Verified test transaction with CBS team."), employeeId);
        resolved.Status.Should().Be("RESOLVED");
    }
}
