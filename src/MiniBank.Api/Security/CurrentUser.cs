using System.Security.Claims;
using MiniBank.Api.Common;
using MiniBank.Api.Features.Accounts;

namespace MiniBank.Api.Security;

public interface ICurrentUser
{
    bool IsAuthenticated { get; }

    bool IsAdmin { get; }

    Guid? CustomerId { get; }

    string? Subject { get; }

    void EnsureCanAccessCustomer(Guid customerId);

    void EnsureCanAccessAccount(Account account);
}

public sealed class CurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public CurrentUser(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    private ClaimsPrincipal? Principal => _httpContextAccessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated ?? false;

    public bool IsAdmin => Principal?.IsInRole(Roles.Admin) ?? false;

    public string? Subject => Principal?.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? Principal?.FindFirstValue("sub");

    public Guid? CustomerId
    {
        get
        {
            var raw = Principal?.FindFirstValue(MiniBankClaimTypes.CustomerId);
            return Guid.TryParse(raw, out var id) ? id : null;
        }
    }

    public void EnsureCanAccessCustomer(Guid customerId)
    {
        if (IsAdmin)
        {
            return;
        }

        if (CustomerId != customerId)
        {
            throw DomainException.Forbidden("You can only access your own customer profile.");
        }
    }

    public void EnsureCanAccessAccount(Account account)
    {
        if (IsAdmin)
        {
            return;
        }

        if (CustomerId != account.CustomerId)
        {
            throw DomainException.Forbidden("You can only access or transact on your own accounts.");
        }
    }
}
