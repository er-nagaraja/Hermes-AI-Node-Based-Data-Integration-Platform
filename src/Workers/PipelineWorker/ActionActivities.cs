using Hermes.Nodes.Core;
using Hermes.Nodes.End;
using Hermes.Nodes.Start;
using Temporalio.Activities;

namespace Hermes.Workers.Pipeline;

public sealed class ActionActivities(TriggerManualNode startNode, ActionEndNode endNode)
{
    [Activity]
    public Task<NodeResult> ExecuteTriggerAsync(NodeContext context) =>
        startNode.ExecuteAsync(context, ActivityExecutionContext.Current.CancellationToken);

    [Activity]
    public Task<NodeResult> ExecuteEndAsync(NodeContext context) =>
        endNode.ExecuteAsync(context, ActivityExecutionContext.Current.CancellationToken);
}
