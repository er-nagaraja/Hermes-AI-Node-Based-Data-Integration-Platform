using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Hermes.Contracts;
using Hermes.Observability;
using Hermes.Security;
using ModelContextProtocol.Server;

namespace Hermes.Mcp;

[McpServerToolType]
public sealed class HermesMcpTools(IPlatformGateway platform, IWorkspaceContextAccessor workspace)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [McpServerTool(Name = "list_pipelines"), Description("Lists pipelines in the caller's authorized workspace.")]
    public Task<string> ListPipelinesAsync(CancellationToken ct = default) =>
        TraceAsync("list_pipelines", async () =>
        {
            var items = await platform.ListPipelinesAsync(ct);
            return JsonSerializer.Serialize(items, JsonOptions);
        });

    [McpServerTool(Name = "get_pipeline"), Description("Gets a pipeline graph and latest version in the caller's workspace.")]
    public Task<string> GetPipelineAsync([Description("Pipeline GUID")] Guid pipelineId, CancellationToken ct = default) =>
        TraceAsync("get_pipeline", async () =>
        {
            var dto = await platform.GetPipelineAsync(pipelineId, ct);
            return dto is null
                ? JsonSerializer.Serialize(new { error = $"Pipeline '{pipelineId}' not found." }, JsonOptions)
                : JsonSerializer.Serialize(dto, JsonOptions);
        });

    [McpServerTool(Name = "create_pipeline"), Description("Creates a new versioned pipeline from a PipelineGraph JSON payload.")]
    public Task<string> CreatePipelineAsync(
        [Description("Pipeline name")] string name,
        [Description("PipelineGraph JSON")] string graphJson,
        [Description("Optional description")] string? description = null,
        CancellationToken ct = default) =>
        TraceAsync("create_pipeline", async () =>
        {
            var graph = JsonSerializer.Deserialize<PipelineGraph>(graphJson, JsonOptions)
                ?? throw new InvalidOperationException("Invalid graphJson.");
            var created = await platform.CreatePipelineAsync(new CreatePipelineRequest(name, description, graph), ct);
            return JsonSerializer.Serialize(created, JsonOptions);
        });

    [McpServerTool(Name = "update_pipeline"), Description("Updates an existing pipeline version with optimistic concurrency check.")]
    public Task<string> UpdatePipelineAsync(
        [Description("Pipeline GUID")] Guid pipelineId,
        [Description("Pipeline name")] string name,
        [Description("Expected current version")] int expectedVersion,
        [Description("PipelineGraph JSON")] string graphJson,
        CancellationToken ct = default) =>
        TraceAsync("update_pipeline", async () =>
        {
            var graph = JsonSerializer.Deserialize<PipelineGraph>(graphJson, JsonOptions)
                ?? throw new InvalidOperationException("Invalid graphJson.");
            var (status, updated, err) = await platform.UpdatePipelineAsync(
                pipelineId,
                new UpdatePipelineRequest(name, null, expectedVersion, graph),
                ct);
            return updated is not null
                ? JsonSerializer.Serialize(updated, JsonOptions)
                : JsonSerializer.Serialize(new { status = (int)status, error = RedactionHelper.RedactText(err) }, JsonOptions);
        });

    [McpServerTool(Name = "discover_nodes"), Description("Discovers available Hermes node types, ports, and configuration schemas.")]
    public Task<string> DiscoverNodesAsync(CancellationToken ct = default) =>
        TraceAsync("discover_nodes", async () =>
        {
            var nodes = await platform.ListNodesAsync(ct);
            return JsonSerializer.Serialize(nodes, JsonOptions);
        });

    [McpServerTool(Name = "validate_pipeline"), Description("Validates a PipelineGraph JSON structure against registered node schemas and DAG rules.")]
    public Task<string> ValidatePipelineAsync([Description("PipelineGraph JSON")] string graphJson, CancellationToken ct = default) =>
        TraceAsync("validate_pipeline", async () =>
        {
            var graph = JsonSerializer.Deserialize<PipelineGraph>(graphJson, JsonOptions)
                ?? throw new InvalidOperationException("Invalid graphJson.");
            var result = await platform.ValidatePipelineAsync(graph, ct);
            return JsonSerializer.Serialize(result, JsonOptions);
        });

    [McpServerTool(Name = "preview_pipeline"), Description("Previews sample schema and rows for a SQLite or Business Logic node.")]
    public Task<string> PreviewPipelineAsync(
        [Description("Pipeline GUID")] Guid pipelineId,
        [Description("Target node ID")] string nodeId,
        CancellationToken ct = default) =>
        TraceAsync("preview_pipeline", async () =>
        {
            var dto = await platform.GetPipelineAsync(pipelineId, ct)
                ?? throw new InvalidOperationException($"Pipeline '{pipelineId}' not found.");
            var node = dto.Graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"Node '{nodeId}' not found.");

            var preview = await platform.PreviewNodeAsync(
                new NodePreviewRequest(node.Type, node.Configuration, UpstreamGraph: dto.Graph, TargetNodeId: node.Id),
                ct);
            return JsonSerializer.Serialize(new { preview.Schema, rowCount = preview.SampleRows.Count }, JsonOptions);
        });

    [McpServerTool(Name = "request_execution"), Description("Starts a Temporal execution run for an approved valid pipeline.")]
    public Task<string> RequestExecutionAsync(
        [Description("Pipeline GUID")] Guid pipelineId,
        [Description("Optional version")] int? version = null,
        CancellationToken ct = default) =>
        TraceAsync("request_execution", async () =>
        {
            var run = await platform.ExecutePipelineAsync(pipelineId, version, ct);
            return JsonSerializer.Serialize(run, JsonOptions);
        });

    [McpServerTool(Name = "cancel_execution"), Description("Requests cancellation of a running Temporal pipeline execution.")]
    public Task<string> CancelExecutionAsync([Description("Run GUID")] Guid runId, CancellationToken ct = default) =>
        TraceAsync("cancel_execution", async () =>
        {
            var run = await platform.CancelExecutionAsync(runId, ct);
            return run is null
                ? JsonSerializer.Serialize(new { error = $"Run '{runId}' not found." }, JsonOptions)
                : JsonSerializer.Serialize(run, JsonOptions);
        });

    [McpServerTool(Name = "get_execution_status"), Description("Gets the status and node statistics of a pipeline execution run.")]
    public Task<string> GetExecutionStatusAsync([Description("Run GUID")] Guid runId, CancellationToken ct = default) =>
        TraceAsync("get_execution_status", async () =>
        {
            var run = await platform.GetExecutionStatusAsync(runId, ct);
            return run is null
                ? JsonSerializer.Serialize(new { error = $"Run '{runId}' not found." }, JsonOptions)
                : JsonSerializer.Serialize(run, JsonOptions);
        });

    private async Task<string> TraceAsync(string toolName, Func<Task<string>> action)
    {
        using var activity = HermesTelemetry.Source.StartActivity($"mcp.tool.{toolName}", ActivityKind.Server);
        activity?.SetTag("mcp.tool", toolName);
        activity?.SetTag("workspace.id", workspace.Current?.WorkspaceId.ToString() ?? "unknown");

        try
        {
            var result = await action();
            HermesTelemetry.ToolCallsCounter.Add(1,
                new KeyValuePair<string, object?>("source", "mcp"),
                new KeyValuePair<string, object?>("tool", toolName),
                new KeyValuePair<string, object?>("outcome", "success"));
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, RedactionHelper.RedactText(ex.Message));
            HermesTelemetry.ToolCallsCounter.Add(1,
                new KeyValuePair<string, object?>("source", "mcp"),
                new KeyValuePair<string, object?>("tool", toolName),
                new KeyValuePair<string, object?>("outcome", "error"));
            return JsonSerializer.Serialize(new { error = RedactionHelper.RedactText(ex.Message) }, JsonOptions);
        }
    }
}
