using System.ComponentModel.DataAnnotations;
using Hermes.Contracts;
using Hermes.Nodes.Core;
using ValidationResult = Hermes.Nodes.Core.ValidationResult;

namespace Hermes.Nodes.Start;

public sealed class TriggerManualConfig
{
    public string? RunLabel { get; set; }
    public string? ParametersJson { get; set; }
}

public sealed class TriggerManualNode : IWorkflowNode
{
    private static readonly NodeDefinition NodeDescriptor = new(
        Type: "trigger.manual",
        Version: "1.0.0",
        DisplayName: "Manual Trigger",
        Category: "Trigger",
        Description: "Starts pipeline execution manually with optional run parameters.",
        ExecutorKey: TemporalTaskQueues.ActionWorkers,
        InputPorts: [],
        OutputPorts: [new PortDefinition("out", "control", Required: true)],
        Capabilities: ["execute"],
        ConfigSchemaJson: NodeSchemaHelper.GenerateJsonSchema<TriggerManualConfig>(),
        UiSchema:
        [
            new UiFieldDescriptor("runLabel", "Run Label", "text", DefaultValue: "manual-run", Description: "Optional label for this run"),
            new UiFieldDescriptor("parametersJson", "Run Parameters (JSON)", "textarea", DefaultValue: "{}", Description: "Optional JSON object of run parameters")
        ]);

    public string Type => NodeDescriptor.Type;
    public NodeDefinition Descriptor => NodeDescriptor;

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(ValidationResult.Success());

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodeResult(true, 0, Summary: "Manual trigger started"));
}
