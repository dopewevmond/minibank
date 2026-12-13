using Apache.NMS;
using Apache.NMS.AMQP;
using Microsoft.Extensions.Options;

namespace MiniBank.Api.Messaging;

public interface INmsConnectionManager : IDisposable
{
    bool IsEnabled { get; }

    bool IsConnected { get; }

    Task<IConnection> GetStartedConnectionAsync(CancellationToken cancellationToken);
}

public sealed class NmsConnectionManager : INmsConnectionManager
{
    private readonly ArtemisOptions _options;
    private readonly ILogger<NmsConnectionManager> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IConnection? _connection;
    private bool _disposed;

    public NmsConnectionManager(
        IOptions<ArtemisOptions> options,
        ILogger<NmsConnectionManager> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public bool IsEnabled => _options.Enabled;

    public bool IsConnected => _connection is { IsStarted: true };

    public async Task<IConnection> GetStartedConnectionAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_options.Enabled)
        {
            throw new InvalidOperationException("Artemis messaging is disabled in configuration.");
        }

        if (_connection is { IsStarted: true })
        {
            return _connection;
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsStarted: true })
            {
                return _connection;
            }

            if (_connection is not null)
            {
                try
                {
                    _connection.Dispose();
                }
                catch
                {
                    // Best-effort cleanup of stale connection
                }

                _connection = null;
            }

            var factory = new NmsConnectionFactory(_options.BrokerUri);
            var connection = string.IsNullOrEmpty(_options.Username)
                ? factory.CreateConnection()
                : factory.CreateConnection(_options.Username, _options.Password);

            connection.ClientId = _options.ClientId;
            connection.ExceptionListener += ex =>
            {
                _logger.LogError(ex, "NMS AMQP connection exception received from broker");
            };

            connection.Start();
            _connection = connection;

            _logger.LogInformation(
                "Connected to ActiveMQ Artemis broker at {BrokerUri} with ClientId {ClientId}",
                _options.BrokerUri,
                _options.ClientId);

            return _connection;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _connection?.Stop();
            _connection?.Close();
            _connection?.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while closing NMS AMQP connection");
        }
        finally
        {
            _lock.Dispose();
        }
    }
}

public sealed class NmsConnectionHostedService : IHostedService
{
    private readonly INmsConnectionManager _connectionManager;
    private readonly ILogger<NmsConnectionHostedService> _logger;

    public NmsConnectionHostedService(
        INmsConnectionManager connectionManager,
        ILogger<NmsConnectionHostedService> logger)
    {
        _connectionManager = connectionManager;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_connectionManager.IsEnabled)
        {
            _logger.LogInformation("Artemis messaging is disabled; skipping broker startup connection");
            return;
        }

        const int maxAttempts = 5;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await _connectionManager.GetStartedConnectionAsync(cancellationToken);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex,
                    "Attempt {Attempt}/{MaxAttempts} to connect to ActiveMQ Artemis failed; retrying",
                    attempt,
                    maxAttempts);
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Initial connection to ActiveMQ Artemis failed; consumers will retry in background");
                return;
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _connectionManager.Dispose();
        return Task.CompletedTask;
    }
}
