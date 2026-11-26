using Hermes.Contracts;
using Hermes.Nodes.Core;

namespace Hermes.Nodes.End;

public sealed class ActionEndConfig
{
    public bool EmitSummaryNotification { get; set; } = true;
}

public sealed class ActionEndNode : IWorkflowNode
{
    private static readonly NodeDefinition NodeDescriptor = new(
        Type: "action.end",
        Version: "1.0.0",
        DisplayName: "End Action",
        Category: "Action",
        Description: "Finalizes run summary, record counts, and completion status.",
        ExecutorKey: TemporalTaskQueues.ActionWorkers,
        InputPorts: [new PortDefinition("in", "control", Required: true)],
        OutputPorts: [],
        Capabilities: ["execute"],
        ConfigSchemaJson: NodeSchemaHelper.GenerateJsonSchema<ActionEndConfig>(),
        UiSchema:
        [
            new UiFieldDescriptor("emitSummaryNotification", "Emit Completion Summary", "checkbox", DefaultValue: "true")
        ]);

    public string Type => NodeDescriptor.Type;
    public NodeDefinition Descriptor => NodeDescriptor;

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(ValidationResult.Success());

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodeResult(true, 0, Summary: "Pipeline execution completed"));
}
