using System.Net;

namespace Hermes.Contracts;

public interface IPlatformGateway
{
    Task<IReadOnlyList<NodeDefinition>> ListNodesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<PipelineSummaryDto>> ListPipelinesAsync(CancellationToken ct = default);
    Task<PipelineVersionDto?> GetPipelineAsync(Guid pipelineId, CancellationToken ct = default);
    Task<PipelineVersionDto> CreatePipelineAsync(CreatePipelineRequest payload, CancellationToken ct = default);
    Task<(HttpStatusCode StatusCode, PipelineVersionDto? Pipeline, string? ErrorBody)> UpdatePipelineAsync(Guid pipelineId, UpdatePipelineRequest payload, CancellationToken ct = default);
    Task<PipelineValidationResponse> ValidatePipelineAsync(PipelineGraph graph, CancellationToken ct = default);
    Task<NodePreview> PreviewNodeAsync(NodePreviewRequest payload, CancellationToken ct = default);
    Task<PipelineRunDto?> ExecutePipelineAsync(Guid pipelineId, int? version, CancellationToken ct = default);
    Task<PipelineRunDto?> CancelExecutionAsync(Guid runId, CancellationToken ct = default);
    Task<PipelineRunDto?> GetExecutionStatusAsync(Guid runId, CancellationToken ct = default);
    Task PublishRealtimeAsync(Guid workspaceId, string eventType, object? payload, CancellationToken ct = default);
}
