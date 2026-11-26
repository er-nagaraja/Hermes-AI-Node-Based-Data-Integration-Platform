using Hermes.Nodes.BusinessLogic;
using Hermes.Nodes.Core;
using Temporalio.Activities;

namespace Hermes.Workers.Transformation;

public sealed class TransformationActivities(BusinessLogicTransformNode node)
{
    [Activity]
    public Task<NodeResult> TransformAsync(NodeContext context, CancellationToken ct) =>
        node.ExecuteAsync(context, ct);
}
