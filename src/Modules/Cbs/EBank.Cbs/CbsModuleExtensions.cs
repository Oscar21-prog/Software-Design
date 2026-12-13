using EBank.Aml.Contracts.Events;
using EBank.Aml.Contracts.Internal;
using EBank.BuildingBlocks.Events;
using EBank.Cbs.Api;
using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Internal;
using EBank.Cbs.Infrastructure;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EBank.Cbs;

public static class CbsModuleExtensions
{
    public static IServiceCollection AddCbsModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connString = configuration.GetConnectionString("DefaultConnection");
        services.AddDbContext<CbsDbContext>(options =>
            options.UseNpgsql(connString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "cbs")));
        services.AddScoped<ICbsRepository, EfCbsRepository>();

        var jwt = configuration.GetSection("Jwt");
        services.AddSingleton(new CbsJwtOptions(
            jwt["Issuer"] ?? "EBank",
            jwt["Audience"] ?? "EBankClients",
            jwt["Secret"] ?? throw new InvalidOperationException("Jwt:Secret is missing"),
            int.TryParse(jwt["AccessTokenMinutes"], out var minutes) ? minutes : 5));

        services.AddScoped<TokenService>();
        services.AddScoped<ScaService>();
        services.AddScoped<AuthService>();
        services.AddScoped<BalanceService>();
        services.AddScoped<AccessService>();
        services.AddScoped<AccountService>();
        services.AddScoped<PricingService>();
        services.AddScoped<PaymentService>();
        services.AddScoped<MandateService>();
        services.AddScoped<StatementService>();
        services.AddScoped<BeneficiaryService>();
        services.AddScoped<AdminAccountService>();
        services.AddScoped<IncomingPaymentService>();
        services.AddScoped<ICbsInternalApi, CbsInternalApi>();
        // Replaces Accounting's empty fallback (it registers with TryAdd), so the EOD ledger sees CBS data.
        services.AddScoped<EBank.Accounting.Contracts.External.ICbsTransactionsQueryApi, AccountingTransactionsSource>();
        services.AddScoped<SessionActivityFilter>();

        // Mocked external systems (spec §1.4, DV-4): SEPA/SWIFT networks and the exchange-rate provider.
        services.TryAddSingleton<IPaymentGateway, MockPaymentGateway>();
        services.TryAddSingleton<IFxRateProvider, MockFxRateProvider>();

        // Scheduler (§8.9): AML retries, approval and card-hold expiry, daily exchange rates.
        services.AddHostedService<CbsScheduler>();

        // Event consumers (§8.10.3)
        services.AddScoped<IIntegrationEventHandler<CustomerActivatedEvent>, CustomerActivatedHandler>();
        services.AddScoped<IIntegrationEventHandler<CustomerStatusChangedEvent>, CustomerStatusChangedHandler>();
        services.AddScoped<IIntegrationEventHandler<TransactionReleasedEvent>, TransactionReleasedHandler>();
        services.AddScoped<IIntegrationEventHandler<TransactionRejectedEvent>, TransactionRejectedHandler>();

        // TEMPORARY until CRM and AML register their implementations (see UnavailableDependencies.cs).
        services.TryAddScoped<ICrmInternalApi, UnavailableCrmInternalApi>();
        services.TryAddScoped<IAmlInternalApi, UnavailableAmlInternalApi>();

        services.AddControllers().AddApplicationPart(typeof(CbsModuleExtensions).Assembly);
        return services;
    }
}
