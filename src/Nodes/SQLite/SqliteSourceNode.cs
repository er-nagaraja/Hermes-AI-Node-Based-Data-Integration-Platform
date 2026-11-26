using System.ComponentModel.DataAnnotations;
using Hermes.Contracts;
using Hermes.Nodes.Core;
using ValidationResult = Hermes.Nodes.Core.ValidationResult;

namespace Hermes.Nodes.SQLite;

public sealed class SqliteSourceConfig
{
    [Required]
    public string SnapshotPath { get; set; } = string.Empty;

    [Required]
    public string TableOrQuery { get; set; } = "customers";

    public int BatchSize { get; set; } = 1000;
}

public sealed class SqliteSourceNode : IWorkflowNode
{
    private static readonly NodeDefinition NodeDescriptor = new(
        Type: "source.sqlite",
        Version: "1.0.0",
        DisplayName: "SQLite Source",
        Category: "Source",
        Description: "Reads an uploaded SQLite snapshot read-only and extracts typed row batches.",
        ExecutorKey: TemporalTaskQueues.SourceWorkers,
        InputPorts: [new PortDefinition("in", "control", Required: false)],
        OutputPorts: [new PortDefinition("out", "dataset", Required: true)],
        Capabilities: ["preview", "execute", "schema"],
        ConfigSchemaJson: NodeSchemaHelper.GenerateJsonSchema<SqliteSourceConfig>(),
        UiSchema:
        [
            new UiFieldDescriptor("snapshotPath", "SQLite Snapshot Path", "text", Required: true, Description: "Path or upload reference inside dataset storage"),
            new UiFieldDescriptor("tableOrQuery", "Table or Read-Only Query", "text", Required: true, DefaultValue: "customers", Description: "Source table name or SELECT query"),
            new UiFieldDescriptor("batchSize", "Batch Size", "number", DefaultValue: "1000", Description: "Rows per extraction batch")
        ]);

    public string Type => NodeDescriptor.Type;
    public NodeDefinition Descriptor => NodeDescriptor;

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(NodeSchemaHelper.GetString(context.Configuration, "snapshotPath")))
            errors.Add("SQLite snapshotPath is required.");

        if (string.IsNullOrWhiteSpace(NodeSchemaHelper.GetString(context.Configuration, "tableOrQuery")))
            errors.Add("SQLite tableOrQuery is required.");

        var batchSize = NodeSchemaHelper.GetInt(context.Configuration, "batchSize");
        if (batchSize is <= 0)
            errors.Add("SQLite batchSize must be greater than 0.");

        return Task.FromResult(errors.Count == 0
            ? ValidationResult.Success()
            : new ValidationResult(false, errors));
    }

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodeResult(true, 0, Summary: "SQLite extraction stub"));
}
