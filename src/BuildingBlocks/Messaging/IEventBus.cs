namespace Hermes.Messaging;

public sealed record EventEnvelope<TPayload>(
    Guid EventId,
    Guid CorrelationId,
    Guid WorkspaceId,
    string EventType,
    DateTimeOffset OccurredAtUtc,
    TPayload Payload);

public interface IEventBus
{
    Task PublishAsync<TPayload>(EventEnvelope<TPayload> envelope, CancellationToken ct = default);
}
