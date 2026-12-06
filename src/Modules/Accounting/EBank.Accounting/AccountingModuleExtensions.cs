using EBank.Accounting.Application;
using EBank.Accounting.Contracts.External;
using EBank.Accounting.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EBank.Accounting;

public static class AccountingModuleExtensions
{
    public static IServiceCollection AddAccountingModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connString = configuration.GetConnectionString("DefaultConnection");
        services.AddDbContext<AccountingDbContext>(options =>
            options.UseNpgsql(connString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "accounting")));

        services.TryAddScoped<ICbsTransactionsQueryApi, EmptyCbsTransactionsQueryStub>();
        services.TryAddScoped<ICardsCreditPurchasesQueryApi, EmptyCardsCreditPurchasesQueryStub>();

        services.AddScoped<EndOfDayPostingService>();
        services.AddScoped<GeneralLedgerService>();
        services.AddHostedService<EndOfDaySchedulerHostedService>();

        services.AddControllers().AddApplicationPart(typeof(AccountingModuleExtensions).Assembly);
        return services;
    }
}
