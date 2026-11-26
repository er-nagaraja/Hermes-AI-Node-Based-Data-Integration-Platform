using Hermes.Nodes.Core;
using Hermes.Nodes.Databricks;
using Microsoft.Extensions.Configuration;
using Temporalio.Activities;

namespace Hermes.Workers.Destination;

public sealed class DestinationActivities(DatabricksDestinationNode node, IConfiguration configuration)
{
    [Activity]
    public Task<NodeResult> LoadDatabricksAsync(NodeContext context)
    {
        ActivityExecutionContext.Current.Heartbeat("Loading dataset into Databricks");
        var root = configuration["DatasetStorage:RootPath"] ?? context.DatasetRootPath;
        var scopedContext = context with { DatasetRootPath = root };
        return node.ExecuteAsync(scopedContext, ActivityExecutionContext.Current.CancellationToken);
    }
}
