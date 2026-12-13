using System.Net;
using System.Net.Http.Json;
using Apache.NMS;
using Apache.NMS.AMQP;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Features.Customers;
using MiniBank.Api.Features.Transfers;
using MiniBank.IntegrationTests.Infrastructure;

namespace MiniBank.IntegrationTests;

[Collection(MiniBankIntegrationCollection.Name)]
public sealed class TransferDlqFailurePathTests
{
    private readonly MiniBankContainersFixture _containers;

    public TransferDlqFailurePathTests(MiniBankContainersFixture containers)
    {
        _containers = containers;
    }

    [Fact]
    public async Task ProcessorThrowsTechnicalError_Redelivers3TimesRoutesToDlqAndLeavesTransferPending()
    {
        var attemptCounter = new ThrowingTransferExecutionService();

        await using var factory = _containers.CreateFactory(
            "dlq-failure",
            enableArtemis: true,
            transferQueueName: $"bank.transfers.requested.dlq.{Guid.NewGuid():N}",
            configureServices: services =>
            {
                services.RemoveAll<ITransferExecutionService>();
                services.AddSingleton<ITransferExecutionService>(attemptCounter);
            });

        using var client = factory.CreateClient();
        var adminToken = await MiniBankContainersFixture.LoginAsync(
            client,
            "admin@minibank.local",
            MiniBankContainersFixture.DemoAdminPassword);
        MiniBankContainersFixture.SetBearerToken(client, adminToken.AccessToken);

        // Create customer + 2 accounts
        var customerResp = await client.PostAsJsonAsync(
            "/api/v1/customers",
            new CreateCustomerRequest("DLQ Customer", $"dlq-{Guid.NewGuid():N}@example.com", "+233249998877"));
        customerResp.EnsureSuccessStatusCode();
        var customer = (await customerResp.Content.ReadFromJsonAsync<CustomerResponse>(MiniBankContainersFixture.JsonOptions))!;

        var source = (await (await client.PostAsJsonAsync("/api/v1/accounts", new OpenAccountRequest(customer.Id, "GHS")))
            .Content.ReadFromJsonAsync<AccountResponse>(MiniBankContainersFixture.JsonOptions))!;
        var target = (await (await client.PostAsJsonAsync("/api/v1/accounts", new OpenAccountRequest(customer.Id, "GHS")))
            .Content.ReadFromJsonAsync<AccountResponse>(MiniBankContainersFixture.JsonOptions))!;

        await client.PostAsJsonAsync(
            $"/api/v1/accounts/{source.AccountNumber}/deposits",
            new DepositRequest(500.00m, "Fund"));

        // Submit transfer
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transfers");
        req.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        req.Content = JsonContent.Create(
            new CreateTransferRequest(source.AccountNumber, target.AccountNumber, 100.00m, "GHS", "DLQ test"));

        var postResp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
        var created = (await postResp.Content.ReadFromJsonAsync<CreateTransferResponse>(MiniBankContainersFixture.JsonOptions))!;

        // Wait for 3 delivery attempts (initial + 2 redeliveries = 3 total attempts)
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (attemptCounter.Attempts < 3 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(150);
        }

        Assert.Equal(3, attemptCounter.Attempts);

        // Verify the message landed on DLQ
        var dlqPayload = ReadMatchingMessageFromDlq(
            _containers.ArtemisBrokerUri,
            MiniBankContainersFixture.ArtemisUser,
            MiniBankContainersFixture.ArtemisPassword,
            created.Reference,
            TimeSpan.FromSeconds(10));

        Assert.NotNull(dlqPayload);
        Assert.Contains(created.Reference, dlqPayload);

        // Transfer must remain PENDING in PostgreSQL
        var status = await client.GetFromJsonAsync<TransferStatusResponse>(
            $"/api/v1/transfers/{created.Reference}",
            MiniBankContainersFixture.JsonOptions);
        Assert.NotNull(status);
        Assert.Equal(TransferStatus.PENDING, status!.Status);
    }

    private static string? ReadMatchingMessageFromDlq(
        string brokerUri,
        string username,
        string password,
        string expectedReference,
        TimeSpan timeout)
    {
        var factory = new NmsConnectionFactory(brokerUri);
        using var connection = factory.CreateConnection(username, password);
        connection.Start();
        using var session = connection.CreateSession(AcknowledgementMode.AutoAcknowledge);
        var dlq = session.GetQueue("DLQ");
        using var consumer = session.CreateConsumer(dlq);

        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var msg = consumer.Receive(TimeSpan.FromMilliseconds(500));
            if (msg is ITextMessage textMessage && textMessage.Text.Contains(expectedReference, StringComparison.Ordinal))
            {
                return textMessage.Text;
            }
        }

        return null;
    }

    private sealed class ThrowingTransferExecutionService : ITransferExecutionService
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public Task<TransferExecutionOutcome> ProcessTransferAsync(Guid transferId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            throw new InvalidOperationException("Simulated transient database outage.");
        }
    }
}
