using MiniBank.Api.Common;

namespace MiniBank.UnitTests;

public sealed class MoneyHelperAndMaskerTests
{
    [Theory]
    [InlineData(0.01, true)]
    [InlineData(250.00, true)]
    [InlineData(5000.00, true)]
    [InlineData(10.5, true)]
    [InlineData(0, false)]
    [InlineData(-10.00, false)]
    [InlineData(10.123, false)]
    [InlineData(0.001, false)]
    public void IsValidPositiveAmount_ShouldValidateAmountAndPrecision(decimal amount, bool expected)
    {
        var result = MoneyHelper.IsValidPositiveAmount(amount);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(10.124, 10.12)]
    [InlineData(10.125, 10.12)]
    [InlineData(10.135, 10.14)]
    [InlineData(250.00, 250.00)]
    public void Normalize_ShouldUseBankersRoundingToTwoDecimals(decimal input, decimal expected)
    {
        var result = MoneyHelper.Normalize(input);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("GHS", true)]
    [InlineData("ghs", true)]
    [InlineData("NGN", true)]
    [InlineData("XOF", true)]
    [InlineData("USD", true)]
    [InlineData("ZZZ", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSupportedCurrency_ShouldValidateSupportedCurrencies(string? currency, bool expected)
    {
        Assert.Equal(expected, MoneyHelper.IsSupportedCurrency(currency));
    }

    [Theory]
    [InlineData("1000000002", "******0002")]
    [InlineData("1000000001", "******0001")]
    [InlineData("1234", "******")]
    [InlineData("", "******")]
    [InlineData(null, "******")]
    public void MaskAccountNumber_ShouldKeepOnlyLastFourDigits(string? input, string expected)
    {
        Assert.Equal(expected, SensitiveDataMasker.MaskAccountNumber(input));
    }

    [Theory]
    [InlineData("customer@minibank.local", "c***@minibank.local")]
    [InlineData("a@b.com", "***")]
    [InlineData("", "***")]
    [InlineData(null, "***")]
    public void MaskEmail_ShouldMaskLocalPart(string? input, string expected)
    {
        Assert.Equal(expected, SensitiveDataMasker.MaskEmail(input));
    }
}
