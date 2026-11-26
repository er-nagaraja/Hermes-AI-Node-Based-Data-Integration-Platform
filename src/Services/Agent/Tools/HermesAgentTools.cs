using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Hermes.Agent.Data;
using Hermes.Contracts;
using Hermes.Observability;
using Microsoft.Extensions.AI;

namespace Hermes.Agent.Tools;

public sealed class HermesAgentToolSession(
    Guid sessionId,
    Guid workspaceId,
    string userId,
    UiContextDto? uiContext,
    IPlatformGateway platform,
    AgentDbContext db)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public List<PipelinePatchProposalDto> CreatedProposals { get; } = [];

    public IList<AITool> BuildTools() =>
    [
        AIFunctionFactory.Create(ListNodeTypesAsync, "list_node_types"),
        AIFunctionFactory.Create(GetNodeSchemaAsync, "get_node_schema"),
        AIFunctionFactory.Create(GetUiContext, "get_ui_context"),
        AIFunctionFactory.Create(GetPipelineAsync, "get_pipeline"),
        AIFunctionFactory.Create(ProposePatchAsync, "propose_patch"),
        AIFunctionFactory.Create(AddNodeAsync, "add_node"),
        AIFunctionFactory.Create(UpdateNodeAsync, "update_node"),
        AIFunctionFactory.Create(RemoveNodeAsync, "remove_node"),
        AIFunctionFactory.Create(ConnectNodesAsync, "connect_nodes"),
        AIFunctionFactory.Create(ValidatePipelineAsync, "validate_pipeline"),
        AIFunctionFactory.Create(PreviewTransformationAsync, "preview_transformation"),
        AIFunctionFactory.Create(ExecutePipelineAsync, "execute_pipeline"),
        AIFunctionFactory.Create(GetExecutionStatusAsync, "get_execution_status")
    ];

    [Description("Lists all available pipeline node types, categories, ports, and capabilities.")]
    public async Task<string> ListNodeTypesAsync(CancellationToken ct = default)
    {
        try
        {
            var nodes = await platform.ListNodesAsync(ct);
            return JsonSerializer.Serialize(nodes.Select(n => new { n.Type, n.DisplayName, n.Category, n.Description, n.InputPorts, n.OutputPorts }), JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Returns the configuration JSON schema and UI fields for a specific node type (e.g., source.sqlite, transform.business_logic, destination.databricks).")]
    public async Task<string> GetNodeSchemaAsync([Description("Node type key")] string nodeType, CancellationToken ct = default)
    {
        try
        {
            var nodes = await platform.ListNodesAsync(ct);
            var match = nodes.FirstOrDefault(n => string.Equals(n.Type, nodeType, StringComparison.OrdinalIgnoreCase));
            return match is null
                ? ErrorJson($"Unknown node type '{nodeType}'.")
                : JsonSerializer.Serialize(match, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Returns the current UI context (active pipeline ID, version, selected node ID, and route).")]
    public string GetUiContext() =>
        JsonSerializer.Serialize(uiContext ?? new UiContextDto(null, null, null, null), JsonOptions);

    [Description("Fetches the full graph and current version of a pipeline. Uses the active UI pipeline if pipelineId is omitted.")]
    public async Task<string> GetPipelineAsync([Description("Optional pipeline GUID")] string? pipelineId = null, CancellationToken ct = default)
    {
        try
        {
            var pid = ResolvePipelineId(pipelineId);
            var dto = await platform.GetPipelineAsync(pid, ct);
            return dto is null ? ErrorJson($"Pipeline '{pid}' was not found.") : JsonSerializer.Serialize(dto, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Proposes a versioned patch containing one or more operations (add_node, update_node, remove_node, connect_nodes) requiring human approval before applying.")]
    public async Task<string> ProposePatchAsync(
        [Description("Short summary of proposed changes")] string summary,
        [Description("JSON array of patch operations")] string operationsJson,
        [Description("Optional pipeline GUID (defaults to active UI pipeline)")] string? pipelineId = null,
        CancellationToken ct = default)
    {
        try
        {
            var pid = ResolvePipelineId(pipelineId);
            var ops = JsonSerializer.Deserialize<List<PatchOperationDto>>(operationsJson, JsonOptions) ?? [];
            var proposal = await CreateProposalAsync(pid, summary, ops, ct);
            return JsonSerializer.Serialize(proposal, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Proposes adding a new node to the pipeline (requires user approval).")]
    public async Task<string> AddNodeAsync(
        string nodeId,
        string nodeType,
        string? configurationJson = null,
        string? pipelineId = null,
        CancellationToken ct = default)
    {
        try
        {
            var pid = ResolvePipelineId(pipelineId);
            var config = ParseConfiguration(nodeType, configurationJson);
            var proposal = await CreateProposalAsync(
                pid,
                $"Add {nodeType} node '{nodeId}'",
                [new PatchOperationDto("add_node", NodeId: nodeId, NodeType: nodeType, Configuration: config)],
                ct);
            return JsonSerializer.Serialize(proposal, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Proposes updating configuration on an existing node in the pipeline (requires user approval). For transform.business_logic pass {\"rulesJson\": \"[...]\"} or the rules JSON array directly.")]
    public async Task<string> UpdateNodeAsync(
        [Description("Target node ID on the canvas, e.g. transform-1")] string nodeId,
        [Description("JSON object of config fields to update (e.g. {\"rulesJson\": \"[...]\"})")] string configurationJson,
        [Description("Optional pipeline GUID (defaults to active UI pipeline)")] string? pipelineId = null,
        CancellationToken ct = default)
    {
        try
        {
            var pid = ResolvePipelineId(pipelineId);
            var targetNodeId = string.IsNullOrWhiteSpace(nodeId) ? uiContext?.SelectedNodeId : nodeId;
            if (string.IsNullOrWhiteSpace(targetNodeId))
                return ErrorJson("nodeId is required.");

            var current = await platform.GetPipelineAsync(pid, ct)
                ?? throw new InvalidOperationException($"Pipeline '{pid}' was not found.");
            var existingNode = current.Graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, targetNodeId, StringComparison.Ordinal));
            var config = ParseConfiguration(existingNode?.Type, configurationJson);

            var proposal = await CreateProposalFromPipelineAsync(
                current,
                $"Update node '{targetNodeId}' configuration",
                [new PatchOperationDto("update_node", NodeId: targetNodeId, Configuration: config)],
                ct);
            return JsonSerializer.Serialize(proposal, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Proposes removing a node and its connected edges from the pipeline (requires user approval).")]
    public async Task<string> RemoveNodeAsync(string nodeId, string? pipelineId = null, CancellationToken ct = default)
    {
        try
        {
            var pid = ResolvePipelineId(pipelineId);
            var proposal = await CreateProposalAsync(
                pid,
                $"Remove node '{nodeId}'",
                [new PatchOperationDto("remove_node", NodeId: nodeId)],
                ct);
            return JsonSerializer.Serialize(proposal, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Proposes connecting two nodes via source and target ports (requires user approval).")]
    public async Task<string> ConnectNodesAsync(
        string sourceNodeId,
        string targetNodeId,
        string sourcePort = "out",
        string targetPort = "in",
        string? pipelineId = null,
        CancellationToken ct = default)
    {
        try
        {
            var pid = ResolvePipelineId(pipelineId);
            var proposal = await CreateProposalAsync(
                pid,
                $"Connect '{sourceNodeId}.{sourcePort}' -> '{targetNodeId}.{targetPort}'",
                [new PatchOperationDto("connect_nodes", SourceNodeId: sourceNodeId, SourcePort: sourcePort, TargetNodeId: targetNodeId, TargetPort: targetPort)],
                ct);
            return JsonSerializer.Serialize(proposal, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Validates the current saved pipeline graph.")]
    public async Task<string> ValidatePipelineAsync(string? pipelineId = null, CancellationToken ct = default)
    {
        try
        {
            var pid = ResolvePipelineId(pipelineId);
            var dto = await platform.GetPipelineAsync(pid, ct);
            if (dto is null)
                return ErrorJson($"Pipeline '{pid}' was not found.");

            var validation = await platform.ValidatePipelineAsync(dto.Graph, ct);
            return JsonSerializer.Serialize(validation, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Previews transformation output using the saved pipeline's SQLite source and Business Logic node.")]
    public async Task<string> PreviewTransformationAsync(string? pipelineId = null, string transformNodeId = "transform-1", CancellationToken ct = default)
    {
        try
        {
            var pid = ResolvePipelineId(pipelineId);
            var dto = await platform.GetPipelineAsync(pid, ct);
            if (dto is null)
                return ErrorJson($"Pipeline '{pid}' was not found.");

            var node = dto.Graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, transformNodeId, StringComparison.Ordinal));
            if (node is null)
                return ErrorJson($"Node '{transformNodeId}' was not found.");

            var preview = await platform.PreviewNodeAsync(new NodePreviewRequest(node.Type, node.Configuration, UpstreamGraph: dto.Graph, TargetNodeId: node.Id), ct);
            return JsonSerializer.Serialize(preview, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Executes an approved valid pipeline via Temporal.")]
    public async Task<string> ExecutePipelineAsync(string? pipelineId = null, int? version = null, CancellationToken ct = default)
    {
        try
        {
            var pid = ResolvePipelineId(pipelineId);
            var run = await platform.ExecutePipelineAsync(pid, version, ct);
            return JsonSerializer.Serialize(run, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    [Description("Gets the current status and node execution results for a Temporal pipeline run.")]
    public async Task<string> GetExecutionStatusAsync(string runId, CancellationToken ct = default)
    {
        try
        {
            if (!Guid.TryParse(runId, out var rid))
                return ErrorJson($"Invalid runId '{runId}'.");

            var run = await platform.GetExecutionStatusAsync(rid, ct);
            return run is null ? ErrorJson($"Execution run '{rid}' was not found.") : JsonSerializer.Serialize(run, JsonOptions);
        }
        catch (Exception ex)
        {
            return ErrorJson(ex.Message);
        }
    }

    private Guid ResolvePipelineId(string? pipelineId)
    {
        if (!string.IsNullOrWhiteSpace(pipelineId) && Guid.TryParse(pipelineId, out var parsed) && parsed != Guid.Empty)
            return parsed;

        if (uiContext?.PipelineId is Guid active && active != Guid.Empty)
            return active;

        throw new InvalidOperationException("No active pipelineId was provided or selected in UI context.");
    }

    private static Dictionary<string, object?> ParseConfiguration(string? nodeType, string? configurationJson)
    {
        if (string.IsNullOrWhiteSpace(configurationJson))
            return new Dictionary<string, object?>(StringComparer.Ordinal);

        var trimmed = configurationJson.Trim();
        if (trimmed.StartsWith('['))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["rulesJson"] = trimmed
            };
        }

        using var doc = JsonDocument.Parse(trimmed);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("configurationJson must be a JSON object.");

        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(prop.Name, "rulesJson", StringComparison.OrdinalIgnoreCase)
                && prop.Value.ValueKind == JsonValueKind.Array)
            {
                dict["rulesJson"] = prop.Value.GetRawText();
            }
            else if (string.Equals(nodeType, "transform.business_logic", StringComparison.OrdinalIgnoreCase)
                && string.Equals(prop.Name, "rules", StringComparison.OrdinalIgnoreCase))
            {
                dict["rulesJson"] = prop.Value.ValueKind == JsonValueKind.String
                    ? prop.Value.GetString()
                    : prop.Value.GetRawText();
            }
            else
            {
                dict[prop.Name] = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString(),
                    JsonValueKind.Number => prop.Value.TryGetInt64(out var l) ? l : prop.Value.GetDouble(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null => null,
                    _ => prop.Value.GetRawText()
                };
            }
        }

        return dict;
    }

    private async Task<PipelinePatchProposalDto> CreateProposalAsync(
        Guid pipelineId,
        string summary,
        IReadOnlyList<PatchOperationDto> operations,
        CancellationToken ct)
    {
        var current = await platform.GetPipelineAsync(pipelineId, ct)
            ?? throw new InvalidOperationException($"Pipeline '{pipelineId}' was not found.");

        return await CreateProposalFromPipelineAsync(current, summary, operations, ct);
    }

    private async Task<PipelinePatchProposalDto> CreateProposalFromPipelineAsync(
        PipelineVersionDto current,
        string summary,
        IReadOnlyList<PatchOperationDto> operations,
        CancellationToken ct)
    {
        using var activity = HermesTelemetry.Source.StartActivity("agent.tool.propose_patch");
        activity?.SetTag("workspace.id", workspaceId.ToString());
        activity?.SetTag("pipeline.id", current.PipelineId.ToString());
        activity?.SetTag("pipeline.base_version", current.Version);

        var proposedGraph = PipelinePatchApplier.Apply(current.Graph, operations);
        var validation = await platform.ValidatePipelineAsync(proposedGraph, ct);

        HermesTelemetry.ToolCallsCounter.Add(1,
            new KeyValuePair<string, object?>("source", "agent"),
            new KeyValuePair<string, object?>("tool", "propose_patch"),
            new KeyValuePair<string, object?>("outcome", validation.IsValid ? "valid" : "invalid"));

        var entity = new PipelinePatchProposalEntity
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            PipelineId = current.PipelineId,
            WorkspaceId = workspaceId,
            BaseVersion = current.Version,
            Summary = summary,
            OperationsJson = JsonSerializer.Serialize(operations, JsonOptions),
            ProposedGraphJson = JsonSerializer.Serialize(proposedGraph, JsonOptions),
            IsValid = validation.IsValid,
            ValidationErrorsJson = JsonSerializer.Serialize(validation.Errors, JsonOptions),
            Status = "Pending",
            RequestedBy = userId
        };

        db.PatchProposals.Add(entity);
        await db.SaveChangesAsync(ct);

        var dto = new PipelinePatchProposalDto(
            entity.Id,
            entity.SessionId,
            entity.PipelineId,
            entity.BaseVersion,
            entity.Summary,
            operations,
            proposedGraph,
            entity.IsValid,
            validation.Errors,
            entity.Status,
            entity.CreatedAtUtc);

        CreatedProposals.Add(dto);
        await platform.PublishRealtimeAsync(workspaceId, PlatformEvents.PipelinePatchProposed, dto, ct);
        return dto;
    }

    private static string ErrorJson(string message) =>
        JsonSerializer.Serialize(new { error = message }, JsonOptions);
}
