using MiniBank.Api.Common;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Features.Transfers;

namespace MiniBank.UnitTests;

public sealed class TransferRuleValidatorTests
{
    private static Account CreateAccount(
        string accountNumber,
        decimal balance = 10000.00m,
        string currency = "GHS",
        AccountStatus status = AccountStatus.ACTIVE) =>
        new()
        {
            Id = Guid.NewGuid(),
            AccountNumber = accountNumber,
            CustomerId = Guid.NewGuid(),
            Currency = currency,
            Balance = balance,
            Status = status,
            Version = 1,
            CreatedAt = DateTimeOffset.UtcNow
        };

    [Theory]
    [InlineData(0)]
    [InlineData(-50.00)]
    [InlineData(10.123)]
    public void Evaluate_InvalidAmount_ReturnsInvalidAmount(decimal amount)
    {
        var source = CreateAccount("1000000001");
        var target = CreateAccount("1000000002");

        var result = TransferRuleValidator.Evaluate(source, target, amount, "GHS", 0m);

        Assert.False(result.IsValid);
        Assert.Equal(ErrorCodes.InvalidAmount, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_SameAccount_ReturnsSameAccount()
    {
        var source = CreateAccount("1000000001");

        var result = TransferRuleValidator.Evaluate(source, source, 100.00m, "GHS", 0m);

        Assert.False(result.IsValid);
        Assert.Equal(ErrorCodes.SameAccount, result.ErrorCode);
    }

    [Theory]
    [InlineData(AccountStatus.FROZEN, AccountStatus.ACTIVE)]
    [InlineData(AccountStatus.CLOSED, AccountStatus.ACTIVE)]
    [InlineData(AccountStatus.ACTIVE, AccountStatus.FROZEN)]
    [InlineData(AccountStatus.ACTIVE, AccountStatus.CLOSED)]
    public void Evaluate_InactiveAccount_ReturnsAccountNotActive(
        AccountStatus sourceStatus,
        AccountStatus targetStatus)
    {
        var source = CreateAccount("1000000001", status: sourceStatus);
        var target = CreateAccount("1000000002", status: targetStatus);

        var result = TransferRuleValidator.Evaluate(source, target, 100.00m, "GHS", 0m);

        Assert.False(result.IsValid);
        Assert.Equal(ErrorCodes.AccountNotActive, result.ErrorCode);
    }

    [Theory]
    [InlineData("GHS", "NGN", "GHS")]
    [InlineData("GHS", "GHS", "XOF")]
    [InlineData("NGN", "XOF", "NGN")]
    public void Evaluate_CurrencyMismatch_ReturnsCurrencyMismatch(
        string sourceCurrency,
        string targetCurrency,
        string transferCurrency)
    {
        var source = CreateAccount("1000000001", currency: sourceCurrency);
        var target = CreateAccount("1000000002", currency: targetCurrency);

        var result = TransferRuleValidator.Evaluate(source, target, 100.00m, transferCurrency, 0m);

        Assert.False(result.IsValid);
        Assert.Equal(ErrorCodes.CurrencyMismatch, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_InsufficientFunds_ReturnsInsufficientFunds()
    {
        var source = CreateAccount("1000000001", balance: 99.99m);
        var target = CreateAccount("1000000002", balance: 0.00m);

        var result = TransferRuleValidator.Evaluate(source, target, 100.00m, "GHS", 0m);

        Assert.False(result.IsValid);
        Assert.Equal(ErrorCodes.InsufficientFunds, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ExactBalanceTransfer_SucceedsLeavingZeroBalance()
    {
        var source = CreateAccount("1000000001", balance: 250.00m);
        var target = CreateAccount("1000000002", balance: 0.00m);

        var result = TransferRuleValidator.Evaluate(source, target, 250.00m, "GHS", 0m);

        Assert.True(result.IsValid);
        Assert.Null(result.ErrorCode);
    }

    [Fact]
    public void Evaluate_DailyLimitExceeded_ReturnsDailyLimitExceeded()
    {
        var source = CreateAccount("1000000001", balance: 10000.00m);
        var target = CreateAccount("1000000002", balance: 0.00m);

        var result = TransferRuleValidator.Evaluate(source, target, 500.01m, "GHS", 4500.00m);

        Assert.False(result.IsValid);
        Assert.Equal(ErrorCodes.DailyLimitExceeded, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ExactDailyLimit_Succeeds()
    {
        var source = CreateAccount("1000000001", balance: 10000.00m);
        var target = CreateAccount("1000000002", balance: 0.00m);

        var result = TransferRuleValidator.Evaluate(source, target, 500.00m, "GHS", 4500.00m);

        Assert.True(result.IsValid);
        Assert.Null(result.ErrorCode);
    }
}
