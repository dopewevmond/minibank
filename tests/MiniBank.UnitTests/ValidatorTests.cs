using MiniBank.Api.Common;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Features.Customers;
using MiniBank.Api.Features.Transfers;
using MiniBank.Api.Security;

namespace MiniBank.UnitTests;

public sealed class ValidatorTests
{
    [Fact]
    public void CreateTransferRequestValidator_ValidRequest_Passes()
    {
        var validator = new CreateTransferRequestValidator();
        var request = new CreateTransferRequest("1000000001", "1000000002", 250.00m, "GHS", "Rent");

        var result = validator.Validate(request);

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("12345", "1000000002", 100.00, "GHS")]
    [InlineData("1000000001", "ABCDEF1234", 100.00, "GHS")]
    [InlineData("1000000001", "1000000002", 0.00, "GHS")]
    [InlineData("1000000001", "1000000002", -5.00, "GHS")]
    [InlineData("1000000001", "1000000002", 12.345, "GHS")]
    [InlineData("1000000001", "1000000002", 100.00, "INVALID")]
    public void CreateTransferRequestValidator_InvalidRequest_Fails(
        string source,
        string target,
        decimal amount,
        string currency)
    {
        var validator = new CreateTransferRequestValidator();
        var request = new CreateTransferRequest(source, target, amount, currency, null);

        var result = validator.Validate(request);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void CreateTransferRequestValidator_TooManyDecimals_UsesInvalidAmountErrorCode()
    {
        var validator = new CreateTransferRequestValidator();
        var request = new CreateTransferRequest("1000000001", "1000000002", 10.999m, "GHS", null);

        var result = validator.Validate(request);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.ErrorCode == ErrorCodes.InvalidAmount);
    }

    [Fact]
    public void CreateCustomerRequestValidator_ValidAndInvalidCases()
    {
        var validator = new CreateCustomerRequestValidator();

        Assert.True(validator.Validate(new CreateCustomerRequest("Kwame Boateng", "kwame@example.com", "+233201234567")).IsValid);
        Assert.False(validator.Validate(new CreateCustomerRequest("", "not-an-email", "abc")).IsValid);
    }

    [Fact]
    public void OpenAccountRequestValidator_ValidAndInvalidCases()
    {
        var validator = new OpenAccountRequestValidator();

        Assert.True(validator.Validate(new OpenAccountRequest(Guid.NewGuid(), "NGN")).IsValid);
        Assert.False(validator.Validate(new OpenAccountRequest(Guid.Empty, "XXX")).IsValid);
    }

    [Fact]
    public void DepositAndWithdrawalValidators_RejectInvalidAmounts()
    {
        var depositValidator = new DepositRequestValidator();
        var withdrawalValidator = new WithdrawalRequestValidator();

        Assert.True(depositValidator.Validate(new DepositRequest(100.25m, "Cash")).IsValid);
        Assert.False(depositValidator.Validate(new DepositRequest(0m, "Cash")).IsValid);
        Assert.False(depositValidator.Validate(new DepositRequest(10.123m, "Cash")).IsValid);

        Assert.True(withdrawalValidator.Validate(new WithdrawalRequest(50.00m, "ATM")).IsValid);
        Assert.False(withdrawalValidator.Validate(new WithdrawalRequest(-1m, "ATM")).IsValid);
        Assert.False(withdrawalValidator.Validate(new WithdrawalRequest(5.555m, "ATM")).IsValid);
    }

    [Fact]
    public void LoginRequestValidator_ValidAndInvalidCases()
    {
        var validator = new LoginRequestValidator();

        Assert.True(validator.Validate(new LoginRequest("user@minibank.local", "ValidPass123!")).IsValid);
        Assert.False(validator.Validate(new LoginRequest("bad-email", "")).IsValid);
    }
}
