using System.ComponentModel.DataAnnotations;
using Hermes.Contracts;
using Hermes.Nodes.Core;
using ValidationResult = Hermes.Nodes.Core.ValidationResult;

namespace Hermes.Nodes.BusinessLogic;

public sealed class BusinessLogicTransformConfig
{
    [Required]
    public string RulesJson { get; set; } = "[]";

    public string TimestampTimezone { get; set; } = "UTC";
    public string ErrorPolicy { get; set; } = "fail";
}

public sealed class BusinessLogicTransformNode : IWorkflowNode
{
    private static readonly NodeDefinition NodeDescriptor = new(
        Type: "transform.business_logic",
        Version: "1.0.0",
        DisplayName: "Business Logic",
        Category: "Transform",
        Description: "Applies declarative rename, merge, cast, filter, derive, and drop column rules.",
        ExecutorKey: TemporalTaskQueues.TransformWorkers,
        InputPorts: [new PortDefinition("in", "dataset", Required: true)],
        OutputPorts: [new PortDefinition("out", "dataset", Required: true)],
        Capabilities: ["preview", "execute"],
        ConfigSchemaJson: NodeSchemaHelper.GenerateJsonSchema<BusinessLogicTransformConfig>(),
        UiSchema:
        [
            new UiFieldDescriptor("rulesJson", "Transformation Rules (JSON)", "textarea", Required: true, DefaultValue: "[]", Description: "Declarative list of rename/combine/filter/cast/derive/drop operations"),
            new UiFieldDescriptor("timestampTimezone", "Timestamp Timezone", "text", DefaultValue: "UTC", Description: "IANA or UTC timezone for timestamp casts"),
            new UiFieldDescriptor("errorPolicy", "Cast Error Policy", "select", DefaultValue: "fail", Options: ["fail", "null", "skip"], Description: "How invalid type conversions are handled")
        ]);

    public string Type => NodeDescriptor.Type;
    public NodeDefinition Descriptor => NodeDescriptor;

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct)
    {
        var rules = NodeSchemaHelper.GetString(context.Configuration, "rulesJson");
        if (string.IsNullOrWhiteSpace(rules))
            return Task.FromResult(ValidationResult.Failure("Business logic rulesJson is required."));

        return Task.FromResult(ValidationResult.Success());
    }

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodeResult(true, 0, Summary: "Business logic transform stub"));
}
