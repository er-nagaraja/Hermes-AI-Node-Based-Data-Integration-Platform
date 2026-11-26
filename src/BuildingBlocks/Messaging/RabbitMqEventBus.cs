using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Hermes.Messaging;

public sealed class RabbitMqEventBus(IConfiguration configuration, ILogger<RabbitMqEventBus> logger)
    : IEventBus, IAsyncDisposable
{
    private const string ExchangeName = "hermes.events";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;
    private bool _exchangeDeclared;

    public async Task PublishAsync<TPayload>(EventEnvelope<TPayload> envelope, CancellationToken ct = default)
    {
        var connStr = configuration.GetConnectionString("RabbitMq");
        if (string.IsNullOrWhiteSpace(connStr))
            return;

        try
        {
            var conn = await EnsureConnectionAsync(connStr, ct);
            await using var channel = await conn.CreateChannelAsync(cancellationToken: ct);
            if (!_exchangeDeclared)
            {
                await channel.ExchangeDeclareAsync(ExchangeName, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: ct);
                _exchangeDeclared = true;
            }

            var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, JsonOptions));
            var props = new BasicProperties
            {
                Persistent = true,
                MessageId = envelope.EventId.ToString(),
                CorrelationId = envelope.CorrelationId.ToString(),
                ContentType = "application/json"
            };

            await channel.BasicPublishAsync(
                exchange: ExchangeName,
                routingKey: envelope.EventType,
                mandatory: false,
                basicProperties: props,
                body: body,
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to publish RabbitMQ event {EventType} for workspace {WorkspaceId}.", envelope.EventType, envelope.WorkspaceId);
        }
    }

    private async Task<IConnection> EnsureConnectionAsync(string connectionString, CancellationToken ct)
    {
        if (_connection is { IsOpen: true })
            return _connection;

        await _gate.WaitAsync(ct);
        try
        {
            if (_connection is { IsOpen: true })
                return _connection;

            var factory = new ConnectionFactory { Uri = new Uri(connectionString) };
            _connection = await factory.CreateConnectionAsync(ct);
            _exchangeDeclared = false;
            return _connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
            await _connection.DisposeAsync();
        _gate.Dispose();
    }
}

public static class MessagingExtensions
{
    public static IServiceCollection AddHermesMessaging(this IServiceCollection services)
    {
        services.AddSingleton<IEventBus, RabbitMqEventBus>();
        return services;
    }
}
