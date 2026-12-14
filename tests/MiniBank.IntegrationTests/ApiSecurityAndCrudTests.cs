using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using MiniBank.Api.Common;
using MiniBank.Api.Data;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Features.Customers;
using MiniBank.Api.Features.Transfers;
using MiniBank.Api.Security;
using MiniBank.IntegrationTests.Infrastructure;

namespace MiniBank.IntegrationTests;

[Collection(MiniBankIntegrationCollection.Name)]
public sealed class ApiSecurityAndCrudTests : IAsyncLifetime
{
    private readonly MiniBankContainersFixture _containers;
    private MiniBankWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    public ApiSecurityAndCrudTests(MiniBankContainersFixture containers)
    {
        _containers = containers;
    }

    public Task InitializeAsync()
    {
        _factory = _containers.CreateFactory("api-crud", enableArtemis: false);
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task UnauthenticatedRequest_Returns401Unauthorized()
    {
        var response = await _client.GetAsync($"/api/v1/customers/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithInvalidCredentials_Returns401ProblemDetails()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("admin@minibank.local", "WrongPassword!"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(401, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(ErrorCodes.InvalidCredentials, doc.RootElement.GetProperty("errorCode").GetString());
        Assert.True(doc.RootElement.TryGetProperty("correlationId", out _));
    }

    [Fact]
    public async Task CustomerRole_CannotFreezeAccount_Gets403Forbidden()
    {
        var adminToken = await MiniBankContainersFixture.LoginAsync(
            _client,
            "admin@minibank.local",
            MiniBankContainersFixture.DemoAdminPassword);
        MiniBankContainersFixture.SetBearerToken(_client, adminToken.AccessToken);

        var customerResp = await _client.PostAsJsonAsync(
            "/api/v1/customers",
            new CreateCustomerRequest("Kofi Adjei", $"kofi-{Guid.NewGuid():N}@example.com", "+233241112233"));
        Assert.Equal(HttpStatusCode.Created, customerResp.StatusCode);
        var customer = await customerResp.Content.ReadFromJsonAsync<CustomerResponse>(MiniBankContainersFixture.JsonOptions);

        var accountResp = await _client.PostAsJsonAsync(
            "/api/v1/accounts",
            new OpenAccountRequest(customer!.Id, "GHS"));
        Assert.Equal(HttpStatusCode.Created, accountResp.StatusCode);
        var account = await accountResp.Content.ReadFromJsonAsync<AccountResponse>(MiniBankContainersFixture.JsonOptions);

        // Switch to Customer token
        var customerToken = await MiniBankContainersFixture.LoginAsync(
            _client,
            "customer@minibank.local",
            MiniBankContainersFixture.DemoCustomerPassword);
        MiniBankContainersFixture.SetBearerToken(_client, customerToken.AccessToken);

        // Customer tries Admin-only PATCH status -> 403
        var statusResp = await _client.PatchAsJsonAsync(
            $"/api/v1/accounts/{account!.AccountNumber}/status",
            new UpdateAccountStatusRequest(AccountStatus.FROZEN));
        Assert.Equal(HttpStatusCode.Forbidden, statusResp.StatusCode);

        // Customer tries reading another customer's account -> 403
        var otherAccountResp = await _client.GetAsync($"/api/v1/accounts/{account.AccountNumber}");
        Assert.Equal(HttpStatusCode.Forbidden, otherAccountResp.StatusCode);
    }

    [Fact]
    public async Task ValidationFailure_Returns400WithRfc7807ProblemDetailsShape()
    {
        var adminToken = await MiniBankContainersFixture.LoginAsync(
            _client,
            "admin@minibank.local",
            MiniBankContainersFixture.DemoAdminPassword);
        MiniBankContainersFixture.SetBearerToken(_client, adminToken.AccessToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transfers");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        request.Content = new StringContent(
            """{"sourceAccount":"123","targetAccount":"999","amount":"-10.123","currency":"BAD"}""",
            Encoding.UTF8,
            "application/json");

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(ErrorCodes.ValidationError, doc.RootElement.GetProperty("errorCode").GetString());
        Assert.True(doc.RootElement.TryGetProperty("errors", out _));
        Assert.True(doc.RootElement.TryGetProperty("correlationId", out _));
    }

    [Fact]
    public async Task DepositsWithdrawalsHistoryAndAdminStatusFreeze_WorkEndToEnd()
    {
        var adminToken = await MiniBankContainersFixture.LoginAsync(
            _client,
            "admin@minibank.local",
            MiniBankContainersFixture.DemoAdminPassword);
        MiniBankContainersFixture.SetBearerToken(_client, adminToken.AccessToken);

        // Create customer
        var customerResp = await _client.PostAsJsonAsync(
            "/api/v1/customers",
            new CreateCustomerRequest("Abena Osei", $"abena-{Guid.NewGuid():N}@example.com", "+233209876543"));
        Assert.Equal(HttpStatusCode.Created, customerResp.StatusCode);
        var customer = (await customerResp.Content.ReadFromJsonAsync<CustomerResponse>(MiniBankContainersFixture.JsonOptions))!;

        // Open account
        var openResp = await _client.PostAsJsonAsync(
            "/api/v1/accounts",
            new OpenAccountRequest(customer.Id, "GHS"));
        Assert.Equal(HttpStatusCode.Created, openResp.StatusCode);
        var account = (await openResp.Content.ReadFromJsonAsync<AccountResponse>(MiniBankContainersFixture.JsonOptions))!;
        Assert.Matches(@"^\d{10}$", account.AccountNumber);
        Assert.Equal(0.00m, account.Balance);

        // Deposit using string-encoded decimal amount (like in brief example)
        using var depositContent = new StringContent(
            """{"amount":"1500.50","narration":"Initial funding"}""",
            Encoding.UTF8,
            "application/json");
        var depositResp = await _client.PostAsync($"/api/v1/accounts/{account.AccountNumber}/deposits", depositContent);
        Assert.Equal(HttpStatusCode.Created, depositResp.StatusCode);

        // Withdraw 250.25
        var withdrawResp = await _client.PostAsJsonAsync(
            $"/api/v1/accounts/{account.AccountNumber}/withdrawals",
            new WithdrawalRequest(250.25m, "ATM cash"));
        Assert.Equal(HttpStatusCode.Created, withdrawResp.StatusCode);

        // Overdraft withdrawal fails with INSUFFICIENT_FUNDS
        var overdraftResp = await _client.PostAsJsonAsync(
            $"/api/v1/accounts/{account.AccountNumber}/withdrawals",
            new WithdrawalRequest(2000.00m, "Too much"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overdraftResp.StatusCode);
        var overdraftJson = await overdraftResp.Content.ReadAsStringAsync();
        Assert.Contains(ErrorCodes.InsufficientFunds, overdraftJson);

        // Verify balance is 1250.25
        var fetched = await _client.GetFromJsonAsync<AccountResponse>(
            $"/api/v1/accounts/{account.AccountNumber}",
            MiniBankContainersFixture.JsonOptions);
        Assert.Equal(1250.25m, fetched!.Balance);

        // Verify customer endpoint returns accounts
        var customerWithAccounts = await _client.GetFromJsonAsync<CustomerWithAccountsResponse>(
            $"/api/v1/customers/{customer.Id}",
            MiniBankContainersFixture.JsonOptions);
        Assert.Single(customerWithAccounts!.Accounts);

        // Verify paged history newest first (withdrawal before deposit)
        var history = await _client.GetFromJsonAsync<PagedResponse<TransactionResponse>>(
            $"/api/v1/accounts/{account.AccountNumber}/transactions?page=0&size=20",
            MiniBankContainersFixture.JsonOptions);
        Assert.NotNull(history);
        Assert.Equal(2, history!.TotalElements);
        Assert.Equal(TransferType.WITHDRAWAL, history.Items[0].Type);
        Assert.Equal(TransferType.DEPOSIT, history.Items[1].Type);

        // Admin freezes account
        var freezeResp = await _client.PatchAsJsonAsync(
            $"/api/v1/accounts/{account.AccountNumber}/status",
            new UpdateAccountStatusRequest(AccountStatus.FROZEN));
        Assert.Equal(HttpStatusCode.OK, freezeResp.StatusCode);
        var frozen = await freezeResp.Content.ReadFromJsonAsync<AccountResponse>(MiniBankContainersFixture.JsonOptions);
        Assert.Equal(AccountStatus.FROZEN, frozen!.Status);

        // Deposit on frozen account fails with ACCOUNT_NOT_ACTIVE
        var frozenDepositResp = await _client.PostAsJsonAsync(
            $"/api/v1/accounts/{account.AccountNumber}/deposits",
            new DepositRequest(10.00m, "Blocked"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, frozenDepositResp.StatusCode);
        Assert.Contains(ErrorCodes.AccountNotActive, await frozenDepositResp.Content.ReadAsStringAsync());

        // Health & metrics endpoints work
        var liveResp = await _client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, liveResp.StatusCode);

        var readyResp = await _client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyResp.StatusCode);

        var metricsResp = await _client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsResp.StatusCode);
    }

    [Fact]
    public async Task Version_IsPublicAndReportsVersionAndCommit()
    {
        var response = await _client.GetAsync("/version");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("version").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("commit").GetString()));
    }

    [Fact]
    public async Task LandingPage_IsPublicHtmlWithRepoLinkInNewTabAndBothDemoLogins()
    {
        var response = await _client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains(
            "<a href=\"https://github.com/dopewevmond/minibank\" target=\"_blank\" rel=\"noopener noreferrer\">",
            html);
        Assert.Contains("customer@minibank.local", html);
        Assert.Contains(MiniBankContainersFixture.DemoCustomerPassword, html);
        Assert.Contains("admin@minibank.local", html);
        Assert.Contains(MiniBankContainersFixture.DemoAdminPassword, html);
    }

    [Fact]
    public async Task LandingPage_HtmlEncodesConfiguredValues()
    {
        await using var factory = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting("DemoUsers:AdminPassword", "<script>alert(1)</script>&"));
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync("/");

        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;&amp;", html);
    }

    [Fact]
    public async Task OpenApiServerUrl_UsesHttpsWhenProxyForwardsHttps()
    {
        // In production Cloudflare terminates TLS and cloudflared forwards plain HTTP,
        // so the scheme the client used only arrives in X-Forwarded-Proto.
        await using var factory = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting("OpenApi:Enabled", "true"));
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/openapi/v1.json");
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var serverUrl = doc.RootElement.GetProperty("servers")[0].GetProperty("url").GetString();
        Assert.StartsWith("https://", serverUrl);
    }

    [Fact]
    public async Task CustomerCanOnlyAccessOwnSeededAccount()
    {
        // Ensure demo customer exists in DB
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
            await seeder.SeedDemoDataAsync();
        }

        var customerToken = await MiniBankContainersFixture.LoginAsync(
            _client,
            "customer@minibank.local",
            MiniBankContainersFixture.DemoCustomerPassword);
        MiniBankContainersFixture.SetBearerToken(_client, customerToken.AccessToken);

        var ownProfileResp = await _client.GetAsync($"/api/v1/customers/{DemoUserOptions.DemoCustomerId}");
        Assert.Equal(HttpStatusCode.OK, ownProfileResp.StatusCode);

        var ownAccountResp = await _client.GetAsync("/api/v1/accounts/1000000001");
        Assert.Equal(HttpStatusCode.OK, ownAccountResp.StatusCode);
    }

    [Fact]
    public async Task DuplicateCustomerEmail_Returns409Conflict_AndClosedAccountCannotBeReopened()
    {
        var adminToken = await MiniBankContainersFixture.LoginAsync(
            _client,
            "admin@minibank.local",
            MiniBankContainersFixture.DemoAdminPassword);
        MiniBankContainersFixture.SetBearerToken(_client, adminToken.AccessToken);

        var email = $"dup-{Guid.NewGuid():N}@example.com";
        var first = await _client.PostAsJsonAsync(
            "/api/v1/customers",
            new CreateCustomerRequest("Yaw Mensah", email, "+233201112222"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var customer = (await first.Content.ReadFromJsonAsync<CustomerResponse>(MiniBankContainersFixture.JsonOptions))!;

        var second = await _client.PostAsJsonAsync(
            "/api/v1/customers",
            new CreateCustomerRequest("Yaw Duplicate", email, "+233201112222"));
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains(ErrorCodes.DuplicateEmail, await second.Content.ReadAsStringAsync());

        var account = (await (await _client.PostAsJsonAsync("/api/v1/accounts", new OpenAccountRequest(customer.Id, "GHS")))
            .Content.ReadFromJsonAsync<AccountResponse>(MiniBankContainersFixture.JsonOptions))!;

        // Close account, then attempt to reopen -> 422 INVALID_STATUS_TRANSITION
        var closeResp = await _client.PatchAsJsonAsync(
            $"/api/v1/accounts/{account.AccountNumber}/status",
            new UpdateAccountStatusRequest(AccountStatus.CLOSED));
        Assert.Equal(HttpStatusCode.OK, closeResp.StatusCode);

        var reopenResp = await _client.PatchAsJsonAsync(
            $"/api/v1/accounts/{account.AccountNumber}/status",
            new UpdateAccountStatusRequest(AccountStatus.ACTIVE));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reopenResp.StatusCode);
        Assert.Contains(ErrorCodes.InvalidStatusTransition, await reopenResp.Content.ReadAsStringAsync());
    }
}
