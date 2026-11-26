using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hermes.Contracts;
using Hermes.Nodes.Core;
using Microsoft.Extensions.Configuration;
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
    public bool AllowOverwrite { get; set; }
}

public sealed partial class DatabricksDestinationNode : IWorkflowNode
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
            new UiFieldDescriptor("mergeKeys", "Merge Keys (comma-separated)", "text", DefaultValue: "customer_id", Description: "Required when writeMode is merge"),
            new UiFieldDescriptor("allowOverwrite", "Authorize Destructive Overwrite", "checkbox", DefaultValue: "false", Description: "Required when writeMode is overwrite")
        ]);

    private readonly IHttpClientFactory? _httpClientFactory;
    private readonly IConfiguration? _configuration;

    public DatabricksDestinationNode(IHttpClientFactory? httpClientFactory = null, IConfiguration? configuration = null)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
    }

    public string Type => NodeDescriptor.Type;
    public NodeDefinition Descriptor => NodeDescriptor;

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(NodeSchemaHelper.GetString(context.Configuration, "connectionRef")))
            errors.Add("Databricks connectionRef is required.");
        if (string.IsNullOrWhiteSpace(NodeSchemaHelper.GetString(context.Configuration, "warehouseId")))
            errors.Add("Databricks warehouseId is required.");

        ValidateIdentifier(NodeSchemaHelper.GetString(context.Configuration, "catalog"), "catalog", errors);
        ValidateIdentifier(NodeSchemaHelper.GetString(context.Configuration, "schema"), "schema", errors);
        ValidateIdentifier(NodeSchemaHelper.GetString(context.Configuration, "table"), "table", errors);

        var writeMode = (NodeSchemaHelper.GetString(context.Configuration, "writeMode") ?? "merge").Trim().ToLowerInvariant();
        if (writeMode == "merge" && ParseMergeKeys(NodeSchemaHelper.GetString(context.Configuration, "mergeKeys")).Count == 0)
        {
            errors.Add("Databricks mergeKeys is required when writeMode is merge.");
        }

        if (writeMode == "overwrite")
        {
            var allowOverwrite = bool.TryParse(NodeSchemaHelper.GetString(context.Configuration, "allowOverwrite"), out var allowed) && allowed;
            if (!allowOverwrite)
                errors.Add("Destructive overwrite requires explicit authorization (allowOverwrite = true).");
        }

        return Task.FromResult(errors.Count == 0
            ? ValidationResult.Success()
            : new ValidationResult(false, errors));
    }

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct)
    {
        var validation = await ValidateAsync(context, ct);
        if (!validation.IsValid)
            throw new InvalidOperationException(string.Join("; ", validation.Errors));

        if (string.IsNullOrWhiteSpace(context.InputDatasetRef))
            throw new InvalidOperationException("DatabricksDestinationNode requires an InputDatasetRef.");

        var root = string.IsNullOrWhiteSpace(context.DatasetRootPath)
            ? Path.Combine(Path.GetTempPath(), "hermes-datasets")
            : context.DatasetRootPath;

        var dataset = await StagedDatasetStore.ReadAsync(root, context.InputDatasetRef, ct);
        var catalog = NodeSchemaHelper.GetString(context.Configuration, "catalog")!;
        var schema = NodeSchemaHelper.GetString(context.Configuration, "schema")!;
        var table = NodeSchemaHelper.GetString(context.Configuration, "table")!;
        var writeMode = (NodeSchemaHelper.GetString(context.Configuration, "writeMode") ?? "merge").Trim().ToLowerInvariant();
        var mergeKeys = ParseMergeKeys(NodeSchemaHelper.GetString(context.Configuration, "mergeKeys"));

        if (writeMode == "merge")
            ValidateUniqueMergeKeys(dataset.Rows, mergeKeys);

        var statements = BuildStatements(catalog, schema, table, writeMode, mergeKeys, context.RunId, dataset);

        var host = _configuration?["Databricks:Host"];
        var token = _configuration?["Databricks:Token"];
        var warehouseId = NodeSchemaHelper.GetString(context.Configuration, "warehouseId");
        if (string.IsNullOrWhiteSpace(warehouseId) || warehouseId == "demo-warehouse")
            warehouseId = _configuration?["Databricks:WarehouseId"] ?? warehouseId;

        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(warehouseId))
        {
            return new NodeResult(
                Succeeded: true,
                RowsProcessed: dataset.Rows.Count,
                OutputDatasetRef: context.InputDatasetRef,
                Summary: $"Dry-run validated {dataset.Rows.Count} rows -> {catalog}.{schema}.{table} (mode={writeMode}, statements={statements.Count}). Configure Databricks:Host, WarehouseId, and Token for live execution.");
        }

        var client = _httpClientFactory?.CreateClient("Databricks") ?? new HttpClient();
        foreach (var sql in statements)
        {
            await ExecuteSqlStatementAsync(client, host.TrimEnd('/'), token, warehouseId, sql, ct);
        }

        return new NodeResult(
            Succeeded: true,
            RowsProcessed: dataset.Rows.Count,
            OutputDatasetRef: context.InputDatasetRef,
            Summary: $"Loaded {dataset.Rows.Count} rows into {catalog}.{schema}.{table} (mode={writeMode}).");
    }

    public static void ValidateUniqueMergeKeys(
        IReadOnlyList<Dictionary<string, object?>> rows,
        IReadOnlyList<string> mergeKeys)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var keyParts = new string[mergeKeys.Count];
            for (var k = 0; k < mergeKeys.Count; k++)
            {
                var keyCol = mergeKeys[k];
                if (!row.TryGetValue(keyCol, out var val) || val is null || string.IsNullOrWhiteSpace(val.ToString()))
                    throw new InvalidOperationException($"Row {i} has null or empty merge key '{keyCol}'.");

                keyParts[k] = $"{keyCol}={val}";
            }

            var composite = string.Join("|", keyParts);
            if (!seen.Add(composite))
                throw new InvalidOperationException($"Duplicate merge key detected before Databricks merge: {composite}");
        }
    }

    public static IReadOnlyList<string> BuildStatements(
        string catalog,
        string schema,
        string table,
        string writeMode,
        IReadOnlyList<string> mergeKeys,
        Guid runId,
        StagedDataset dataset)
    {
        var statements = new List<string>();
        var fullTarget = $"`{catalog}`.`{schema}`.`{table}`";
        statements.Add($"CREATE SCHEMA IF NOT EXISTS `{catalog}`.`{schema}`");

        if (dataset.Schema.Count == 0)
            return statements;

        var colDefs = string.Join(", ", dataset.Schema.Select(c => $"`{c.Name}` {MapToDatabricksType(c.DataType)}"));
        statements.Add($"CREATE TABLE IF NOT EXISTS {fullTarget} ({colDefs})");

        if (dataset.Rows.Count == 0)
            return statements;

        var columns = dataset.Schema.Select(c => c.Name).ToList();
        if (writeMode == "overwrite")
        {
            statements.Add($"TRUNCATE TABLE {fullTarget}");
            statements.AddRange(BuildInsertBatches(fullTarget, columns, dataset.Rows));
            return statements;
        }

        if (writeMode == "append")
        {
            statements.AddRange(BuildInsertBatches(fullTarget, columns, dataset.Rows));
            return statements;
        }

        // Idempotent staging table + MERGE INTO
        var stageTable = $"`{catalog}`.`{schema}`.`__hermes_stage_{table}_{runId:N}`";
        statements.Add($"CREATE OR REPLACE TABLE {stageTable} ({colDefs})");
        statements.AddRange(BuildInsertBatches(stageTable, columns, dataset.Rows));

        var onClause = string.Join(" AND ", mergeKeys.Select(k => $"t.`{k}` = s.`{k}`"));
        var nonKeys = columns.Where(c => !mergeKeys.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
        var updateClause = nonKeys.Count > 0
            ? "WHEN MATCHED THEN UPDATE SET " + string.Join(", ", nonKeys.Select(c => $"t.`{c}` = s.`{c}`"))
            : string.Empty;
        var insertCols = string.Join(", ", columns.Select(c => $"`{c}`"));
        var insertVals = string.Join(", ", columns.Select(c => $"s.`{c}`"));

        statements.Add($"MERGE INTO {fullTarget} AS t USING {stageTable} AS s ON {onClause} {updateClause} WHEN NOT MATCHED THEN INSERT ({insertCols}) VALUES ({insertVals})");
        statements.Add($"DROP TABLE IF EXISTS {stageTable}");

        return statements;
    }

    private static IEnumerable<string> BuildInsertBatches(
        string targetTable,
        IReadOnlyList<string> columns,
        IReadOnlyList<Dictionary<string, object?>> rows)
    {
        const int batchSize = 200;
        var colList = string.Join(", ", columns.Select(c => $"`{c}`"));
        for (var i = 0; i < rows.Count; i += batchSize)
        {
            var batch = rows.Skip(i).Take(batchSize);
            var values = string.Join(", ", batch.Select(row =>
                "(" + string.Join(", ", columns.Select(c => FormatSqlLiteral(row.TryGetValue(c, out var v) ? v : null))) + ")"));
            yield return $"INSERT INTO {targetTable} ({colList}) VALUES {values}";
        }
    }

    private static string MapToDatabricksType(string sqliteOrGenericType) =>
        sqliteOrGenericType.ToUpperInvariant() switch
        {
            "INTEGER" or "INT" or "INT64" => "BIGINT",
            "REAL" or "DOUBLE" or "FLOAT" or "NUMERIC" => "DOUBLE",
            "BOOLEAN" or "BOOL" => "BOOLEAN",
            _ => "STRING"
        };

    private static string FormatSqlLiteral(object? value)
    {
        if (value is null)
            return "NULL";

        return value switch
        {
            bool b => b ? "TRUE" : "FALSE",
            int or long or double or float or decimal => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "NULL",
            _ => "'" + value.ToString()!.Replace("'", "''") + "'"
        };
    }

    private static async Task ExecuteSqlStatementAsync(
        HttpClient client,
        string host,
        string token,
        string warehouseId,
        string sql,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{host}/api/2.0/sql/statements");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new
        {
            warehouse_id = warehouseId,
            statement = sql,
            wait_timeout = "30s",
            on_wait_timeout = "CONTINUE"
        });

        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var state = doc.RootElement.GetProperty("status").GetProperty("state").GetString();
        var statementId = doc.RootElement.GetProperty("statement_id").GetString();

        while (state is "PENDING" or "RUNNING")
        {
            await Task.Delay(500, ct);
            using var pollReq = new HttpRequestMessage(HttpMethod.Get, $"{host}/api/2.0/sql/statements/{statementId}");
            pollReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var pollRes = await client.SendAsync(pollReq, ct);
            pollRes.EnsureSuccessStatusCode();
            using var pollDoc = await JsonDocument.ParseAsync(await pollRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            state = pollDoc.RootElement.GetProperty("status").GetProperty("state").GetString();
            if (state is "FAILED" or "CANCELED" or "CLOSED")
            {
                var err = pollDoc.RootElement.GetProperty("status").ToString();
                throw new InvalidOperationException($"Databricks statement failed ({state}): {err}");
            }
        }

        if (state is "FAILED" or "CANCELED")
            throw new InvalidOperationException($"Databricks statement failed with state '{state}'.");
    }

    private static List<string> ParseMergeKeys(string? mergeKeysRaw) =>
        string.IsNullOrWhiteSpace(mergeKeysRaw)
            ? []
            : mergeKeysRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static void ValidateIdentifier(string? value, string fieldName, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
            errors.Add($"Databricks {fieldName} is required.");
        else if (!IdentifierRegex().IsMatch(value.Trim()))
            errors.Add($"Databricks {fieldName} must be an alphanumeric/underscore identifier.");
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierRegex();
}
