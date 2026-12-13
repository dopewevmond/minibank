namespace MiniBank.Api.Common;

public static class SensitiveDataMasker
{
    public static string MaskAccountNumber(string? accountNumber)
    {
        if (string.IsNullOrWhiteSpace(accountNumber))
        {
            return "******";
        }

        var trimmed = accountNumber.Trim();
        if (trimmed.Length <= 4)
        {
            return "******";
        }

        var visibleSuffix = trimmed[^4..];
        var maskLength = Math.Max(6, trimmed.Length - 4);
        return new string('*', maskLength) + visibleSuffix;
    }

    public static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return "***";
        }

        var atIndex = email.IndexOf('@');
        if (atIndex <= 1)
        {
            return "***";
        }

        return $"{email[0]}***{email[atIndex..]}";
    }
}
