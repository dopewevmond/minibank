using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MiniBank.Api.Data;

public sealed class BankDbContextFactory : IDesignTimeDbContextFactory<BankDbContext>
{
    public BankDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
            ?? "Host=localhost;Port=5432;Database=minibank;Username=minibank;Password=design-time-only";

        var optionsBuilder = new DbContextOptionsBuilder<BankDbContext>();
        optionsBuilder.UseNpgsql(connectionString);

        return new BankDbContext(optionsBuilder.Options);
    }
}
