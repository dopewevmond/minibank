using System.Security.Cryptography;

namespace MiniBank.Api.Common;

public static class ReferenceGenerator
{
    public static string Generate(string prefix, DateTimeOffset timestampUtc)
    {
        var randomPart = RandomNumberGenerator.GetInt32(0, 1_000_000);
        return $"{prefix}-{timestampUtc:yyyyMMdd}-{randomPart:D6}";
    }
}
