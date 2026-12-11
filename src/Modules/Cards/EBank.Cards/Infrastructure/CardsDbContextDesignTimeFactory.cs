using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EBank.Cards.Infrastructure;

public sealed class CardsDbContextDesignTimeFactory : IDesignTimeDbContextFactory<CardsDbContext>
{
    public CardsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("EBANK_CONNECTION_STRING")
            ?? "Host=localhost;Database=ebank;Username=ebank;Password=design-time";
        var options = new DbContextOptionsBuilder<CardsDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new CardsDbContext(options);
    }
}
