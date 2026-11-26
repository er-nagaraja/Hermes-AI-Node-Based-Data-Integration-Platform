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

public sealed record PortDefinition(string Name, string DataKind = "dataset", bool Required = false);

public sealed record UiFieldDescriptor(
    string Key,
    string Label,
    string FieldType,
    bool Required = false,
    string? DefaultValue = null,
    string? Description = null,
    IReadOnlyList<string>? Options = null);

public sealed record NodeDefinition(
    string Type,
    string Version,
    string DisplayName,
    string Category,
    string Description,
    string ExecutorKey,
    IReadOnlyList<PortDefinition> InputPorts,
    IReadOnlyList<PortDefinition> OutputPorts,
    IReadOnlyList<string> Capabilities,
    string ConfigSchemaJson,
    IReadOnlyList<UiFieldDescriptor> UiSchema);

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

public sealed record PipelineSummaryDto(
    Guid Id,
    Guid WorkspaceId,
    string Name,
    string? Description,
    int LatestVersion,
    DateTimeOffset UpdatedAtUtc);

public sealed record PipelineVersionDto(
    Guid PipelineId,
    Guid WorkspaceId,
    string Name,
    string? Description,
    int Version,
    bool IsValid,
    IReadOnlyList<string> ValidationErrors,
    PipelineGraph Graph,
    DateTimeOffset CreatedAtUtc);

public sealed record CreatePipelineRequest(
    string Name,
    string? Description,
    PipelineGraph Graph);

public sealed record UpdatePipelineRequest(
    string Name,
    string? Description,
    int ExpectedVersion,
    PipelineGraph Graph);

public sealed record PipelineValidationResponse(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> TopologicalOrder);

public sealed record ConnectionReferenceDto(
    Guid Id,
    Guid WorkspaceId,
    string Name,
    string Kind,
    string SecretRef,
    Dictionary<string, string> Metadata,
    DateTimeOffset CreatedAtUtc);

public sealed record CreateConnectionReferenceRequest(
    string Name,
    string Kind,
    string SecretRef,
    Dictionary<string, string>? Metadata);

public sealed record ExecutePipelineRequest(
    int? Version = null,
    Dictionary<string, object?>? RunParameters = null);

public sealed record NodeExecutionDto(
    string NodeId,
    string NodeType,
    string Status,
    long RowsProcessed,
    string? OutputDatasetRef,
    string? Summary,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string? ErrorMessage);

public sealed record PipelineRunDto(
    Guid RunId,
    Guid PipelineId,
    int PipelineVersion,
    Guid WorkspaceId,
    string Status,
    string TemporalWorkflowId,
    string? TemporalRunId,
    string RequestedBy,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string? ErrorMessage,
    IReadOnlyList<NodeExecutionDto> Nodes);

public sealed record PipelineExecutionResult(
    Guid RunId,
    string Status,
    IReadOnlyList<NodeExecutionDto> Nodes);

public sealed record ColumnSchema(string Name, string DataType, bool Nullable = true);

public sealed record NodePreview(
    IReadOnlyList<ColumnSchema> Schema,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> SampleRows);

public sealed record NodePreviewRequest(
    string NodeType,
    Dictionary<string, object?> Configuration,
    string? InputDatasetRef = null,
    PipelineGraph? UpstreamGraph = null,
    string? TargetNodeId = null);

public sealed record UploadedDatasetDto(
    Guid DatasetId,
    Guid WorkspaceId,
    string FileName,
    string StorageRef,
    long SizeBytes,
    IReadOnlyList<string> Tables,
    DateTimeOffset UploadedAtUtc);

public interface IPipelineSnapshotProvider
{
    Task<PipelineVersionDto?> GetVersionAsync(Guid pipelineId, Guid workspaceId, int? version, CancellationToken ct = default);
}
