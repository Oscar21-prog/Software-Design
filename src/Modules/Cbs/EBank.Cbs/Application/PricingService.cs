using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

/// <summary>Fee and FX quote of a payment (PAY-06), all amounts rounded to 2 decimals except the rate (6).</summary>
/// <param name="Fee">BR-05 fee in the account currency.</param>
/// <param name="FxRate">Account-currency units per 1 payment-currency unit, with the 1.0% markup; null for the same currency.</param>
/// <param name="Principal">Amount debited for the payment itself, in the account currency.</param>
/// <param name="TotalDebit">Principal + fee, in the account currency (BR-02 checks it against the available balance).</param>
/// <param name="AmountEur">Amount in EUR at the CBS rate without markup (BR-14, BR-04, BR-03).</param>
public sealed record Quote(decimal Fee, decimal? FxRate, decimal Principal, decimal TotalDebit, decimal AmountEur);

/// <summary>
/// Mock rate provider (BR-06: "updated once a day by a mock rate provider"). Behind an interface so a real provider
/// can replace it (spec §1.4, DV-4).
/// </summary>
public interface IFxRateProvider
{
    /// <summary>Rates with base EUR: 1 EUR = rate quote currency.</summary>
    Task<IReadOnlyDictionary<string, decimal>> GetEurRatesAsync(CancellationToken ct = default);
}

/// <summary>Deterministic mock: always returns the default rates, so tests and demos are repeatable.</summary>
public sealed class MockFxRateProvider : IFxRateProvider
{
    public static readonly IReadOnlyDictionary<string, decimal> DefaultEurRates = new Dictionary<string, decimal>
    {
        ["USD"] = 1.0800m,
        ["GBP"] = 0.8500m
    };

    public Task<IReadOnlyDictionary<string, decimal>> GetEurRatesAsync(CancellationToken ct = default) =>
        Task.FromResult(DefaultEurRates);
}

/// <summary>Pricing Service (§8.9): fee (BR-05) and FX quote (BR-06) from the latest FxRate.</summary>
public sealed class PricingService(ICbsRepository repository, IFxRateProvider provider, IClock clock)
{
    public const decimal FxMarkup = 0.01m; // BR-06: bank rate plus 1.0%
    public static readonly string[] Currencies = ["EUR", "USD", "GBP"];

    /// <summary>BR-05: fees in EUR.</summary>
    public static decimal FeeEur(PaymentType type) => type switch
    {
        PaymentType.INTERNAL => 0.00m,
        PaymentType.SEPA => 0.20m,
        PaymentType.SWIFT => 5.00m,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public async Task<Quote> QuoteAsync(PaymentType type, decimal amount, string paymentCurrency, string accountCurrency, CancellationToken ct = default)
    {
        var rates = await LoadRatesAsync(ct);
        var feeEur = FeeEur(type);

        decimal? fxRate = null;
        var principal = amount;
        if (paymentCurrency != accountCurrency)
        {
            fxRate = decimal.Round(Rate(rates, paymentCurrency, accountCurrency) * (1 + FxMarkup), 6);
            principal = decimal.Round(amount * fxRate.Value, 2, MidpointRounding.AwayFromZero);
        }

        var fee = accountCurrency == "EUR"
            ? feeEur
            : decimal.Round(feeEur * Rate(rates, "EUR", accountCurrency) * (1 + FxMarkup), 2, MidpointRounding.AwayFromZero);
        var amountEur = decimal.Round(amount * Rate(rates, paymentCurrency, "EUR"), 2, MidpointRounding.AwayFromZero);
        return new Quote(fee, fxRate, principal, principal + fee, amountEur);
    }

    /// <summary>BR-14: amount in EUR at the CBS rate, without markup.</summary>
    public async Task<decimal> ToEurAsync(decimal amount, string currency, CancellationToken ct = default)
    {
        if (currency == "EUR") return amount;
        var rates = await LoadRatesAsync(ct);
        return decimal.Round(amount * Rate(rates, currency, "EUR"), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Converts at the CBS rate without markup (incoming payments in another currency).</summary>
    public async Task<decimal> ConvertAsync(decimal amount, string from, string to, CancellationToken ct = default)
    {
        if (from == to) return amount;
        var rates = await LoadRatesAsync(ct);
        return decimal.Round(amount * Rate(rates, from, to), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Scheduler job (§8.9): loads the day's rates from the mock provider once per Europe/Vilnius day.
    /// Also used to load the default data when the table is empty.
    /// </summary>
    public async Task LoadDailyRatesAsync(CancellationToken ct = default)
    {
        var (dayStart, _) = VilniusDay.Of(clock.UtcNow);
        if (await repository.FxRatesExistFromAsync(dayStart, ct)) return;
        foreach (var (quote, rate) in await provider.GetEurRatesAsync(ct))
            repository.Add(new FxRate { Id = Guid.NewGuid(), BaseCurrency = "EUR", QuoteCurrency = quote, Rate = rate, ValidFrom = dayStart });
        await repository.SaveChangesAsync(ct);
    }

    private async Task<IReadOnlyList<FxRate>> LoadRatesAsync(CancellationToken ct)
    {
        var rates = await repository.ListLatestFxRatesAsync(clock.UtcNow, ct);
        if (rates.Count > 0) return rates;
        await LoadDailyRatesAsync(ct); // default data
        return await repository.ListLatestFxRatesAsync(clock.UtcNow, ct);
    }

    /// <summary>Units of <paramref name="to"/> per 1 <paramref name="from"/>, through EUR when needed.</summary>
    internal static decimal Rate(IReadOnlyList<FxRate> rates, string from, string to)
    {
        if (from == to) return 1m;
        return EurTo(rates, to) / EurTo(rates, from);
    }

    private static decimal EurTo(IReadOnlyList<FxRate> rates, string currency)
    {
        if (currency == "EUR") return 1m;
        var direct = rates.FirstOrDefault(r => r.BaseCurrency == "EUR" && r.QuoteCurrency == currency);
        if (direct is not null) return direct.Rate;
        var inverse = rates.FirstOrDefault(r => r.BaseCurrency == currency && r.QuoteCurrency == "EUR");
        if (inverse is not null) return 1m / inverse.Rate;
        throw CbsErrors.Validation($"No exchange rate is available for {currency}.");
    }
}
