using Microsoft.EntityFrameworkCore;
using MiniBank.Api.Common;
using MiniBank.Api.Data;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Features.Customers;
using MiniBank.Api.Features.Transfers;
using MiniBank.IntegrationTests.Infrastructure;

namespace MiniBank.IntegrationTests;

[Collection(MiniBankIntegrationCollection.Name)]
public sealed class DataLayerTests
{
    private readonly MiniBankContainersFixture _containers;

    public DataLayerTests(MiniBankContainersFixture containers)
    {
        _containers = containers;
    }

    private BankDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<BankDbContext>()
            .UseNpgsql(_containers.PostgresConnectionString)
            .Options;
        return new BankDbContext(options);
    }

    [Fact]
    public async Task OptimisticConcurrencyToken_DetectsConcurrentVersionConflict()
    {
        var customerId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var accountNumber = $"20{Random.Shared.Next(10_000_000, 99_999_999)}";

        await using (var setupDb = CreateDbContext())
        {
            setupDb.Customers.Add(new Customer
            {
                Id = customerId,
                FullName = "Concurrency User",
                Email = $"conc-{Guid.NewGuid():N}@example.com",
                Phone = "+233200000000",
                CreatedAt = DateTimeOffset.UtcNow
            });
            setupDb.Accounts.Add(new Account
            {
                Id = accountId,
                AccountNumber = accountNumber,
                CustomerId = customerId,
                Currency = "GHS",
                Balance = 500.00m,
                Status = AccountStatus.ACTIVE,
                Version = 1,
                CreatedAt = DateTimeOffset.UtcNow
            });
            await setupDb.SaveChangesAsync();
        }

        await using var db1 = CreateDbContext();
        await using var db2 = CreateDbContext();

        var acc1 = await db1.Accounts.SingleAsync(a => a.Id == accountId);
        var acc2 = await db2.Accounts.SingleAsync(a => a.Id == accountId);

        acc1.Balance = 600.00m;
        acc1.Version++;
        await db1.SaveChangesAsync();

        acc2.Balance = 700.00m;
        acc2.Version++;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db2.SaveChangesAsync());
    }

    [Fact]
    public async Task DailyLimitQuery_SumsOnlyTodaysCompletedOutgoingTransfers()
    {
        var now = DateTimeOffset.UtcNow;
        var startOfDay = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var customerId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var targetId = Guid.NewGuid();

        await using var db = CreateDbContext();

        db.Customers.Add(new Customer
        {
            Id = customerId,
            FullName = "Daily Limit User",
            Email = $"limit-{Guid.NewGuid():N}@example.com",
            Phone = "+233200000001",
            CreatedAt = now
        });

        db.Accounts.AddRange(
            new Account
            {
                Id = sourceId,
                AccountNumber = $"30{Random.Shared.Next(10_000_000, 99_999_999)}",
                CustomerId = customerId,
                Currency = "GHS",
                Balance = 20000.00m,
                Status = AccountStatus.ACTIVE,
                Version = 1,
                CreatedAt = now
            },
            new Account
            {
                Id = targetId,
                AccountNumber = $"31{Random.Shared.Next(10_000_000, 99_999_999)}",
                CustomerId = customerId,
                Currency = "GHS",
                Balance = 0.00m,
                Status = AccountStatus.ACTIVE,
                Version = 1,
                CreatedAt = now
            });

        db.Transfers.AddRange(
            // Today's completed outgoing: 3000.00 (INCLUDED)
            new Transfer
            {
                Id = Guid.NewGuid(),
                Reference = $"TRF-TODAY1-{Guid.NewGuid():N}"[..30],
                Type = TransferType.TRANSFER,
                SourceAccountId = sourceId,
                TargetAccountId = targetId,
                Amount = 3000.00m,
                Currency = "GHS",
                Status = TransferStatus.COMPLETED,
                IdempotencyKey = Guid.NewGuid().ToString("D"),
                CorrelationId = Guid.NewGuid().ToString("D"),
                CreatedAt = now,
                ProcessedAt = now
            },
            // Today's failed outgoing: 4000.00 (EXCLUDED)
            new Transfer
            {
                Id = Guid.NewGuid(),
                Reference = $"TRF-FAIL1-{Guid.NewGuid():N}"[..30],
                Type = TransferType.TRANSFER,
                SourceAccountId = sourceId,
                TargetAccountId = targetId,
                Amount = 4000.00m,
                Currency = "GHS",
                Status = TransferStatus.FAILED,
                FailureCode = ErrorCodes.InsufficientFunds,
                IdempotencyKey = Guid.NewGuid().ToString("D"),
                CorrelationId = Guid.NewGuid().ToString("D"),
                CreatedAt = now,
                ProcessedAt = now
            },
            // Yesterday's completed outgoing: 4500.00 (EXCLUDED)
            new Transfer
            {
                Id = Guid.NewGuid(),
                Reference = $"TRF-YEST1-{Guid.NewGuid():N}"[..30],
                Type = TransferType.TRANSFER,
                SourceAccountId = sourceId,
                TargetAccountId = targetId,
                Amount = 4500.00m,
                Currency = "GHS",
                Status = TransferStatus.COMPLETED,
                IdempotencyKey = Guid.NewGuid().ToString("D"),
                CorrelationId = Guid.NewGuid().ToString("D"),
                CreatedAt = startOfDay.AddHours(-2),
                ProcessedAt = startOfDay.AddHours(-2)
            },
            // Today's incoming deposit to source account: 2500.00 (EXCLUDED)
            new Transfer
            {
                Id = Guid.NewGuid(),
                Reference = $"DEP-TODAY1-{Guid.NewGuid():N}"[..30],
                Type = TransferType.DEPOSIT,
                SourceAccountId = null,
                TargetAccountId = sourceId,
                Amount = 2500.00m,
                Currency = "GHS",
                Status = TransferStatus.COMPLETED,
                IdempotencyKey = Guid.NewGuid().ToString("D"),
                CorrelationId = Guid.NewGuid().ToString("D"),
                CreatedAt = now,
                ProcessedAt = now
            });

        await db.SaveChangesAsync();

        var todaysOutgoing = await db.Transfers
            .AsNoTracking()
            .Where(t => t.SourceAccountId == sourceId
                && t.Status == TransferStatus.COMPLETED
                && t.ProcessedAt >= startOfDay)
            .SumAsync(t => (decimal?)t.Amount) ?? 0m;

        Assert.Equal(3000.00m, todaysOutgoing);
    }

    [Fact]
    public async Task RowLocking_SelectForUpdate_SerializesConcurrentUpdates()
    {
        var customerId = Guid.NewGuid();
        var accountId = Guid.NewGuid();

        await using (var setupDb = CreateDbContext())
        {
            setupDb.Customers.Add(new Customer
            {
                Id = customerId,
                FullName = "Row Lock User",
                Email = $"lock-{Guid.NewGuid():N}@example.com",
                Phone = "+233200000002",
                CreatedAt = DateTimeOffset.UtcNow
            });
            setupDb.Accounts.Add(new Account
            {
                Id = accountId,
                AccountNumber = $"40{Random.Shared.Next(10_000_000, 99_999_999)}",
                CustomerId = customerId,
                Currency = "GHS",
                Balance = 0.00m,
                Status = AccountStatus.ACTIVE,
                Version = 1,
                CreatedAt = DateTimeOffset.UtcNow
            });
            await setupDb.SaveChangesAsync();
        }

        // 10 parallel increments of 10.00 using SELECT ... FOR UPDATE must equal exactly 100.00
        var tasks = Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var db = CreateDbContext();
            await using var tx = await db.Database.BeginTransactionAsync();
            var locked = await db.Accounts
                .FromSqlInterpolated($"SELECT * FROM accounts WHERE id = {accountId} FOR UPDATE")
                .SingleAsync();
            locked.Balance += 10.00m;
            locked.Version++;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        });

        await Task.WhenAll(tasks);

        await using var verifyDb = CreateDbContext();
        var finalAccount = await verifyDb.Accounts.AsNoTracking().SingleAsync(a => a.Id == accountId);
        Assert.Equal(100.00m, finalAccount.Balance);
        Assert.Equal(11, finalAccount.Version);
    }
}
