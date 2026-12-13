using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using MiniBank.Api.Common;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Security;
using NSubstitute;

namespace MiniBank.UnitTests;

public sealed class JwtTokenServiceAndCurrentUserTests
{
    [Fact]
    public void GenerateToken_ProducesValidJwtWithRoleAndCustomerId()
    {
        var options = Options.Create(new JwtOptions
        {
            Issuer = "MiniBank",
            Audience = "MiniBank.Api",
            SigningKey = "unit-test-signing-key-with-at-least-32-characters",
            ExpiryMinutes = 30
        });

        var service = new JwtTokenService(options);
        var customerId = Guid.NewGuid();

        var token = service.GenerateToken(customerId, "ama@minibank.local", Roles.Customer, customerId);

        Assert.Equal("Bearer", token.TokenType);
        Assert.Equal(1800, token.ExpiresInSeconds);
        Assert.Equal(Roles.Customer, token.Role);
        Assert.Equal(customerId, token.CustomerId);

        var parsed = new JwtSecurityTokenHandler().ReadJwtToken(token.AccessToken);
        Assert.Equal("MiniBank", parsed.Issuer);
        Assert.Contains(parsed.Claims, c => c.Type == MiniBankClaimTypes.CustomerId && c.Value == customerId.ToString("D"));
        Assert.Contains(parsed.Claims, c => c.Type == ClaimTypes.Role && c.Value == Roles.Customer);
    }

    [Fact]
    public void GenerateToken_ShortSigningKey_ThrowsInvalidOperationException()
    {
        var options = Options.Create(new JwtOptions
        {
            SigningKey = "too-short"
        });

        var service = new JwtTokenService(options);

        Assert.Throws<InvalidOperationException>(() =>
            service.GenerateToken(Guid.NewGuid(), "a@b.com", Roles.Admin, null));
    }

    [Fact]
    public void CurrentUser_CustomerCanAccessOwnAccount_ButNotAnotherCustomersAccount()
    {
        var myCustomerId = Guid.NewGuid();
        var otherCustomerId = Guid.NewGuid();

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, myCustomerId.ToString("D")),
                    new Claim(ClaimTypes.Role, Roles.Customer),
                    new Claim(MiniBankClaimTypes.CustomerId, myCustomerId.ToString("D"))
                ],
                "TestAuth"))
        };

        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(httpContext);

        var currentUser = new CurrentUser(accessor);

        var ownAccount = new Account { Id = Guid.NewGuid(), CustomerId = myCustomerId, AccountNumber = "1000000001" };
        var otherAccount = new Account { Id = Guid.NewGuid(), CustomerId = otherCustomerId, AccountNumber = "1000000002" };

        currentUser.EnsureCanAccessCustomer(myCustomerId);
        currentUser.EnsureCanAccessAccount(ownAccount);

        var ex1 = Assert.Throws<DomainException>(() => currentUser.EnsureCanAccessCustomer(otherCustomerId));
        Assert.Equal(StatusCodes.Status403Forbidden, ex1.StatusCode);

        var ex2 = Assert.Throws<DomainException>(() => currentUser.EnsureCanAccessAccount(otherAccount));
        Assert.Equal(StatusCodes.Status403Forbidden, ex2.StatusCode);
    }

    [Fact]
    public void CurrentUser_AdminCanAccessAnyCustomerAndAccount()
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, DemoUserOptions.DemoAdminId.ToString("D")),
                    new Claim(ClaimTypes.Role, Roles.Admin)
                ],
                "TestAuth"))
        };

        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(httpContext);

        var currentUser = new CurrentUser(accessor);

        var otherAccount = new Account { Id = Guid.NewGuid(), CustomerId = Guid.NewGuid(), AccountNumber = "1000000009" };

        currentUser.EnsureCanAccessCustomer(otherAccount.CustomerId);
        currentUser.EnsureCanAccessAccount(otherAccount);
    }
}
