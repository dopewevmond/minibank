using FluentValidation;
using MiniBank.Api.Features.Accounts;

namespace MiniBank.Api.Features.Customers;

public sealed record CreateCustomerRequest(
    string FullName,
    string Email,
    string Phone);

public sealed record CustomerResponse(
    Guid Id,
    string FullName,
    string Email,
    string Phone,
    DateTimeOffset CreatedAt);

public sealed record CustomerWithAccountsResponse(
    Guid Id,
    string FullName,
    string Email,
    string Phone,
    DateTimeOffset CreatedAt,
    IReadOnlyList<AccountResponse> Accounts);

public sealed class CreateCustomerRequestValidator : AbstractValidator<CreateCustomerRequest>
{
    public CreateCustomerRequestValidator()
    {
        RuleFor(x => x.FullName)
            .NotEmpty()
            .MaximumLength(200);

        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(256);

        RuleFor(x => x.Phone)
            .NotEmpty()
            .Matches(@"^\+?[0-9\-\s]{7,20}$")
            .WithMessage("Phone must be a valid phone number.")
            .MaximumLength(32);
    }
}
