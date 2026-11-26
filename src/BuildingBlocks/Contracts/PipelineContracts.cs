namespace Hermes.Contracts;

public static class TemporalTaskQueues
{
    public const string PipelineWorkflows = "pipeline-workflows";
    public const string SourceWorkers = "source-workers";
    public const string TransformWorkers = "transform-workers";
    public const string DestinationWorkers = "destination-workers";
    public const string ActionWorkers = "action-workers";
}

public static class PlatformEvents
{
    public const string ChatMessage = "chat.message";
    public const string ChatDelta = "chat.delta";
    public const string PipelinePatchProposed = "pipeline.patch.proposed";
    public const string PipelinePatchApproved = "pipeline.patch.approved";
    public const string PipelineUpdated = "pipeline.updated";
    public const string NodeExecutionStarted = "node.execution.started";
    public const string NodeExecutionProgress = "node.execution.progress";
    public const string NodeExecutionCompleted = "node.execution.completed";
    public const string NodeExecutionFailed = "node.execution.failed";
    public const string PipelineExecutionCompleted = "pipeline.execution.completed";
}

public sealed record CanvasPosition(double X, double Y);

public sealed record NodeInstance(
    string Id,
    string Type,
    string Version,
    Dictionary<string, object?> Configuration,
    CanvasPosition Position);

public sealed record PipelineEdge(
    string Id,
    string SourceNodeId,
    string SourcePort,
    string TargetNodeId,
    string TargetPort);

public sealed record PipelineGraph(
    Guid PipelineId,
    Guid WorkspaceId,
    string Name,
    int Version,
    IReadOnlyList<NodeInstance> Nodes,
    IReadOnlyList<PipelineEdge> Edges);
