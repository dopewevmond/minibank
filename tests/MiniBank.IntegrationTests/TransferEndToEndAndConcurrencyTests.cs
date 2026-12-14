using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MiniBank.Api.Common;
using MiniBank.Api.Data;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Features.Customers;
using MiniBank.Api.Features.Transfers;
using MiniBank.Api.Messaging;
using MiniBank.IntegrationTests.Infrastructure;

namespace MiniBank.IntegrationTests;

[Collection(MiniBankIntegrationCollection.Name)]
public sealed class TransferEndToEndAndConcurrencyTests : IAsyncLifetime
{
    private readonly MiniBankContainersFixture _containers;
    private MiniBankWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    public TransferEndToEndAndConcurrencyTests(MiniBankContainersFixture containers)
    {
        _containers = containers;
    }

    public async Task InitializeAsync()
    {
        _factory = _containers.CreateFactory(
            "e2e",
            enableArtemis: true,
            transferQueueName: $"bank.transfers.requested.e2e.{Guid.NewGuid():N}");
        _client = _factory.CreateClient();

        var adminToken = await MiniBankContainersFixture.LoginAsync(
            _client,
            "admin@minibank.local",
            MiniBankContainersFixture.DemoAdminPassword);
        MiniBankContainersFixture.SetBearerToken(_client, adminToken.AccessToken);

        // Transfer events go to a topic, which only delivers to subscriptions that already exist.
        // Each test's host subscribes under a new client ID, so wait until it has (readiness
        // includes the durable subscriptions) instead of guessing with a fixed delay.
        await MiniBankContainersFixture.WaitUntilReadyAsync(_client, TimeSpan.FromSeconds(30));
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task EndToEndTransfer_QueuesProcessesUpdatesBalancesAndWritesAuditEvent()
    {
        var (source, target) = await CreateFundedAccountPairAsync(1000.00m, 200.00m);

        var idempotencyKey = Guid.NewGuid().ToString("D");
        var correlationId = $"corr-{Guid.NewGuid():N}";

        // First POST -> 202 Accepted PENDING
        var firstResp = await SendTransferRequestAsync(
            source.AccountNumber,
            target.AccountNumber,
            250.00m,
            "GHS",
            "Rent",
            idempotencyKey,
            correlationId);

        Assert.Equal(HttpStatusCode.Accepted, firstResp.StatusCode);
        var created = (await firstResp.Content.ReadFromJsonAsync<CreateTransferResponse>(MiniBankContainersFixture.JsonOptions))!;
        Assert.Equal(TransferStatus.PENDING, created.Status);
        Assert.StartsWith("TRF-", created.Reference);

        // Duplicate POST with same Idempotency-Key -> returns same reference, does not double-debit
        var duplicateResp = await SendTransferRequestAsync(
            source.AccountNumber,
            target.AccountNumber,
            250.00m,
            "GHS",
            "Rent",
            idempotencyKey,
            correlationId);

        Assert.Equal(HttpStatusCode.Accepted, duplicateResp.StatusCode);
        var duplicate = (await duplicateResp.Content.ReadFromJsonAsync<CreateTransferResponse>(MiniBankContainersFixture.JsonOptions))!;
        Assert.Equal(created.Reference, duplicate.Reference);

        // Poll until COMPLETED
        var settled = await PollUntilTerminalAsync(created.Reference, TimeSpan.FromSeconds(15));
        Assert.Equal(TransferStatus.COMPLETED, settled.Status);
        Assert.NotNull(settled.ProcessedAt);

        // Verify updated balances
        var sourceAfter = (await _client.GetFromJsonAsync<AccountResponse>(
            $"/api/v1/accounts/{source.AccountNumber}",
            MiniBankContainersFixture.JsonOptions))!;
        var targetAfter = (await _client.GetFromJsonAsync<AccountResponse>(
            $"/api/v1/accounts/{target.AccountNumber}",
            MiniBankContainersFixture.JsonOptions))!;

        Assert.Equal(750.00m, sourceAfter.Balance);
        Assert.Equal(450.00m, targetAfter.Balance);

        // Poll for AuditConsumer to write audit_events row
        var auditEvent = await PollForAuditEventAsync(settled.Id, MessageTypes.TransferCompleted, TimeSpan.FromSeconds(10));
        Assert.NotNull(auditEvent);
        Assert.Equal(correlationId, auditEvent!.CorrelationId);
        Assert.Contains(SensitiveDataMasker.MaskAccountNumber(target.AccountNumber), auditEvent.Payload);
        Assert.DoesNotContain(target.AccountNumber, auditEvent.Payload);
    }

    [Fact]
    public async Task BusinessFailure_InsufficientFunds_MarksTransferFailedAndWritesAuditEvent()
    {
        var (source, target) = await CreateFundedAccountPairAsync(100.00m, 50.00m);

        var resp = await SendTransferRequestAsync(
            source.AccountNumber,
            target.AccountNumber,
            500.00m,
            "GHS",
            "Overdraft attempt",
            Guid.NewGuid().ToString("D"),
            $"corr-fail-{Guid.NewGuid():N}");

        Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
        var created = (await resp.Content.ReadFromJsonAsync<CreateTransferResponse>(MiniBankContainersFixture.JsonOptions))!;

        var settled = await PollUntilTerminalAsync(created.Reference, TimeSpan.FromSeconds(15));
        Assert.Equal(TransferStatus.FAILED, settled.Status);
        Assert.Equal(ErrorCodes.InsufficientFunds, settled.FailureCode);

        // Balances remain unchanged
        var sourceAfter = (await _client.GetFromJsonAsync<AccountResponse>(
            $"/api/v1/accounts/{source.AccountNumber}",
            MiniBankContainersFixture.JsonOptions))!;
        var targetAfter = (await _client.GetFromJsonAsync<AccountResponse>(
            $"/api/v1/accounts/{target.AccountNumber}",
            MiniBankContainersFixture.JsonOptions))!;

        Assert.Equal(100.00m, sourceAfter.Balance);
        Assert.Equal(50.00m, targetAfter.Balance);

        var auditEvent = await PollForAuditEventAsync(settled.Id, MessageTypes.TransferFailed, TimeSpan.FromSeconds(10));
        Assert.NotNull(auditEvent);
        Assert.Contains(ErrorCodes.InsufficientFunds, auditEvent!.Payload);
    }

    [Fact]
    public async Task TransferGuardrails_SameAccountCurrencyMismatchInactiveAndMissingIdempotencyKey()
    {
        var (sourceGhs, targetGhs) = await CreateFundedAccountPairAsync(6000.00m, 0.00m);

        var customerResp = await _client.PostAsJsonAsync(
            "/api/v1/customers",
            new CreateCustomerRequest("FX Customer", $"fx-{Guid.NewGuid():N}@example.com", "+233240009999"));
        var customer = (await customerResp.Content.ReadFromJsonAsync<CustomerResponse>(MiniBankContainersFixture.JsonOptions))!;
        var targetNgn = (await (await _client.PostAsJsonAsync("/api/v1/accounts", new OpenAccountRequest(customer.Id, "NGN")))
            .Content.ReadFromJsonAsync<AccountResponse>(MiniBankContainersFixture.JsonOptions))!;

        // Missing Idempotency-Key -> 400
        var missingKeyResp = await _client.PostAsJsonAsync(
            "/api/v1/transfers",
            new CreateTransferRequest(sourceGhs.AccountNumber, targetGhs.AccountNumber, 10.00m, "GHS", null));
        Assert.Equal(HttpStatusCode.BadRequest, missingKeyResp.StatusCode);
        Assert.Contains(ErrorCodes.MissingIdempotencyKey, await missingKeyResp.Content.ReadAsStringAsync());

        // Same account -> 422 SAME_ACCOUNT
        var sameResp = await SendTransferRequestAsync(
            sourceGhs.AccountNumber,
            sourceGhs.AccountNumber,
            10.00m,
            "GHS",
            "Self",
            Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sameResp.StatusCode);
        Assert.Contains(ErrorCodes.SameAccount, await sameResp.Content.ReadAsStringAsync());

        // Currency mismatch -> 422 CURRENCY_MISMATCH
        var fxResp = await SendTransferRequestAsync(
            sourceGhs.AccountNumber,
            targetNgn.AccountNumber,
            10.00m,
            "GHS",
            "Cross currency",
            Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, fxResp.StatusCode);
        Assert.Contains(ErrorCodes.CurrencyMismatch, await fxResp.Content.ReadAsStringAsync());

        // Daily limit exceeded (> 5000.00) -> settles as FAILED with DAILY_LIMIT_EXCEEDED
        var limitResp = await SendTransferRequestAsync(
            sourceGhs.AccountNumber,
            targetGhs.AccountNumber,
            5000.01m,
            "GHS",
            "Over daily cap",
            Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"));
        Assert.Equal(HttpStatusCode.Accepted, limitResp.StatusCode);
        var limitTransfer = (await limitResp.Content.ReadFromJsonAsync<CreateTransferResponse>(MiniBankContainersFixture.JsonOptions))!;
        var limitSettled = await PollUntilTerminalAsync(limitTransfer.Reference, TimeSpan.FromSeconds(15));
        Assert.Equal(TransferStatus.FAILED, limitSettled.Status);
        Assert.Equal(ErrorCodes.DailyLimitExceeded, limitSettled.FailureCode);

        // Idempotent consumer guard: reprocessing an already-settled transfer returns AlreadyHandled
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var exec = scope.ServiceProvider.GetRequiredService<ITransferExecutionService>();
            var outcome = await exec.ProcessTransferAsync(limitSettled.Id, CancellationToken.None);
            Assert.Equal(TransferExecutionOutcomeKind.AlreadyHandled, outcome.Kind);
        }

        // Freeze target and verify ACCOUNT_NOT_ACTIVE
        var freezeResp = await _client.PatchAsJsonAsync(
            $"/api/v1/accounts/{targetGhs.AccountNumber}/status",
            new UpdateAccountStatusRequest(AccountStatus.FROZEN));
        Assert.Equal(HttpStatusCode.OK, freezeResp.StatusCode);

        var frozenResp = await SendTransferRequestAsync(
            sourceGhs.AccountNumber,
            targetGhs.AccountNumber,
            10.00m,
            "GHS",
            "To frozen",
            Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, frozenResp.StatusCode);
        Assert.Contains(ErrorCodes.AccountNotActive, await frozenResp.Content.ReadAsStringAsync());

        // Health ready check with live PostgreSQL + Artemis both connected
        var readyResp = await _client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyResp.StatusCode);
        var readyJson = await readyResp.Content.ReadAsStringAsync();
        Assert.Contains("postgresql", readyJson);
        Assert.Contains("artemis", readyJson);
    }

    [Fact]
    public async Task Concurrency_50ParallelTransfers_PreservesTotalMoneyAndNeverGoesNegative()
    {
        const decimal initialSourceBalance = 1000.00m;
        const decimal initialTargetBalance = 0.00m;
        const decimal transferAmount = 50.00m;
        const int parallelTransfers = 50;

        var (source, target) = await CreateFundedAccountPairAsync(initialSourceBalance, initialTargetBalance);

        // Fire 50 concurrent POST /api/v1/transfers requests via Task.WhenAll
        var requestTasks = Enumerable.Range(0, parallelTransfers).Select(async i =>
        {
            var resp = await SendTransferRequestAsync(
                source.AccountNumber,
                target.AccountNumber,
                transferAmount,
                "GHS",
                $"Parallel #{i}",
                Guid.NewGuid().ToString("D"),
                $"corr-conc-{i}-{Guid.NewGuid():N}");
            Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
            var body = await resp.Content.ReadFromJsonAsync<CreateTransferResponse>(MiniBankContainersFixture.JsonOptions);
            return body!.Reference;
        });

        var references = await Task.WhenAll(requestTasks);

        // Wait until all 50 transfers settle
        var settledResults = new List<TransferStatusResponse>(parallelTransfers);
        foreach (var reference in references)
        {
            settledResults.Add(await PollUntilTerminalAsync(reference, TimeSpan.FromSeconds(30)));
        }

        var completedCount = settledResults.Count(r => r.Status == TransferStatus.COMPLETED);
        var failedCount = settledResults.Count(r => r.Status == TransferStatus.FAILED);

        Assert.Equal(20, completedCount);
        Assert.Equal(30, failedCount);
        Assert.All(
            settledResults.Where(r => r.Status == TransferStatus.FAILED),
            r => Assert.Equal(ErrorCodes.InsufficientFunds, r.FailureCode));

        var sourceAfter = (await _client.GetFromJsonAsync<AccountResponse>(
            $"/api/v1/accounts/{source.AccountNumber}",
            MiniBankContainersFixture.JsonOptions))!;
        var targetAfter = (await _client.GetFromJsonAsync<AccountResponse>(
            $"/api/v1/accounts/{target.AccountNumber}",
            MiniBankContainersFixture.JsonOptions))!;

        Assert.True(sourceAfter.Balance >= 0.00m);
        Assert.Equal(0.00m, sourceAfter.Balance);
        Assert.Equal(1000.00m, targetAfter.Balance);
        Assert.Equal(initialSourceBalance + initialTargetBalance, sourceAfter.Balance + targetAfter.Balance);
    }

    private async Task<(AccountResponse Source, AccountResponse Target)> CreateFundedAccountPairAsync(
        decimal sourceInitialBalance,
        decimal targetInitialBalance)
    {
        var customerResp = await _client.PostAsJsonAsync(
            "/api/v1/customers",
            new CreateCustomerRequest("Transfer Customer", $"trf-{Guid.NewGuid():N}@example.com", "+233245556677"));
        customerResp.EnsureSuccessStatusCode();
        var customer = (await customerResp.Content.ReadFromJsonAsync<CustomerResponse>(MiniBankContainersFixture.JsonOptions))!;

        var sourceResp = await _client.PostAsJsonAsync("/api/v1/accounts", new OpenAccountRequest(customer.Id, "GHS"));
        sourceResp.EnsureSuccessStatusCode();
        var source = (await sourceResp.Content.ReadFromJsonAsync<AccountResponse>(MiniBankContainersFixture.JsonOptions))!;

        var targetResp = await _client.PostAsJsonAsync("/api/v1/accounts", new OpenAccountRequest(customer.Id, "GHS"));
        targetResp.EnsureSuccessStatusCode();
        var target = (await targetResp.Content.ReadFromJsonAsync<AccountResponse>(MiniBankContainersFixture.JsonOptions))!;

        if (sourceInitialBalance > 0m)
        {
            var dep = await _client.PostAsJsonAsync(
                $"/api/v1/accounts/{source.AccountNumber}/deposits",
                new DepositRequest(sourceInitialBalance, "Seed source"));
            dep.EnsureSuccessStatusCode();
        }

        if (targetInitialBalance > 0m)
        {
            var dep = await _client.PostAsJsonAsync(
                $"/api/v1/accounts/{target.AccountNumber}/deposits",
                new DepositRequest(targetInitialBalance, "Seed target"));
            dep.EnsureSuccessStatusCode();
        }

        return (source, target);
    }

    private Task<HttpResponseMessage> SendTransferRequestAsync(
        string sourceAccount,
        string targetAccount,
        decimal amount,
        string currency,
        string narration,
        string idempotencyKey,
        string correlationId)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transfers");
        req.Headers.Add("Idempotency-Key", idempotencyKey);
        req.Headers.Add(CorrelationIdContext.HeaderName, correlationId);
        req.Content = JsonContent.Create(
            new CreateTransferRequest(sourceAccount, targetAccount, amount, currency, narration));
        return _client.SendAsync(req);
    }

    private async Task<TransferStatusResponse> PollUntilTerminalAsync(string reference, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var status = await _client.GetFromJsonAsync<TransferStatusResponse>(
                $"/api/v1/transfers/{reference}",
                MiniBankContainersFixture.JsonOptions);

            if (status is not null && status.Status != TransferStatus.PENDING)
            {
                return status;
            }

            await Task.Delay(150);
        }

        throw new TimeoutException($"Transfer {reference} did not reach terminal status within {timeout}.");
    }

    private async Task<AuditEvent?> PollForAuditEventAsync(Guid entityId, string eventType, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BankDbContext>();
            var audit = await db.AuditEvents
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.EntityId == entityId && e.EventType == eventType);

            if (audit is not null)
            {
                return audit;
            }

            await Task.Delay(150);
        }

        return null;
    }
}
