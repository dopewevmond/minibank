using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace MiniBank.Api.Security;

public interface IJwtTokenService
{
    TokenResult GenerateToken(Guid userId, string email, string role, Guid? customerId);
}

public sealed record TokenResult(
    string AccessToken,
    string TokenType,
    int ExpiresInSeconds,
    string Role,
    Guid? CustomerId);

public sealed class JwtTokenService : IJwtTokenService
{
    private readonly JwtOptions _options;

    public JwtTokenService(IOptions<JwtOptions> options)
    {
        _options = options.Value;
    }

    public TokenResult GenerateToken(Guid userId, string email, string role, Guid? customerId)
    {
        var keyBytes = Encoding.UTF8.GetBytes(_options.SigningKey);
        if (keyBytes.Length < 32)
        {
            throw new InvalidOperationException("JWT signing key must be at least 32 bytes long.");
        }

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString("D")),
            new(JwtRegisteredClaimNames.Email, email),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("D")),
            new(ClaimTypes.Role, role)
        };

        if (customerId.HasValue)
        {
            claims.Add(new Claim(MiniBankClaimTypes.CustomerId, customerId.Value.ToString("D")));
        }

        var signingKey = new SymmetricSecurityKey(keyBytes);
        var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);
        var expiresAt = DateTime.UtcNow.AddMinutes(_options.ExpiryMinutes);

        var jwt = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: expiresAt,
            signingCredentials: credentials);

        var serialized = new JwtSecurityTokenHandler().WriteToken(jwt);

        return new TokenResult(
            AccessToken: serialized,
            TokenType: "Bearer",
            ExpiresInSeconds: _options.ExpiryMinutes * 60,
            Role: role,
            CustomerId: customerId);
    }
}
