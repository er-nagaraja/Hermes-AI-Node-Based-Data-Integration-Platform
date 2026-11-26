using Hermes.Nodes.BusinessLogic;
using Hermes.Nodes.Core;
using Microsoft.Extensions.Configuration;
using Temporalio.Activities;

namespace Hermes.Workers.Transformation;

public sealed class TransformationActivities(BusinessLogicTransformNode node, IConfiguration configuration)
{
    [Activity]
    public Task<NodeResult> TransformAsync(NodeContext context)
    {
        ActivityExecutionContext.Current.Heartbeat("Applying declarative transformations");
        var root = configuration["DatasetStorage:RootPath"] ?? context.DatasetRootPath;
        var scopedContext = context with { DatasetRootPath = root };
        return node.ExecuteAsync(scopedContext, ActivityExecutionContext.Current.CancellationToken);
    }
}
