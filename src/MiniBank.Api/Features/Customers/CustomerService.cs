using FluentValidation;
using Microsoft.EntityFrameworkCore;
using MiniBank.Api.Common;
using MiniBank.Api.Data;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Security;

namespace MiniBank.Api.Features.Customers;

public interface ICustomerService
{
    Task<CustomerResponse> CreateAsync(CreateCustomerRequest request, CancellationToken cancellationToken);

    Task<CustomerWithAccountsResponse> GetByIdAsync(Guid id, CancellationToken cancellationToken);
}

public sealed class CustomerService : ICustomerService
{
    private readonly BankDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IValidator<CreateCustomerRequest> _validator;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CustomerService> _logger;

    public CustomerService(
        BankDbContext dbContext,
        ICurrentUser currentUser,
        IValidator<CreateCustomerRequest> validator,
        TimeProvider timeProvider,
        ILogger<CustomerService> logger)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _validator = validator;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<CustomerResponse> CreateAsync(CreateCustomerRequest request, CancellationToken cancellationToken)
    {
        await _validator.ValidateAndThrowAsync(request, cancellationToken);

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var exists = await _dbContext.Customers
            .AsNoTracking()
            .AnyAsync(c => c.Email == normalizedEmail, cancellationToken);

        if (exists)
        {
            throw DomainException.Conflict(ErrorCodes.DuplicateEmail, "A customer with this email address already exists.");
        }

        var customer = new Customer
        {
            Id = Guid.NewGuid(),
            FullName = request.FullName.Trim(),
            Email = normalizedEmail,
            Phone = request.Phone.Trim(),
            CreatedAt = _timeProvider.GetUtcNow()
        };

        _dbContext.Customers.Add(customer);
        await _dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Created customer {CustomerId}", customer.Id);

        return new CustomerResponse(
            customer.Id,
            customer.FullName,
            customer.Email,
            customer.Phone,
            customer.CreatedAt);
    }

    public async Task<CustomerWithAccountsResponse> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        _currentUser.EnsureCanAccessCustomer(id);

        var customer = await _dbContext.Customers
            .AsNoTracking()
            .Include(c => c.Accounts)
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (customer is null)
        {
            throw DomainException.NotFound($"Customer '{id}' was not found.");
        }

        var accounts = customer.Accounts
            .OrderBy(a => a.CreatedAt)
            .Select(a => new AccountResponse(
                a.Id,
                a.AccountNumber,
                a.CustomerId,
                a.Currency,
                a.Balance,
                a.Status,
                a.CreatedAt))
            .ToList();

        return new CustomerWithAccountsResponse(
            customer.Id,
            customer.FullName,
            customer.Email,
            customer.Phone,
            customer.CreatedAt,
            accounts);
    }
}
