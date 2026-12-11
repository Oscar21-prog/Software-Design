using EBank.Loans.Api;
using EBank.Loans.Application;
using EBank.Loans.Infrastructure;
using EBank.Loans.Contracts.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EBank.Loans;

public static class LoansModuleExtensions
{
    public static IServiceCollection AddLoansModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is missing");
        services.AddDbContext<LoansDbContext>(options =>
            options.UseNpgsql(connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "loans")));
        services.AddScoped<ILoansRepository, EfLoansRepository>();
        services.AddScoped<LoanApplicationService>();
        services.AddScoped<ILoansInternalApi>(sp => sp.GetRequiredService<LoanApplicationService>());
        services.AddHostedService<LoanCollectionSchedulerHostedService>();
        services.AddControllers().AddApplicationPart(typeof(LoansModuleExtensions).Assembly);
        return services;
    }
}
