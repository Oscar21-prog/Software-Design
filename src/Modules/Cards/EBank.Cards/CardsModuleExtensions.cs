using EBank.Cards.Api;
using EBank.Cards.Application;
using EBank.Cards.Infrastructure;
using EBank.Cards.Contracts.Internal;
using EBank.Accounting.Contracts.External;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EBank.Cards;

public static class CardsModuleExtensions
{
    public static IServiceCollection AddCardsModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is missing");
        services.AddDbContext<CardsDbContext>(options =>
            options.UseNpgsql(connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "cards")));
        services.AddScoped<ICardsRepository, EfCardsRepository>();
        services.AddScoped<CardService>();
        services.AddScoped<ICardsInternalApi, CardsInternalApi>();
        services.AddScoped<ICardsCreditPurchasesQueryApi, CardsCreditPurchasesAccountingAdapter>();
        services.AddHostedService<CardMaintenanceSchedulerHostedService>();
        services.AddSingleton(new CardPanGenerator(configuration["Cards:PanEncryptionKey"]));
        services.AddControllers().AddApplicationPart(typeof(CardsModuleExtensions).Assembly);
        return services;
    }
}
