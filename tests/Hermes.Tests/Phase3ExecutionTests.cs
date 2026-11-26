using System.Text.Json;
using Hermes.Contracts;
using Hermes.Nodes.BusinessLogic;
using Hermes.Nodes.Core;
using Hermes.Nodes.Databricks;
using Hermes.Nodes.SQLite;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Hermes.Tests;

public sealed class Phase3ExecutionTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"hermes-phase3-{Guid.NewGuid():N}");

    public Phase3ExecutionTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task EndToEnd_SqliteExtract_BusinessLogicTransform_DatabricksMergeDryRun()
    {
        var dbPath = await CreateSampleCustomerSqliteDbAsync();
        var runId = Guid.NewGuid();
        var workspaceId = Guid.NewGuid();

        var tables = await SqliteSourceNode.DiscoverTablesAsync(dbPath, TestContext.Current.CancellationToken);
        Assert.Contains("customers", tables);

        var sqliteNode = new SqliteSourceNode();
        var sqliteConfig = new Dictionary<string, object?>
        {
            ["snapshotPath"] = Path.GetFileName(dbPath),
            ["tableOrQuery"] = "customers",
            ["batchSize"] = 100
        };

        var preview = await sqliteNode.PreviewAsync(
            new NodeContext(runId, workspaceId, "sqlite-1", sqliteConfig, DatasetRootPath: _tempRoot),
            CancellationToken.None);
        Assert.Equal(3, preview.SampleRows.Count);

        var extractResult = await sqliteNode.ExecuteAsync(
            new NodeContext(runId, workspaceId, "sqlite-1", sqliteConfig, DatasetRootPath: _tempRoot),
            CancellationToken.None);
        Assert.True(extractResult.Succeeded);
        Assert.Equal(3, extractResult.RowsProcessed);
        Assert.NotNull(extractResult.OutputDatasetRef);

        var rulesJson = JsonSerializer.Serialize(new object[]
        {
            new { op = "rename", from = "id", to = "customer_id" },
            new { op = "combine", sources = new[] { "first_name", "last_name" }, separator = " ", to = "full_name" },
            new { op = "lowercase", column = "email" },
            new { op = "filter_not_empty", column = "email" },
            new { op = "cast_timestamp", column = "created_at", timezone = "UTC", errorPolicy = "fail" },
            new { op = "derive", column = "source_system", value = "SQLite" },
            new { op = "drop", columns = new[] { "first_name", "last_name" } }
        });

        var transformNode = new BusinessLogicTransformNode();
        var transformResult = await transformNode.ExecuteAsync(
            new NodeContext(
                runId,
                workspaceId,
                "transform-1",
                new Dictionary<string, object?> { ["rulesJson"] = rulesJson },
                InputDatasetRef: extractResult.OutputDatasetRef,
                DatasetRootPath: _tempRoot),
            CancellationToken.None);

        Assert.True(transformResult.Succeeded);
        Assert.Equal(2, transformResult.RowsProcessed); // 1 row filtered out due to empty email

        var staged = await StagedDatasetStore.ReadAsync(_tempRoot, transformResult.OutputDatasetRef!, TestContext.Current.CancellationToken);
        Assert.Equal("ada@example.com", staged.Rows[0]["email"]);
        Assert.Equal("Ada Lovelace", staged.Rows[0]["full_name"]);
        Assert.Equal("SQLite", staged.Rows[0]["source_system"]);
        Assert.False(staged.Rows[0].ContainsKey("first_name"));
        Assert.True(staged.Rows[0].ContainsKey("customer_id"));

        var dbxNode = new DatabricksDestinationNode();
        var dbxResult = await dbxNode.ExecuteAsync(
            new NodeContext(
                runId,
                workspaceId,
                "dbx-1",
                new Dictionary<string, object?>
                {
                    ["connectionRef"] = "databricks-default",
                    ["warehouseId"] = "demo-warehouse",
                    ["catalog"] = "hermes",
                    ["schema"] = "raw",
                    ["table"] = "customers",
                    ["writeMode"] = "merge",
                    ["mergeKeys"] = "customer_id"
                },
                InputDatasetRef: transformResult.OutputDatasetRef,
                DatasetRootPath: _tempRoot),
            CancellationToken.None);

        Assert.True(dbxResult.Succeeded);
        Assert.Equal(2, dbxResult.RowsProcessed);
    }

    [Fact]
    public async Task SqliteSourceNode_RejectsUnsafeWriteQuery()
    {
        var sqliteNode = new SqliteSourceNode();
        var result = await sqliteNode.ValidateAsync(
            new NodeContext(Guid.NewGuid(), Guid.NewGuid(), "sqlite-1", new Dictionary<string, object?>
            {
                ["snapshotPath"] = "test.db",
                ["tableOrQuery"] = "DROP TABLE customers"
            }),
            CancellationToken.None);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void DatabricksDestinationNode_RejectsDuplicateMergeKeys()
    {
        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["customer_id"] = 1, ["email"] = "a@example.com" },
            new() { ["customer_id"] = 1, ["email"] = "b@example.com" }
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            DatabricksDestinationNode.ValidateUniqueMergeKeys(rows, ["customer_id"]));

        Assert.Contains("Duplicate merge key", ex.Message);
    }

    [Fact]
    public void DatabricksSqlBuilder_GeneratesIdempotentMergeStatements()
    {
        var dataset = new StagedDataset(
            [new ColumnSchema("customer_id", "INTEGER"), new ColumnSchema("email", "TEXT")],
            [new Dictionary<string, object?> { ["customer_id"] = 1L, ["email"] = "ada@example.com" }]);

        var statements = DatabricksDestinationNode.BuildStatements(
            "hermes",
            "raw",
            "customers",
            "merge",
            ["customer_id"],
            Guid.NewGuid(),
            dataset);

        Assert.Contains(statements, s => s.StartsWith("CREATE SCHEMA IF NOT EXISTS", StringComparison.Ordinal));
        Assert.Contains(statements, s => s.StartsWith("CREATE OR REPLACE TABLE", StringComparison.Ordinal));
        Assert.Contains(statements, s => s.StartsWith("MERGE INTO `hermes`.`raw`.`customers`", StringComparison.Ordinal));
        Assert.Contains(statements, s => s.StartsWith("DROP TABLE IF EXISTS", StringComparison.Ordinal));
    }

    private async Task<string> CreateSampleCustomerSqliteDbAsync()
    {
        var dbPath = Path.Combine(_tempRoot, "customers.db");
        await using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE customers (
                id INTEGER PRIMARY KEY,
                first_name TEXT NOT NULL,
                last_name TEXT NOT NULL,
                email TEXT,
                created_at TEXT NOT NULL
            );
            INSERT INTO customers (id, first_name, last_name, email, created_at) VALUES
                (1, 'Ada', 'Lovelace', 'ADA@EXAMPLE.COM', '2026-11-01T10:00:00Z'),
                (2, 'Grace', 'Hopper', '   ', '2026-11-02T11:00:00Z'),
                (3, 'Alan', 'Turing', 'Alan@Example.com', '2026-11-03T12:00:00Z');
            """;
        await cmd.ExecuteNonQueryAsync();
        return dbPath;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }
}
