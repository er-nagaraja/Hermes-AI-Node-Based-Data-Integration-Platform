using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Hermes.Contracts;
using Hermes.Nodes.Core;
using Microsoft.Data.Sqlite;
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

public sealed partial class SqliteSourceNode : IWorkflowNode
{
    private const long MaxSnapshotBytes = 250L * 1024 * 1024;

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
            new UiFieldDescriptor("snapshotPath", "SQLite Snapshot Path", "text", Required: true, Description: "Uploaded snapshot filename/ref inside dataset storage"),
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

        var tableOrQuery = NodeSchemaHelper.GetString(context.Configuration, "tableOrQuery");
        if (string.IsNullOrWhiteSpace(tableOrQuery))
        {
            errors.Add("SQLite tableOrQuery is required.");
        }
        else if (!IsSafeTableOrReadOnlyQuery(tableOrQuery, out var queryError))
        {
            errors.Add(queryError!);
        }

        var batchSize = NodeSchemaHelper.GetInt(context.Configuration, "batchSize") ?? 1000;
        if (batchSize <= 0)
            errors.Add("SQLite batchSize must be greater than 0.");

        return Task.FromResult(errors.Count == 0
            ? ValidationResult.Success()
            : new ValidationResult(false, errors));
    }

    public async Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct)
    {
        var dataset = await ExtractInternalAsync(context, maxRows: 25, ct);
        return new NodePreview(
            dataset.Schema,
            dataset.Rows.Cast<IReadOnlyDictionary<string, object?>>().ToList());
    }

    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct)
    {
        var dataset = await ExtractInternalAsync(context, maxRows: null, ct);
        var root = ResolveDatasetRoot(context.DatasetRootPath);
        var outputRef = await StagedDatasetStore.WriteAsync(root, context.RunId, context.NodeId, dataset, ct);

        return new NodeResult(
            Succeeded: true,
            RowsProcessed: dataset.Rows.Count,
            OutputDatasetRef: outputRef,
            Summary: $"Extracted {dataset.Rows.Count} rows ({dataset.Schema.Count} columns) from SQLite.");
    }

    public static async Task<IReadOnlyList<string>> DiscoverTablesAsync(string dbFilePath, CancellationToken ct = default)
    {
        await using var conn = OpenReadOnly(dbFilePath);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type IN ('table', 'view') AND name NOT LIKE 'sqlite_%' ORDER BY name;";
        var tables = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            tables.Add(reader.GetString(0));

        return tables;
    }

    private async Task<StagedDataset> ExtractInternalAsync(NodeContext context, int? maxRows, CancellationToken ct)
    {
        var snapshotPath = NodeSchemaHelper.GetString(context.Configuration, "snapshotPath")
            ?? throw new InvalidOperationException("SQLite snapshotPath is required.");
        var tableOrQuery = NodeSchemaHelper.GetString(context.Configuration, "tableOrQuery")
            ?? throw new InvalidOperationException("SQLite tableOrQuery is required.");

        var sql = BuildReadOnlySql(tableOrQuery, maxRows);
        var fullPath = ResolveSnapshotFile(context.DatasetRootPath, snapshotPath);

        var fileInfo = new FileInfo(fullPath);
        if (!fileInfo.Exists)
            throw new FileNotFoundException($"SQLite snapshot '{snapshotPath}' not found.", fullPath);
        if (fileInfo.Length > MaxSnapshotBytes)
            throw new InvalidOperationException($"SQLite snapshot exceeds maximum allowed size ({MaxSnapshotBytes} bytes).");

        await using var conn = OpenReadOnly(fullPath);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var schema = new List<ColumnSchema>(reader.FieldCount);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            schema.Add(new ColumnSchema(
                reader.GetName(i),
                reader.GetDataTypeName(i) is { Length: > 0 } dt ? dt : "TEXT",
                Nullable: true));
        }

        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
                row[schema[i].Name] = reader.IsDBNull(i) ? null : reader.GetValue(i);

            rows.Add(row);
        }

        return new StagedDataset(schema, rows);
    }

    private static SqliteConnection OpenReadOnly(string fullPath)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        };
        return new SqliteConnection(csb.ConnectionString);
    }

    private static string ResolveSnapshotFile(string? datasetRootPath, string snapshotPath)
    {
        if (Path.IsPathRooted(snapshotPath))
        {
            if (string.IsNullOrWhiteSpace(datasetRootPath))
                return Path.GetFullPath(snapshotPath);

            var fullRoot = Path.GetFullPath(datasetRootPath);
            var fullTarget = Path.GetFullPath(snapshotPath);
            if (!fullTarget.StartsWith(fullRoot, StringComparison.Ordinal))
                throw new InvalidOperationException("Absolute SQLite snapshot path is outside dataset storage root.");
            return fullTarget;
        }

        return StagedDatasetStore.ResolveSafePath(ResolveDatasetRoot(datasetRootPath), snapshotPath);
    }

    private static string ResolveDatasetRoot(string? datasetRootPath) =>
        string.IsNullOrWhiteSpace(datasetRootPath)
            ? Path.Combine(Path.GetTempPath(), "hermes-datasets")
            : datasetRootPath;

    private static string BuildReadOnlySql(string tableOrQuery, int? maxRows)
    {
        if (!IsSafeTableOrReadOnlyQuery(tableOrQuery, out var error))
            throw new InvalidOperationException(error);

        var trimmed = tableOrQuery.Trim();
        var baseSql = IdentifierRegex().IsMatch(trimmed)
            ? $"SELECT * FROM \"{trimmed}\""
            : trimmed;

        return maxRows.HasValue
            ? $"SELECT * FROM ({baseSql}) AS _hermes_preview LIMIT {maxRows.Value};"
            : baseSql + ";";
    }

    private static bool IsSafeTableOrReadOnlyQuery(string input, out string? error)
    {
        var trimmed = input.Trim();
        if (IdentifierRegex().IsMatch(trimmed))
        {
            error = null;
            return true;
        }

        if (trimmed.Contains(';'))
        {
            error = "SQLite query must not contain semicolons or multiple statements.";
            return false;
        }

        if (!trimmed.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase)
            && !trimmed.StartsWith("WITH ", StringComparison.OrdinalIgnoreCase))
        {
            error = "SQLite tableOrQuery must be a table name or a read-only SELECT/WITH query.";
            return false;
        }

        if (ForbiddenSqlRegex().IsMatch(trimmed))
        {
            error = "SQLite query contains forbidden non-read-only keywords.";
            return false;
        }

        error = null;
        return true;
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex(@"\b(INSERT|UPDATE|DELETE|DROP|ALTER|CREATE|ATTACH|DETACH|PRAGMA|REPLACE|VACUUM)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenSqlRegex();
}
