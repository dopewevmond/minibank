using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MiniBank.Api.Data;
using MiniBank.Api.Security;
using Testcontainers.PostgreSql;

namespace MiniBank.IntegrationTests.Infrastructure;

public sealed class MiniBankContainersFixture : IAsyncLifetime
{
    public const string ArtemisUser = "artemis";
    public const string ArtemisPassword = "test-artemis-password";
    public const string JwtSigningKey = "integration-test-jwt-signing-key-at-least-32-chars";
    public const string DemoCustomerPassword = "TestCustomerPass123!";
    public const string DemoAdminPassword = "TestAdminPass123!";

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgreSqlContainer _postgresContainer;
    private readonly IContainer _artemisContainer;

    public MiniBankContainersFixture()
    {
        _postgresContainer = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("minibank_test")
            .WithUsername("minibank")
            .WithPassword("minibank_test_pw")
            .Build();

        var testBrokerXml = BuildTestBrokerXml();

        _artemisContainer = new ContainerBuilder("apache/activemq-artemis:latest-alpine")
            .WithEnvironment("ARTEMIS_USER", ArtemisUser)
            .WithEnvironment("ARTEMIS_PASSWORD", ArtemisPassword)
            .WithEnvironment("ANONYMOUS_LOGIN", "false")
            .WithPortBinding(5672, true)
            .WithPortBinding(8161, true)
            .WithResourceMapping(
                Encoding.UTF8.GetBytes(testBrokerXml),
                FilePath.Of("/var/lib/artemis-instance/etc-override/broker.xml"))
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("AMQ221007"))
            .Build();
    }

    public string PostgresConnectionString => _postgresContainer.GetConnectionString();

    public string ArtemisBrokerUri => $"amqp://{_artemisContainer.Hostname}:{_artemisContainer.GetMappedPublicPort(5672)}";

    public async Task InitializeAsync()
    {
        await Task.WhenAll(
            _postgresContainer.StartAsync(),
            _artemisContainer.StartAsync());

        var options = new DbContextOptionsBuilder<BankDbContext>()
            .UseNpgsql(PostgresConnectionString)
            .Options;

        await using var dbContext = new BankDbContext(options);
        await dbContext.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _artemisContainer.DisposeAsync();
        await _postgresContainer.DisposeAsync();
    }

    public MiniBankWebApplicationFactory CreateFactory(
        string clientIdSuffix,
        bool enableArtemis = true,
        string? transferQueueName = null,
        Action<IServiceCollection>? configureServices = null)
    {
        return new MiniBankWebApplicationFactory(
            PostgresConnectionString,
            ArtemisBrokerUri,
            $"minibank-test-{clientIdSuffix}-{Guid.NewGuid():N}",
            enableArtemis,
            transferQueueName ?? "bank.transfers.requested",
            configureServices);
    }

    public static async Task<TokenResult> LoginAsync(HttpClient client, string email, string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(email, password));
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<TokenResult>(JsonOptions);
        return token ?? throw new InvalidOperationException("Failed to deserialize login token.");
    }

    /// <summary>
    /// Waits until /health/ready passes. With Artemis enabled that includes every durable topic
    /// subscription being registered, so no transfer event published afterwards can be missed
    /// (a topic only delivers to subscriptions that already exist).
    /// </summary>
    public static async Task WaitUntilReadyAsync(HttpClient client, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (true)
        {
            using var response = await client.GetAsync("/health/ready");
            if (response.IsSuccessStatusCode)
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    $"/health/ready did not pass within {timeout}: {await response.Content.ReadAsStringAsync()}");
            }

            await Task.Delay(100);
        }
    }

    public static void SetBearerToken(HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private static string BuildTestBrokerXml() =>
        """
        <?xml version='1.0'?>
        <configuration xmlns="urn:activemq"
                       xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                       xsi:schemaLocation="urn:activemq /schema/artemis-configuration.xsd">
          <core xmlns="urn:activemq:core"
                xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                xsi:schemaLocation="urn:activemq:core ">
            <name>minibank-test-artemis</name>
            <persistence-enabled>false</persistence-enabled>
            <max-redelivery-records>-1</max-redelivery-records>
            <acceptors>
              <acceptor name="amqp">tcp://0.0.0.0:5672?protocols=AMQP;amqpCredits=1000;amqpLowCredits=300;amqpDuplicateDetection=true</acceptor>
            </acceptors>
            <security-settings>
              <security-setting match="#">
                <permission type="createNonDurableQueue" roles="amq"/>
                <permission type="deleteNonDurableQueue" roles="amq"/>
                <permission type="createDurableQueue" roles="amq"/>
                <permission type="deleteDurableQueue" roles="amq"/>
                <permission type="createAddress" roles="amq"/>
                <permission type="deleteAddress" roles="amq"/>
                <permission type="consume" roles="amq"/>
                <permission type="browse" roles="amq"/>
                <permission type="send" roles="amq"/>
                <permission type="manage" roles="amq"/>
              </security-setting>
            </security-settings>
            <address-settings>
              <address-setting match="bank.#">
                <dead-letter-address>DLQ</dead-letter-address>
                <expiry-address>ExpiryQueue</expiry-address>
                <max-delivery-attempts>3</max-delivery-attempts>
                <redelivery-delay>200</redelivery-delay>
                <redelivery-delay-multiplier>2</redelivery-delay-multiplier>
                <max-redelivery-delay>2000</max-redelivery-delay>
                <auto-create-queues>true</auto-create-queues>
                <auto-create-addresses>true</auto-create-addresses>
              </address-setting>
              <address-setting match="#">
                <dead-letter-address>DLQ</dead-letter-address>
                <expiry-address>ExpiryQueue</expiry-address>
                <max-delivery-attempts>3</max-delivery-attempts>
                <redelivery-delay>200</redelivery-delay>
                <redelivery-delay-multiplier>2</redelivery-delay-multiplier>
                <auto-create-queues>true</auto-create-queues>
                <auto-create-addresses>true</auto-create-addresses>
              </address-setting>
            </address-settings>
            <addresses>
              <address name="DLQ">
                <anycast>
                  <queue name="DLQ"/>
                </anycast>
              </address>
              <address name="ExpiryQueue">
                <anycast>
                  <queue name="ExpiryQueue"/>
                </anycast>
              </address>
              <address name="bank.transfers.requested">
                <anycast>
                  <queue name="bank.transfers.requested"/>
                </anycast>
              </address>
              <address name="bank.transfers.events">
                <multicast/>
              </address>
            </addresses>
          </core>
        </configuration>
        """;
}

public sealed class MiniBankWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _brokerUri;
    private readonly string _clientId;
    private readonly bool _enableArtemis;
    private readonly string _transferQueueName;
    private readonly Action<IServiceCollection>? _configureServices;

    public MiniBankWebApplicationFactory(
        string connectionString,
        string brokerUri,
        string clientId,
        bool enableArtemis,
        string transferQueueName,
        Action<IServiceCollection>? configureServices)
    {
        _connectionString = connectionString;
        _brokerUri = brokerUri;
        _clientId = clientId;
        _enableArtemis = enableArtemis;
        _transferQueueName = transferQueueName;
        _configureServices = configureServices;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);
        builder.UseSetting("Artemis:Enabled", _enableArtemis.ToString());
        builder.UseSetting("Artemis:BrokerUri", _brokerUri);
        builder.UseSetting("Artemis:Username", MiniBankContainersFixture.ArtemisUser);
        builder.UseSetting("Artemis:Password", MiniBankContainersFixture.ArtemisPassword);
        builder.UseSetting("Artemis:ClientId", _clientId);
        builder.UseSetting("Artemis:TransferRequestedQueue", _transferQueueName);
        builder.UseSetting("Artemis:ConsumerReceiveTimeoutMs", "200");
        builder.UseSetting("Jwt:Issuer", "MiniBank");
        builder.UseSetting("Jwt:Audience", "MiniBank.Api");
        builder.UseSetting("Jwt:SigningKey", MiniBankContainersFixture.JwtSigningKey);
        builder.UseSetting("Jwt:ExpiryMinutes", "60");
        builder.UseSetting("DemoUsers:CustomerEmail", "customer@minibank.local");
        builder.UseSetting("DemoUsers:CustomerPassword", MiniBankContainersFixture.DemoCustomerPassword);
        builder.UseSetting("DemoUsers:AdminEmail", "admin@minibank.local");
        builder.UseSetting("DemoUsers:AdminPassword", MiniBankContainersFixture.DemoAdminPassword);

        if (_configureServices is not null)
        {
            builder.ConfigureServices(_configureServices);
        }
    }
}

[CollectionDefinition(Name)]
public sealed class MiniBankIntegrationCollection : ICollectionFixture<MiniBankContainersFixture>
{
    public const string Name = "MiniBankIntegration";
}
