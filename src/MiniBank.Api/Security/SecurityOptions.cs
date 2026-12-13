namespace MiniBank.Api.Security;

public static class Roles
{
    public const string Customer = "Customer";
    public const string Admin = "Admin";
}

public static class Policies
{
    public const string AdminOnly = "AdminOnly";
}

public static class MiniBankClaimTypes
{
    public const string CustomerId = "customer_id";
}

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "MiniBank";

    public string Audience { get; set; } = "MiniBank.Api";

    public string SigningKey { get; set; } = string.Empty;

    public int ExpiryMinutes { get; set; } = 60;
}

public sealed class DemoUserOptions
{
    public const string SectionName = "DemoUsers";

    public static readonly Guid DemoCustomerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid DemoAdminId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public string CustomerEmail { get; set; } = "customer@minibank.local";

    public string CustomerPassword { get; set; } = string.Empty;

    public string AdminEmail { get; set; } = "admin@minibank.local";

    public string AdminPassword { get; set; } = string.Empty;
}
