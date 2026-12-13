namespace MiniBank.Api.Common;

public static class MoneyHelper
{
    public const decimal DailyOutgoingLimit = 5000.00m;

    private static readonly HashSet<string> SupportedCurrencySet = new(StringComparer.OrdinalIgnoreCase)
    {
        "GHS",
        "NGN",
        "XOF",
        "USD",
        "EUR",
        "GBP"
    };

    public static bool HasAtMostTwoDecimalPlaces(decimal amount)
    {
        return decimal.Round(amount, 2, MidpointRounding.AwayFromZero) == amount;
    }

    public static bool IsValidPositiveAmount(decimal amount)
    {
        return amount > 0m && HasAtMostTwoDecimalPlaces(amount);
    }

    public static decimal Normalize(decimal amount)
    {
        return decimal.Round(amount, 2, MidpointRounding.ToEven);
    }

    public static bool IsSupportedCurrency(string? currency)
    {
        return !string.IsNullOrWhiteSpace(currency) && SupportedCurrencySet.Contains(currency.Trim());
    }

    public static string NormalizeCurrency(string currency)
    {
        return currency.Trim().ToUpperInvariant();
    }
}
