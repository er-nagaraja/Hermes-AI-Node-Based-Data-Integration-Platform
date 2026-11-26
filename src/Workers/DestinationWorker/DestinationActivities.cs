using Hermes.Nodes.Core;
using Hermes.Nodes.Databricks;
using Temporalio.Activities;

namespace Hermes.Workers.Destination;

public sealed class DestinationActivities(DatabricksDestinationNode node)
{
    [Activity]
    public Task<NodeResult> LoadDatabricksAsync(NodeContext context, CancellationToken ct) =>
        node.ExecuteAsync(context, ct);
}
