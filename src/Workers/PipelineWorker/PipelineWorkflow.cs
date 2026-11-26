using Hermes.Contracts;
using Temporalio.Workflows;

namespace Hermes.Workers.Pipeline;

[Workflow]
public class PipelineWorkflow
{
    [WorkflowRun]
    public Task<string> RunAsync(PipelineGraph graph)
    {
        return Task.FromResult($"Pipeline {graph.Name} (v{graph.Version}) initialized with {graph.Nodes.Count} nodes.");
    }
}
