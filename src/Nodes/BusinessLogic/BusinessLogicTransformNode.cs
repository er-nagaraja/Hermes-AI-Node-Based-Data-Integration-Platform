using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using Hermes.Contracts;
using Hermes.Nodes.Core;
using ValidationResult = Hermes.Nodes.Core.ValidationResult;

namespace Hermes.Nodes.BusinessLogic;

public sealed class TransformRule
{
    public string Op { get; set; } = string.Empty;
    public string? From { get; set; }
    public string? To { get; set; }
    public string? Column { get; set; }
    public List<string>? Sources { get; set; }
    public List<string>? Columns { get; set; }
    public string? Separator { get; set; }
    public object? Value { get; set; }
    public string? Operator { get; set; }
    public string? Timezone { get; set; }
    public string? ErrorPolicy { get; set; }
}

public sealed class BusinessLogicTransformConfig
{
    [Required]
    public string RulesJson { get; set; } = "[]";

    public string TimestampTimezone { get; set; } = "UTC";
    public string ErrorPolicy { get; set; } = "fail";
}

public sealed class BusinessLogicTransformNode : IWorkflowNode
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly NodeDefinition NodeDescriptor = new(
        Type: "transform.business_logic",
        Version: "1.0.0",
        DisplayName: "Business Logic",
        Category: "Transform",
        Description: "Applies declarative rename, combine, cast, filter, derive, and drop column rules.",
        ExecutorKey: TemporalTaskQueues.TransformWorkers,
        InputPorts: [new PortDefinition("in", "dataset", Required: true)],
        OutputPorts: [new PortDefinition("out", "dataset", Required: true)],
        Capabilities: ["preview", "execute"],
        ConfigSchemaJson: NodeSchemaHelper.GenerateJsonSchema<BusinessLogicTransformConfig>(),
        UiSchema:
        [
            new UiFieldDescriptor("rulesJson", "Transformation Rules (JSON)", "textarea", Required: true, DefaultValue: "[]", Description: "Declarative list of rename/combine/lowercase/filter_not_empty/cast_timestamp/derive/drop rules"),
            new UiFieldDescriptor("timestampTimezone", "Timestamp Timezone", "text", DefaultValue: "UTC", Description: "IANA or UTC timezone for timestamp casts"),
            new UiFieldDescriptor("errorPolicy", "Cast Error Policy", "select", DefaultValue: "fail", Options: ["fail", "null", "skip"], Description: "How invalid type conversions are handled")
        ]);

    public string Type => NodeDescriptor.Type;
    public NodeDefinition Descriptor => NodeDescriptor;

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct)
    {
        var rulesRaw = NodeSchemaHelper.GetString(context.Configuration, "rulesJson");
        if (string.IsNullOrWhiteSpace(rulesRaw))
            return Task.FromResult(ValidationResult.Failure("Business logic rulesJson is required."));

        try
        {
            var rules = ParseRules(rulesRaw);
            foreach (var rule in rules)
            {
                if (string.IsNullOrWhiteSpace(rule.Op))
                    return Task.FromResult(ValidationResult.Failure("Every transformation rule must specify an 'op'."));
            }
        }
        catch (JsonException ex)
        {
            return Task.FromResult(ValidationResult.Failure($"Invalid rulesJson: {ex.Message}"));
        }

        return Task.FromResult(ValidationResult.Success());
    }

    public async Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(context.InputDatasetRef))
            return new NodePreview([], []);

        var root = ResolveDatasetRoot(context.DatasetRootPath);
        var input = await StagedDatasetStore.ReadAsync(root, context.InputDatasetRef, ct);
        var limited = new StagedDataset(input.Schema, input.Rows.Take(25).ToList());
        var output = ApplyFromContext(limited, context);

        return new NodePreview(
            output.Schema,
            output.Rows.Cast<IReadOnlyDictionary<string, object?>>().ToList());
    }

    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(context.InputDatasetRef))
            throw new InvalidOperationException("BusinessLogicTransformNode requires an InputDatasetRef.");

        var root = ResolveDatasetRoot(context.DatasetRootPath);
        var input = await StagedDatasetStore.ReadAsync(root, context.InputDatasetRef, ct);
        var output = ApplyFromContext(input, context);
        var outputRef = await StagedDatasetStore.WriteAsync(root, context.RunId, context.NodeId, output, ct);

        return new NodeResult(
            Succeeded: true,
            RowsProcessed: output.Rows.Count,
            OutputDatasetRef: outputRef,
            Summary: $"Transformed {input.Rows.Count} -> {output.Rows.Count} rows ({output.Schema.Count} columns).");
    }

    public static StagedDataset ApplyRules(
        StagedDataset input,
        IReadOnlyList<TransformRule> rules,
        string defaultTimezone = "UTC",
        string defaultErrorPolicy = "fail")
    {
        var rows = input.Rows
            .Select(r => new Dictionary<string, object?>(r, StringComparer.OrdinalIgnoreCase))
            .ToList();

        foreach (var rule in rules)
        {
            var op = rule.Op.Trim().ToLowerInvariant();
            switch (op)
            {
                case "rename":
                    ApplyRename(rows, rule);
                    break;
                case "combine":
                case "concat":
                    ApplyCombine(rows, rule);
                    break;
                case "lowercase":
                    ApplyCase(rows, rule.Column, toLower: true);
                    break;
                case "uppercase":
                    ApplyCase(rows, rule.Column, toLower: false);
                    break;
                case "trim":
                    ApplyTrim(rows, rule.Column);
                    break;
                case "filter_not_empty":
                    rows = rows.Where(r => !IsEmpty(GetRowValue(r, rule.Column))).ToList();
                    break;
                case "filter":
                    rows = ApplyFilter(rows, rule);
                    break;
                case "cast_timestamp":
                    rows = ApplyTimestampCast(rows, rule, defaultTimezone, defaultErrorPolicy);
                    break;
                case "derive":
                case "constant":
                    ApplyDerive(rows, rule);
                    break;
                case "drop":
                case "remove":
                    ApplyDrop(rows, rule);
                    break;
                default:
                    throw new InvalidOperationException($"Unsupported transformation op '{rule.Op}'.");
            }
        }

        var outputSchema = InferSchema(rows, input.Schema);
        return new StagedDataset(outputSchema, rows);
    }

    private static StagedDataset ApplyFromContext(StagedDataset input, NodeContext context)
    {
        var rulesRaw = NodeSchemaHelper.GetString(context.Configuration, "rulesJson") ?? "[]";
        var timezone = NodeSchemaHelper.GetString(context.Configuration, "timestampTimezone") ?? "UTC";
        var errorPolicy = NodeSchemaHelper.GetString(context.Configuration, "errorPolicy") ?? "fail";
        var rules = ParseRules(rulesRaw);
        return ApplyRules(input, rules, timezone, errorPolicy);
    }

    private static List<TransformRule> ParseRules(string rulesJson) =>
        JsonSerializer.Deserialize<List<TransformRule>>(rulesJson, JsonOptions) ?? [];

    private static void ApplyRename(List<Dictionary<string, object?>> rows, TransformRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.From) || string.IsNullOrWhiteSpace(rule.To))
            throw new InvalidOperationException("rename rule requires 'from' and 'to'.");

        foreach (var row in rows)
        {
            if (row.Remove(rule.From, out var val))
                row[rule.To] = val;
        }
    }

    private static void ApplyCombine(List<Dictionary<string, object?>> rows, TransformRule rule)
    {
        if (rule.Sources is null || rule.Sources.Count == 0 || string.IsNullOrWhiteSpace(rule.To))
            throw new InvalidOperationException("combine rule requires 'sources' and 'to'.");

        var separator = rule.Separator ?? " ";
        foreach (var row in rows)
        {
            var parts = rule.Sources
                .Select(s => GetRowValue(row, s)?.ToString()?.Trim())
                .Where(p => !string.IsNullOrEmpty(p));
            row[rule.To] = string.Join(separator, parts);
        }
    }

    private static void ApplyCase(List<Dictionary<string, object?>> rows, string? column, bool toLower)
    {
        if (string.IsNullOrWhiteSpace(column))
            throw new InvalidOperationException("lowercase/uppercase rule requires 'column'.");

        foreach (var row in rows)
        {
            if (row.TryGetValue(column, out var val) && val is not null)
            {
                var str = val.ToString();
                row[column] = toLower ? str?.ToLowerInvariant() : str?.ToUpperInvariant();
            }
        }
    }

    private static void ApplyTrim(List<Dictionary<string, object?>> rows, string? column)
    {
        if (string.IsNullOrWhiteSpace(column))
            throw new InvalidOperationException("trim rule requires 'column'.");

        foreach (var row in rows)
        {
            if (row.TryGetValue(column, out var val) && val is not null)
                row[column] = val.ToString()?.Trim();
        }
    }

    private static List<Dictionary<string, object?>> ApplyFilter(List<Dictionary<string, object?>> rows, TransformRule rule)
    {
        var op = (rule.Operator ?? "not_empty").Trim().ToLowerInvariant();
        var target = StagedDatasetStore.UnwrapJsonValue(rule.Value)?.ToString();
        return rows.Where(row =>
        {
            var val = GetRowValue(row, rule.Column);
            return op switch
            {
                "not_empty" => !IsEmpty(val),
                "equals" => string.Equals(val?.ToString(), target, StringComparison.OrdinalIgnoreCase),
                "not_equals" => !string.Equals(val?.ToString(), target, StringComparison.OrdinalIgnoreCase),
                "contains" => val?.ToString()?.Contains(target ?? string.Empty, StringComparison.OrdinalIgnoreCase) == true,
                _ => throw new InvalidOperationException($"Unsupported filter operator '{rule.Operator}'.")
            };
        }).ToList();
    }

    private static List<Dictionary<string, object?>> ApplyTimestampCast(
        List<Dictionary<string, object?>> rows,
        TransformRule rule,
        string defaultTimezone,
        string defaultErrorPolicy)
    {
        if (string.IsNullOrWhiteSpace(rule.Column))
            throw new InvalidOperationException("cast_timestamp rule requires 'column'.");

        var tz = ResolveTimeZone(rule.Timezone ?? defaultTimezone);
        var policy = (rule.ErrorPolicy ?? defaultErrorPolicy).Trim().ToLowerInvariant();
        var output = new List<Dictionary<string, object?>>(rows.Count);

        foreach (var row in rows)
        {
            var raw = GetRowValue(row, rule.Column);
            if (IsEmpty(raw))
            {
                if (policy == "skip") continue;
                row[rule.Column] = null;
                output.Add(row);
                continue;
            }

            if (DateTimeOffset.TryParse(raw!.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            {
                var converted = TimeZoneInfo.ConvertTime(dto, tz);
                row[rule.Column] = converted.ToString("O", CultureInfo.InvariantCulture);
                output.Add(row);
            }
            else if (policy == "null")
            {
                row[rule.Column] = null;
                output.Add(row);
            }
            else if (policy != "skip")
            {
                throw new InvalidOperationException($"Failed to cast '{raw}' to timestamp in column '{rule.Column}'.");
            }
        }

        return output;
    }

    private static void ApplyDerive(List<Dictionary<string, object?>> rows, TransformRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Column))
            throw new InvalidOperationException("derive rule requires 'column'.");

        var val = StagedDatasetStore.UnwrapJsonValue(rule.Value);
        foreach (var row in rows)
            row[rule.Column] = val;
    }

    private static void ApplyDrop(List<Dictionary<string, object?>> rows, TransformRule rule)
    {
        var cols = new List<string>();
        if (!string.IsNullOrWhiteSpace(rule.Column))
            cols.Add(rule.Column);
        if (rule.Columns is not null)
            cols.AddRange(rule.Columns);

        foreach (var row in rows)
        {
            foreach (var c in cols)
                row.Remove(c);
        }
    }

    private static TimeZoneInfo ResolveTimeZone(string id)
    {
        if (string.Equals(id, "UTC", StringComparison.OrdinalIgnoreCase))
            return TimeZoneInfo.Utc;

        return TimeZoneInfo.FindSystemTimeZoneById(id);
    }

    private static object? GetRowValue(Dictionary<string, object?> row, string? column) =>
        !string.IsNullOrWhiteSpace(column) && row.TryGetValue(column, out var val) ? val : null;

    private static bool IsEmpty(object? val) =>
        val is null || string.IsNullOrWhiteSpace(val.ToString());

    private static List<ColumnSchema> InferSchema(
        List<Dictionary<string, object?>> rows,
        IReadOnlyList<ColumnSchema> previousSchema)
    {
        if (rows.Count == 0)
            return previousSchema.ToList();

        var prevTypes = previousSchema.ToDictionary(s => s.Name, s => s.DataType, StringComparer.OrdinalIgnoreCase);
        var columnNames = rows.SelectMany(r => r.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        return columnNames.Select(col =>
        {
            var sample = rows.Select(r => r.TryGetValue(col, out var v) ? v : null).FirstOrDefault(v => v is not null);
            var type = sample switch
            {
                long or int => "INTEGER",
                double or decimal or float => "REAL",
                bool => "BOOLEAN",
                _ => prevTypes.TryGetValue(col, out var prev) ? prev : "TEXT"
            };
            return new ColumnSchema(col, type, Nullable: true);
        }).ToList();
    }

    private static string ResolveDatasetRoot(string? datasetRootPath) =>
        string.IsNullOrWhiteSpace(datasetRootPath)
            ? Path.Combine(Path.GetTempPath(), "hermes-datasets")
            : datasetRootPath;
}
