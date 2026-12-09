using FinLedger.Application;
using FinLedger.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FinLedger.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddFinLedger(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<AppDbContext>(o =>
            o.UseSqlite(config.GetConnectionString("FinLedger") ?? "Data Source=finledger.db"));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddSingleton(TimeProvider.System);

        // Fee tiers are configuration, not code: finance can change them without a release.
        var tiers = config.GetSection("Fees:Tiers").Get<List<FeeTier>>();
        var schedule = tiers is { Count: > 0 }
            ? new FeeSchedule
            {
                Tiers = tiers,
                MinimumFee = config.GetValue("Fees:MinimumFee", FeeSchedule.Default.MinimumFee),
                MaximumFee = config.GetValue("Fees:MaximumFee", FeeSchedule.Default.MaximumFee),
            }
            : FeeSchedule.Default;
        services.AddSingleton(new TieredFeeCalculator(schedule));

        services.AddScoped<AccountService>();
        services.AddScoped<InvoiceService>();
        services.AddScoped<PaymentService>();
        services.AddScoped<ReconciliationService>();
        services.AddScoped<OutboxAdminService>();

        services.Configure<OutboxOptions>(config.GetSection("Outbox"));
        services.AddScoped<OutboxProcessor>();
        services.AddScoped<IOutboxHandler, PaymentRecordedHandler>();
        if (config.GetValue("Outbox:Enabled", true)) services.AddHostedService<OutboxWorker>();

        return services;
    }
}

public static class DemoData
{
    public static async Task SeedAsync(AppDbContext db, TimeProvider clock)
    {
        if (await db.Accounts.AnyAsync()) return;

        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var fees = new TieredFeeCalculator(FeeSchedule.Default);

        var accounts = new[]
        {
            new Account("Northwind Traders", "ap@northwind.example", "USD", now),
            new Account("Contoso Health", "billing@contoso.example", "USD", now),
            new Account("Fabrikam Mortgage", "finance@fabrikam.example", "USD", now),
        };
        db.Accounts.AddRange(accounts);

        var rng = new Random(42);
        for (var i = 0; i < 24; i++)
        {
            var account = accounts[i % accounts.Length];
            var amount = Math.Round((decimal)(rng.NextDouble() * 48_000 + 500), 2);
            var due = today.AddDays(rng.Next(-20, 45));
            var invoice = new Invoice(account.Id, $"INV-{today:yyyyMM}-{1000 + i}", amount,
                fees.Quote(amount).Fee, due, now.AddDays(-30 + i));
            if (i % 3 == 0) invoice.ApplyPayment(invoice.Total, $"seed-{i}-full", $"BANK-{5000 + i}", now.AddDays(-10 + i % 7));
            else if (i % 4 == 0) invoice.ApplyPayment(Math.Round(invoice.Total / 2, 2), $"seed-{i}-half", $"BANK-{5000 + i}", now.AddDays(-5));
            db.Invoices.Add(invoice);
        }

        await db.SaveChangesAsync();
    }
}
