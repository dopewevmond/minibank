using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MiniBank.Api.Common;

namespace MiniBank.Api.Security;

public sealed record LoginRequest(string Email, string Password);

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(256);

        RuleFor(x => x.Password)
            .NotEmpty()
            .MaximumLength(256);
    }
}

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly DemoUserOptions _demoUsers;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly IValidator<LoginRequest> _validator;
    private readonly ILogger<AuthController> _logger;

    public AuthController(
        IOptions<DemoUserOptions> demoUsers,
        IJwtTokenService jwtTokenService,
        IValidator<LoginRequest> validator,
        ILogger<AuthController> logger)
    {
        _demoUsers = demoUsers.Value;
        _jwtTokenService = jwtTokenService;
        _validator = validator;
        _logger = logger;
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(TokenResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<TokenResult>> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        await _validator.ValidateAndThrowAsync(request, cancellationToken);

        var normalizedEmail = request.Email.Trim();

        if (!string.IsNullOrEmpty(_demoUsers.CustomerPassword) &&
            string.Equals(normalizedEmail, _demoUsers.CustomerEmail, StringComparison.OrdinalIgnoreCase) &&
            FixedTimeEquals(request.Password, _demoUsers.CustomerPassword))
        {
            _logger.LogInformation("Authenticated demo customer user {UserId}", DemoUserOptions.DemoCustomerId);
            return Ok(_jwtTokenService.GenerateToken(
                DemoUserOptions.DemoCustomerId,
                _demoUsers.CustomerEmail,
                Roles.Customer,
                DemoUserOptions.DemoCustomerId));
        }

        if (!string.IsNullOrEmpty(_demoUsers.AdminPassword) &&
            string.Equals(normalizedEmail, _demoUsers.AdminEmail, StringComparison.OrdinalIgnoreCase) &&
            FixedTimeEquals(request.Password, _demoUsers.AdminPassword))
        {
            _logger.LogInformation("Authenticated demo admin user {UserId}", DemoUserOptions.DemoAdminId);
            return Ok(_jwtTokenService.GenerateToken(
                DemoUserOptions.DemoAdminId,
                _demoUsers.AdminEmail,
                Roles.Admin,
                null));
        }

        _logger.LogWarning("Failed authentication attempt");
        throw DomainException.Unauthorized(ErrorCodes.InvalidCredentials, "Invalid email or password.");
    }

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }
}
