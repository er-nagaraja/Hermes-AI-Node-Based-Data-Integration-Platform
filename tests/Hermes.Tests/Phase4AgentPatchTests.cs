using Hermes.Contracts;
using Hermes.Nodes.BusinessLogic;
using Hermes.Nodes.Core;
using Hermes.Nodes.Databricks;
using Hermes.Nodes.End;
using Hermes.Nodes.SQLite;
using Hermes.Nodes.Start;
using Hermes.Pipeline;
using Hermes.Pipeline.Validation;
using Xunit;

namespace Hermes.Tests;

public sealed class Phase4AgentPatchTests
{
    private static PipelineGraphValidator CreateValidator() =>
        new([
            new TriggerManualNode(),
            new SqliteSourceNode(),
            new BusinessLogicTransformNode(),
            new DatabricksDestinationNode(),
            new ActionEndNode()
        ]);

    [Fact]
    public async Task PatchApplier_UpdateTransformRules_ProducesValidPipeline()
    {
        var baseGraph = PipelineModuleExtensions.BuildStarterGraph(Guid.NewGuid(), Guid.NewGuid());
        var updated = PipelinePatchApplier.Apply(baseGraph,
        [
            new PatchOperationDto(
                Op: "update_node",
                NodeId: "transform-1",
                Configuration: new Dictionary<string, object?>
                {
                    ["rulesJson"] = "[{\"op\":\"rename\",\"from\":\"id\",\"to\":\"customer_id\"},{\"op\":\"lowercase\",\"column\":\"email\"}]"
                })
        ]);

        var validator = CreateValidator();
        var result = await validator.ValidateAsync(updated, TestContext.Current.CancellationToken);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var transform = updated.Nodes.Single(n => n.Id == "transform-1");
        Assert.Contains("lowercase", transform.Configuration["rulesJson"]?.ToString());
    }

    [Fact]
    public void PatchApplier_AddAndConnectNode_AppendsNodeAndEdge()
    {
        var baseGraph = PipelineModuleExtensions.BuildStarterGraph(Guid.NewGuid(), Guid.NewGuid());
        var updated = PipelinePatchApplier.Apply(baseGraph,
        [
            new PatchOperationDto(
                Op: "add_node",
                NodeId: "transform-2",
                NodeType: "transform.business_logic",
                Configuration: new Dictionary<string, object?> { ["rulesJson"] = "[]" }),
            new PatchOperationDto(
                Op: "connect_nodes",
                SourceNodeId: "transform-1",
                SourcePort: "out",
                TargetNodeId: "transform-2",
                TargetPort: "in")
        ]);

        Assert.Equal(6, updated.Nodes.Count);
        Assert.Contains(updated.Edges, e => e.SourceNodeId == "transform-1" && e.TargetNodeId == "transform-2");
    }

    [Fact]
    public void PatchApplier_RemoveNode_RemovesIncidentEdges()
    {
        var baseGraph = PipelineModuleExtensions.BuildStarterGraph(Guid.NewGuid(), Guid.NewGuid());
        var updated = PipelinePatchApplier.Apply(baseGraph,
        [
            new PatchOperationDto(Op: "remove_node", NodeId: "transform-1")
        ]);

        Assert.DoesNotContain(updated.Nodes, n => n.Id == "transform-1");
        Assert.DoesNotContain(updated.Edges, e => e.SourceNodeId == "transform-1" || e.TargetNodeId == "transform-1");
    }
}
