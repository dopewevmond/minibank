using MiniBank.Api.Features.Customers;

namespace MiniBank.Api.Features.Accounts;

public enum AccountStatus
{
    ACTIVE,
    FROZEN,
    CLOSED
}

public sealed class Account
{
    public Guid Id { get; set; }

    public string AccountNumber { get; set; } = string.Empty;

    public Guid CustomerId { get; set; }

    public Customer Customer { get; set; } = null!;

    public string Currency { get; set; } = string.Empty;

    public decimal Balance { get; set; }

    public AccountStatus Status { get; set; } = AccountStatus.ACTIVE;

    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; }
}
