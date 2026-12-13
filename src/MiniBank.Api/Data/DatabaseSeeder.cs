using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Features.Customers;
using MiniBank.Api.Security;

namespace MiniBank.Api.Data;

public sealed class DatabaseSeeder
{
    private readonly BankDbContext _dbContext;
    private readonly DemoUserOptions _demoUsers;
    private readonly ILogger<DatabaseSeeder> _logger;

    public DatabaseSeeder(
        BankDbContext dbContext,
        IOptions<DemoUserOptions> demoUsers,
        ILogger<DatabaseSeeder> logger)
    {
        _dbContext = dbContext;
        _demoUsers = demoUsers.Value;
        _logger = logger;
    }

    public async Task SeedDemoDataAsync(CancellationToken cancellationToken = default)
    {
        var demoCustomer = await _dbContext.Customers
            .FirstOrDefaultAsync(c => c.Id == DemoUserOptions.DemoCustomerId, cancellationToken);

        if (demoCustomer is null)
        {
            demoCustomer = new Customer
            {
                Id = DemoUserOptions.DemoCustomerId,
                FullName = "Ama Mensah",
                Email = _demoUsers.CustomerEmail.Trim().ToLowerInvariant(),
                Phone = "+233240000001",
                CreatedAt = DateTimeOffset.UtcNow
            };

            _dbContext.Customers.Add(demoCustomer);
            await _dbContext.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Seeded demo customer {CustomerId}", demoCustomer.Id);
        }

        if (!await _dbContext.Accounts.AnyAsync(a => a.AccountNumber == "1000000001", cancellationToken))
        {
            _dbContext.Accounts.Add(new Account
            {
                Id = Guid.Parse("33333333-3333-3333-3333-333333333301"),
                AccountNumber = "1000000001",
                CustomerId = demoCustomer.Id,
                Currency = "GHS",
                Balance = 10000.00m,
                Status = AccountStatus.ACTIVE,
                Version = 1,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        if (!await _dbContext.Accounts.AnyAsync(a => a.AccountNumber == "1000000002", cancellationToken))
        {
            _dbContext.Accounts.Add(new Account
            {
                Id = Guid.Parse("33333333-3333-3333-3333-333333333302"),
                AccountNumber = "1000000002",
                CustomerId = demoCustomer.Id,
                Currency = "GHS",
                Balance = 500.00m,
                Status = AccountStatus.ACTIVE,
                Version = 1,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
