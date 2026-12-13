using MiniBank.Api.Features.Accounts;

namespace MiniBank.Api.Features.Customers;

public sealed class Customer
{
    public Guid Id { get; set; }

    public string FullName { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string Phone { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<Account> Accounts { get; set; } = new List<Account>();
}
