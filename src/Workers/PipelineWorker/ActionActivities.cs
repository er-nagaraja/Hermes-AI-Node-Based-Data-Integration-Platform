using Hermes.Nodes.Core;
using Hermes.Nodes.End;
using Hermes.Nodes.Start;
using Hermes.Observability;
using Temporalio.Activities;

namespace Hermes.Workers.Pipeline;

public sealed class ActionActivities(TriggerManualNode startNode, ActionEndNode endNode)
{
    [Activity]
    public Task<NodeResult> ExecuteTriggerAsync(NodeContext context) =>
        HermesTelemetry.TraceNodeAsync(
            startNode.Type,
            context.NodeId,
            context.RunId,
            context.WorkspaceId,
            () => startNode.ExecuteAsync(context, ActivityExecutionContext.Current.CancellationToken),
            r => r.RowsProcessed);

    [Activity]
    public Task<NodeResult> ExecuteEndAsync(NodeContext context) =>
        HermesTelemetry.TraceNodeAsync(
            endNode.Type,
            context.NodeId,
            context.RunId,
            context.WorkspaceId,
            () => endNode.ExecuteAsync(context, ActivityExecutionContext.Current.CancellationToken),
            r => r.RowsProcessed);
}
