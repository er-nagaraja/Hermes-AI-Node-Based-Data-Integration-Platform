namespace Hermes.Contracts;

public sealed record UiContextDto(
    Guid? PipelineId,
    int? CurrentVersion,
    string? SelectedNodeId,
    string? ActiveRoute);

public sealed record AgentChatRequest(
    Guid? SessionId,
    string Message,
    UiContextDto? UiContext = null);

public sealed record PatchOperationDto(
    string Op,
    string? NodeId = null,
    string? NodeType = null,
    Dictionary<string, object?>? Configuration = null,
    CanvasPosition? Position = null,
    string? EdgeId = null,
    string? SourceNodeId = null,
    string? SourcePort = null,
    string? TargetNodeId = null,
    string? TargetPort = null);

public sealed record PipelinePatchProposalDto(
    Guid ProposalId,
    Guid SessionId,
    Guid PipelineId,
    int BaseVersion,
    string Summary,
    IReadOnlyList<PatchOperationDto> Operations,
    PipelineGraph ProposedGraph,
    bool IsValid,
    IReadOnlyList<string> ValidationErrors,
    string Status,
    DateTimeOffset CreatedAtUtc);

public sealed record AgentChatMessageDto(
    Guid Id,
    string Role,
    string Content,
    DateTimeOffset CreatedAtUtc);

public sealed record AgentChatResponse(
    Guid SessionId,
    string Reply,
    IReadOnlyList<PipelinePatchProposalDto> Proposals);

public sealed record PublishRealtimeEventRequest(
    Guid WorkspaceId,
    string EventType,
    object? Payload);

public sealed record RealtimeEventMessage(
    string EventType,
    Guid WorkspaceId,
    DateTimeOffset OccurredAtUtc,
    object? Payload);

public interface IRealtimeEventPublisher
{
    Task PublishToWorkspaceAsync(Guid workspaceId, string eventType, object? payload, CancellationToken ct = default);
}

public static class PipelinePatchApplier
{
    public static PipelineGraph Apply(PipelineGraph baseGraph, IReadOnlyList<PatchOperationDto> operations)
    {
        var nodes = baseGraph.Nodes
            .Select(n => n with { Configuration = new Dictionary<string, object?>(n.Configuration, StringComparer.Ordinal) })
            .ToList();
        var edges = baseGraph.Edges.ToList();

        foreach (var op in operations)
        {
            var action = (op.Op ?? string.Empty).Trim().ToLowerInvariant();
            switch (action)
            {
                case "add_node":
                {
                    if (string.IsNullOrWhiteSpace(op.NodeId) || string.IsNullOrWhiteSpace(op.NodeType))
                        throw new InvalidOperationException("add_node requires nodeId and nodeType.");

                    if (nodes.Any(n => string.Equals(n.Id, op.NodeId, StringComparison.Ordinal)))
                        throw new InvalidOperationException($"Node '{op.NodeId}' already exists.");

                    nodes.Add(new NodeInstance(
                        Id: op.NodeId,
                        Type: op.NodeType,
                        Version: "1.0.0",
                        Configuration: op.Configuration is not null
                            ? new Dictionary<string, object?>(op.Configuration, StringComparer.Ordinal)
                            : new Dictionary<string, object?>(StringComparer.Ordinal),
                        Position: op.Position ?? new CanvasPosition(120 + nodes.Count * 220, 180)));
                    break;
                }
                case "update_node":
                {
                    if (string.IsNullOrWhiteSpace(op.NodeId))
                        throw new InvalidOperationException("update_node requires nodeId.");

                    var idx = nodes.FindIndex(n => string.Equals(n.Id, op.NodeId, StringComparison.Ordinal));
                    if (idx < 0)
                        throw new InvalidOperationException($"Node '{op.NodeId}' was not found.");

                    var existing = nodes[idx];
                    var merged = new Dictionary<string, object?>(existing.Configuration, StringComparer.Ordinal);
                    if (op.Configuration is not null)
                    {
                        foreach (var kv in op.Configuration)
                            merged[kv.Key] = kv.Value;
                    }

                    nodes[idx] = existing with
                    {
                        Configuration = merged,
                        Position = op.Position ?? existing.Position
                    };
                    break;
                }
                case "remove_node":
                {
                    if (string.IsNullOrWhiteSpace(op.NodeId))
                        throw new InvalidOperationException("remove_node requires nodeId.");

                    nodes.RemoveAll(n => string.Equals(n.Id, op.NodeId, StringComparison.Ordinal));
                    edges.RemoveAll(e =>
                        string.Equals(e.SourceNodeId, op.NodeId, StringComparison.Ordinal)
                        || string.Equals(e.TargetNodeId, op.NodeId, StringComparison.Ordinal));
                    break;
                }
                case "connect_nodes":
                {
                    if (string.IsNullOrWhiteSpace(op.SourceNodeId) || string.IsNullOrWhiteSpace(op.TargetNodeId))
                        throw new InvalidOperationException("connect_nodes requires sourceNodeId and targetNodeId.");

                    var srcPort = string.IsNullOrWhiteSpace(op.SourcePort) ? "out" : op.SourcePort;
                    var tgtPort = string.IsNullOrWhiteSpace(op.TargetPort) ? "in" : op.TargetPort;
                    var edgeId = string.IsNullOrWhiteSpace(op.EdgeId) ? $"e-{edges.Count + 1}" : op.EdgeId;

                    if (!edges.Any(e => e.SourceNodeId == op.SourceNodeId && e.SourcePort == srcPort && e.TargetNodeId == op.TargetNodeId && e.TargetPort == tgtPort))
                    {
                        edges.Add(new PipelineEdge(edgeId, op.SourceNodeId, srcPort, op.TargetNodeId, tgtPort));
                    }
                    break;
                }
                default:
                    throw new InvalidOperationException($"Unsupported patch operation '{op.Op}'.");
            }
        }

        return baseGraph with { Nodes = nodes, Edges = edges };
    }
}
