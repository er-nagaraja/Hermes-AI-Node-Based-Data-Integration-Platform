using Hermes.Contracts;
using Hermes.Nodes.Core;
using Temporalio.Common;
using Temporalio.Workflows;

namespace Hermes.Workers.Pipeline;

public sealed record PipelineExecutionInput(
    Guid RunId,
    PipelineGraph Graph,
    string? DatasetRootPath = null);

[Workflow]
public class PipelineWorkflow
{
    private static readonly RetryPolicy DefaultRetryPolicy = new()
    {
        InitialInterval = TimeSpan.FromSeconds(2),
        BackoffCoefficient = 2.0f,
        MaximumInterval = TimeSpan.FromSeconds(30),
        MaximumAttempts = 3
    };

    [WorkflowRun]
    public async Task<PipelineExecutionResult> RunAsync(PipelineExecutionInput input)
    {
        var orderedNodes = OrderTopologically(input.Graph);
        var executedNodes = new List<NodeExecutionDto>(orderedNodes.Count);
        var outputsByNodeId = new Dictionary<string, string?>(StringComparer.Ordinal);
        var incomingEdges = input.Graph.Edges
            .GroupBy(e => e.TargetNodeId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        foreach (var node in orderedNodes)
        {
            var startedAt = Workflow.UtcNow;
            string? inputDatasetRef = null;
            if (incomingEdges.TryGetValue(node.Id, out var edges))
            {
                foreach (var edge in edges)
                {
                    if (outputsByNodeId.TryGetValue(edge.SourceNodeId, out var refVal) && !string.IsNullOrWhiteSpace(refVal))
                    {
                        inputDatasetRef = refVal;
                        break;
                    }
                }
            }

            var context = new NodeContext(
                RunId: input.RunId,
                WorkspaceId: input.Graph.WorkspaceId,
                NodeId: node.Id,
                Configuration: node.Configuration,
                InputDatasetRef: inputDatasetRef,
                DatasetRootPath: input.DatasetRootPath);

            try
            {
                var result = await ExecuteNodeActivityAsync(node.Type, context);
                outputsByNodeId[node.Id] = result.OutputDatasetRef ?? inputDatasetRef;

                executedNodes.Add(new NodeExecutionDto(
                    NodeId: node.Id,
                    NodeType: node.Type,
                    Status: result.Succeeded ? "Completed" : "Failed",
                    RowsProcessed: result.RowsProcessed,
                    OutputDatasetRef: result.OutputDatasetRef,
                    Summary: result.Summary,
                    StartedAtUtc: startedAt,
                    CompletedAtUtc: Workflow.UtcNow,
                    ErrorMessage: result.Succeeded ? null : result.Summary));

                if (!result.Succeeded)
                {
                    return new PipelineExecutionResult(input.RunId, "Failed", executedNodes);
                }
            }
            catch (Exception ex)
            {
                executedNodes.Add(new NodeExecutionDto(
                    NodeId: node.Id,
                    NodeType: node.Type,
                    Status: "Failed",
                    RowsProcessed: 0,
                    OutputDatasetRef: null,
                    Summary: null,
                    StartedAtUtc: startedAt,
                    CompletedAtUtc: Workflow.UtcNow,
                    ErrorMessage: ex.Message));

                return new PipelineExecutionResult(input.RunId, "Failed", executedNodes);
            }
        }

        return new PipelineExecutionResult(input.RunId, "Completed", executedNodes);
    }

    private static Task<NodeResult> ExecuteNodeActivityAsync(string nodeType, NodeContext context)
    {
        var options = new ActivityOptions
        {
            StartToCloseTimeout = TimeSpan.FromMinutes(10),
            HeartbeatTimeout = TimeSpan.FromSeconds(60),
            RetryPolicy = DefaultRetryPolicy
        };

        return nodeType switch
        {
            "trigger.manual" => Workflow.ExecuteActivityAsync(
                (ActionActivities a) => a.ExecuteTriggerAsync(context),
                WithQueue(options, TemporalTaskQueues.ActionWorkers)),
            "source.sqlite" => Workflow.ExecuteActivityAsync(
                (Hermes.Workers.Source.SourceActivities a) => a.ExtractSqliteAsync(context),
                WithQueue(options, TemporalTaskQueues.SourceWorkers)),
            "transform.business_logic" => Workflow.ExecuteActivityAsync(
                (Hermes.Workers.Transformation.TransformationActivities a) => a.TransformAsync(context),
                WithQueue(options, TemporalTaskQueues.TransformWorkers)),
            "destination.databricks" => Workflow.ExecuteActivityAsync(
                (Hermes.Workers.Destination.DestinationActivities a) => a.LoadDatabricksAsync(context),
                WithQueue(options, TemporalTaskQueues.DestinationWorkers)),
            "action.end" => Workflow.ExecuteActivityAsync(
                (ActionActivities a) => a.ExecuteEndAsync(context),
                WithQueue(options, TemporalTaskQueues.ActionWorkers)),
            _ => throw new InvalidOperationException($"Unsupported node type '{nodeType}'.")
        };
    }

    private static ActivityOptions WithQueue(ActivityOptions baseOptions, string taskQueue) =>
        new()
        {
            TaskQueue = taskQueue,
            StartToCloseTimeout = baseOptions.StartToCloseTimeout,
            HeartbeatTimeout = baseOptions.HeartbeatTimeout,
            RetryPolicy = baseOptions.RetryPolicy
        };

    private static List<NodeInstance> OrderTopologically(PipelineGraph graph)
    {
        var nodesById = graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var inDegree = graph.Nodes.ToDictionary(n => n.Id, _ => 0, StringComparer.Ordinal);
        var adjacency = graph.Nodes.ToDictionary(n => n.Id, _ => new List<string>(), StringComparer.Ordinal);

        foreach (var edge in graph.Edges)
        {
            if (adjacency.TryGetValue(edge.SourceNodeId, out var targets) && inDegree.ContainsKey(edge.TargetNodeId))
            {
                targets.Add(edge.TargetNodeId);
                inDegree[edge.TargetNodeId]++;
            }
        }

        var queue = new Queue<string>(inDegree.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        var ordered = new List<NodeInstance>(graph.Nodes.Count);

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (nodesById.TryGetValue(id, out var inst))
                ordered.Add(inst);

            foreach (var next in adjacency[id])
            {
                inDegree[next]--;
                if (inDegree[next] == 0)
                    queue.Enqueue(next);
            }
        }

        return ordered;
    }
}
