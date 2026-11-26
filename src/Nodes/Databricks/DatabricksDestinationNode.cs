using System.ComponentModel.DataAnnotations;
using Hermes.Contracts;
using Hermes.Nodes.Core;
using ValidationResult = Hermes.Nodes.Core.ValidationResult;

namespace Hermes.Nodes.Databricks;

public sealed class DatabricksDestinationConfig
{
    [Required]
    public string ConnectionRef { get; set; } = string.Empty;

    [Required]
    public string WarehouseId { get; set; } = string.Empty;

    [Required]
    public string Catalog { get; set; } = "hermes";

    [Required]
    public string Schema { get; set; } = "raw";

    [Required]
    public string Table { get; set; } = "customers";

    [Required]
    public string WriteMode { get; set; } = "merge";

    public string? MergeKeys { get; set; }
}

public sealed class DatabricksDestinationNode : IWorkflowNode
{
    private static readonly NodeDefinition NodeDescriptor = new(
        Type: "destination.databricks",
        Version: "1.0.0",
        DisplayName: "Databricks Destination",
        Category: "Destination",
        Description: "Loads and merges transformed records into Databricks via SQL Statement Execution API.",
        ExecutorKey: TemporalTaskQueues.DestinationWorkers,
        InputPorts: [new PortDefinition("in", "dataset", Required: true)],
        OutputPorts: [new PortDefinition("out", "control", Required: false)],
        Capabilities: ["execute"],
        ConfigSchemaJson: NodeSchemaHelper.GenerateJsonSchema<DatabricksDestinationConfig>(),
        UiSchema:
        [
            new UiFieldDescriptor("connectionRef", "Connection Reference", "text", Required: true, DefaultValue: "databricks-default", Description: "Secret-backed connection reference name"),
            new UiFieldDescriptor("warehouseId", "SQL Warehouse ID", "text", Required: true, Description: "Target Databricks SQL Warehouse ID"),
            new UiFieldDescriptor("catalog", "Catalog", "text", Required: true, DefaultValue: "hermes"),
            new UiFieldDescriptor("schema", "Schema", "text", Required: true, DefaultValue: "raw"),
            new UiFieldDescriptor("table", "Table", "text", Required: true, DefaultValue: "customers"),
            new UiFieldDescriptor("writeMode", "Write Mode", "select", Required: true, DefaultValue: "merge", Options: ["merge", "append", "overwrite"]),
            new UiFieldDescriptor("mergeKeys", "Merge Keys (comma-separated)", "text", DefaultValue: "customer_id", Description: "Required when writeMode is merge")
        ]);

    public string Type => NodeDescriptor.Type;
    public NodeDefinition Descriptor => NodeDescriptor;

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(NodeSchemaHelper.GetString(context.Configuration, "connectionRef")))
            errors.Add("Databricks connectionRef is required.");
        if (string.IsNullOrWhiteSpace(NodeSchemaHelper.GetString(context.Configuration, "warehouseId")))
            errors.Add("Databricks warehouseId is required.");
        if (string.IsNullOrWhiteSpace(NodeSchemaHelper.GetString(context.Configuration, "catalog")))
            errors.Add("Databricks catalog is required.");
        if (string.IsNullOrWhiteSpace(NodeSchemaHelper.GetString(context.Configuration, "schema")))
            errors.Add("Databricks schema is required.");
        if (string.IsNullOrWhiteSpace(NodeSchemaHelper.GetString(context.Configuration, "table")))
            errors.Add("Databricks target table is required.");

        var writeMode = NodeSchemaHelper.GetString(context.Configuration, "writeMode") ?? "merge";
        if (string.Equals(writeMode, "merge", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(NodeSchemaHelper.GetString(context.Configuration, "mergeKeys")))
        {
            errors.Add("Databricks mergeKeys is required when writeMode is merge.");
        }

        return Task.FromResult(errors.Count == 0
            ? ValidationResult.Success()
            : new ValidationResult(false, errors));
    }

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodeResult(true, 0, Summary: "Databricks load stub"));
}
