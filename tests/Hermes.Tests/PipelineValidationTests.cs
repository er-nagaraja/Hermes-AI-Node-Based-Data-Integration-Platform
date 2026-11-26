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

public sealed class PipelineValidationTests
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
    public void AllFiveNodes_ExposeDescriptorsWithJsonSchemaAndUiSchema()
    {
        IWorkflowNode[] nodes =
        [
            new TriggerManualNode(),
            new SqliteSourceNode(),
            new BusinessLogicTransformNode(),
            new DatabricksDestinationNode(),
            new ActionEndNode()
        ];

        Assert.All(nodes, node =>
        {
            Assert.False(string.IsNullOrWhiteSpace(node.Descriptor.ConfigSchemaJson));
            Assert.Contains("\"properties\"", node.Descriptor.ConfigSchemaJson, StringComparison.OrdinalIgnoreCase);
            Assert.NotEmpty(node.Descriptor.UiSchema);
            Assert.False(string.IsNullOrWhiteSpace(node.Descriptor.ExecutorKey));
        });
    }

    [Fact]
    public async Task StarterGraph_PassesDagAndConfigValidation()
    {
        var validator = CreateValidator();
        var graph = PipelineModuleExtensions.BuildStarterGraph(Guid.NewGuid(), Guid.NewGuid());

        var result = await validator.ValidateAsync(graph, CancellationToken.None);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(["start-1", "sqlite-1", "transform-1", "dbx-1", "end-1"], result.TopologicalOrder);
    }

    [Fact]
    public async Task GraphWithCycle_FailsValidation()
    {
        var validator = CreateValidator();
        var starter = PipelineModuleExtensions.BuildStarterGraph(Guid.NewGuid(), Guid.NewGuid());
        var cyclic = starter with
        {
            Edges =
            [
                .. starter.Edges,
                new PipelineEdge("e-cycle", "dbx-1", "out", "sqlite-1", "in")
            ]
        };

        var result = await validator.ValidateAsync(cyclic, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("cycle", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GraphWithDisconnectedNode_FailsValidation()
    {
        var validator = CreateValidator();
        var starter = PipelineModuleExtensions.BuildStarterGraph(Guid.NewGuid(), Guid.NewGuid());
        var disconnected = starter with
        {
            Nodes =
            [
                .. starter.Nodes,
                new NodeInstance("orphan-1", "transform.business_logic", "1.0.0", new() { ["rulesJson"] = "[]" }, new CanvasPosition(100, 300))
            ]
        };

        var result = await validator.ValidateAsync(disconnected, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("not reachable", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GraphWithIncompatiblePortDataKind_FailsValidation()
    {
        var validator = CreateValidator();
        var graph = new PipelineGraph(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Invalid Port Kind",
            1,
            [
                new NodeInstance("start-1", "trigger.manual", "1.0.0", new(), new CanvasPosition(0, 0)),
                new NodeInstance("transform-1", "transform.business_logic", "1.0.0", new() { ["rulesJson"] = "[]" }, new CanvasPosition(200, 0)),
                new NodeInstance("end-1", "action.end", "1.0.0", new(), new CanvasPosition(400, 0))
            ],
            [
                new PipelineEdge("e-1", "start-1", "out", "transform-1", "in"),
                new PipelineEdge("e-2", "transform-1", "out", "end-1", "in")
            ]);

        var result = await validator.ValidateAsync(graph, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Incompatible ports", StringComparison.OrdinalIgnoreCase));
    }
}
