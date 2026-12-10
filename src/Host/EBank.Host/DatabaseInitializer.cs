using EBank.Accounting.Infrastructure;
using EBank.Aml.Infrastructure;
using EBank.Cards.Infrastructure;
using EBank.Cbs.Infrastructure;
using EBank.Crm.Infrastructure;
using EBank.Kyc.Infrastructure;
using EBank.Loans.Infrastructure;
using EBank.Notification.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;

        var contexts = new (string Schema, DbContext Context)[]
        {
            ("kyc", sp.GetRequiredService<KycDbContext>()),
            ("crm", sp.GetRequiredService<CrmDbContext>()),
            ("cbs", sp.GetRequiredService<CbsDbContext>()),
            ("cards", sp.GetRequiredService<CardsDbContext>()),
            ("loans", sp.GetRequiredService<LoansDbContext>()),
            ("accounting", sp.GetRequiredService<AccountingDbContext>()),
            ("aml", sp.GetRequiredService<AmlDbContext>()),
            ("notification", sp.GetRequiredService<NotificationDbContext>()),
        };

        foreach (var (schema, db) in contexts)
        {
            if (!db.Database.IsRelational())
                continue;

            await db.Database.ExecuteSqlRawAsync($"CREATE SCHEMA IF NOT EXISTS \"{schema}\";", ct);

            if (db.Database.GetMigrations().Any())
            {
                await db.Database.MigrateAsync(ct);
            }
            else
            {
                var creator = db.Database.GetService<IRelationalDatabaseCreator>();
                try
                {
                    await creator.CreateTablesAsync(ct);
                }
                catch (PostgresException ex) when (ex.SqlState == "42P07")
                {
                    // Las tablas del esquema ya existen (arranque idempotente)
                }
            }
        }
    }
}
