using System.Security.Claims;
using System.Text.Json;
using Hermes.Contracts;
using Hermes.Nodes.BusinessLogic;
using Hermes.Nodes.Core;
using Hermes.Nodes.Databricks;
using Hermes.Nodes.End;
using Hermes.Nodes.SQLite;
using Hermes.Nodes.Start;
using Hermes.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hermes.Tests;

public sealed class Phase6AcceptanceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"hermes-phase6-{Guid.NewGuid():N}");

    public Phase6AcceptanceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task Section5_SyntheticCustomerDataset_TransformedSchemaRowCountsAndIdempotentMerge()
    {
        var dbPath = await CreateEightRowCustomerDbAsync();
        var runId = Guid.NewGuid();
        var workspaceId = Guid.NewGuid();

        var startResult = await new TriggerManualNode().ExecuteAsync(
            new NodeContext(runId, workspaceId, "start-1", new Dictionary<string, object?>()),
            TestContext.Current.CancellationToken);
        Assert.True(startResult.Succeeded);

        var sqliteResult = await new SqliteSourceNode().ExecuteAsync(
            new NodeContext(runId, workspaceId, "sqlite-1", new Dictionary<string, object?>
            {
                ["snapshotPath"] = Path.GetFileName(dbPath),
                ["tableOrQuery"] = "customers",
                ["batchSize"] = 100
            }, DatasetRootPath: _tempRoot),
            TestContext.Current.CancellationToken);
        Assert.Equal(8, sqliteResult.RowsProcessed);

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

        var transformResult = await new BusinessLogicTransformNode().ExecuteAsync(
            new NodeContext(
                runId,
                workspaceId,
                "transform-1",
                new Dictionary<string, object?> { ["rulesJson"] = rulesJson },
                InputDatasetRef: sqliteResult.OutputDatasetRef,
                DatasetRootPath: _tempRoot),
            TestContext.Current.CancellationToken);

        Assert.Equal(6, transformResult.RowsProcessed); // 2 rows with blank/null email filtered out

        var staged = await StagedDatasetStore.ReadAsync(_tempRoot, transformResult.OutputDatasetRef!, TestContext.Current.CancellationToken);
        var cols = staged.Schema.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["customer_id", "email", "created_at", "full_name", "source_system"], cols);
        Assert.All(staged.Rows, row => Assert.Equal("SQLite", row["source_system"]));

        // Simulated transient retry: executing Databricks load twice for the same staged dataset uses idempotent MERGE INTO
        var dbxNode = new DatabricksDestinationNode();
        var dbxConfig = new Dictionary<string, object?>
        {
            ["connectionRef"] = "databricks-default",
            ["warehouseId"] = "demo-warehouse",
            ["catalog"] = "hermes",
            ["schema"] = "raw",
            ["table"] = "customers",
            ["writeMode"] = "merge",
            ["mergeKeys"] = "customer_id"
        };

        var attempt1 = await dbxNode.ExecuteAsync(
            new NodeContext(runId, workspaceId, "dbx-1", dbxConfig, transformResult.OutputDatasetRef, _tempRoot),
            TestContext.Current.CancellationToken);
        var attempt2 = await dbxNode.ExecuteAsync(
            new NodeContext(runId, workspaceId, "dbx-1", dbxConfig, transformResult.OutputDatasetRef, _tempRoot),
            TestContext.Current.CancellationToken);

        Assert.True(attempt1.Succeeded);
        Assert.True(attempt2.Succeeded);
        Assert.Equal(6, attempt2.RowsProcessed);

        var endResult = await new ActionEndNode().ExecuteAsync(
            new NodeContext(runId, workspaceId, "end-1", new Dictionary<string, object?>()),
            TestContext.Current.CancellationToken);
        Assert.True(endResult.Succeeded);
    }

    [Fact]
    public async Task AuthorizationPolicies_EnforceViewerVsOwnerLeastPrivilege()
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddHermesAuthorizationPolicies()
            .BuildServiceProvider();

        var authService = services.GetRequiredService<IAuthorizationService>();
        var workspaceId = Guid.NewGuid().ToString();

        var viewer = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "viewer-1"),
            new Claim(SecurityConstants.WorkspaceClaim, workspaceId),
            new Claim(SecurityConstants.WorkspaceRoleClaim, SecurityConstants.WorkspaceRoles.Viewer),
            new Claim(SecurityConstants.ScopeClaim, "openid profile pipeline:read agent:chat")
        ], "Bearer"));

        var owner = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "owner-1"),
            new Claim(SecurityConstants.WorkspaceClaim, workspaceId),
            new Claim(SecurityConstants.WorkspaceRoleClaim, SecurityConstants.WorkspaceRoles.Owner),
            new Claim(SecurityConstants.ScopeClaim, "openid profile pipeline:read pipeline:write pipeline:execute agent:chat mcp:access")
        ], "Bearer"));

        Assert.True((await authService.AuthorizeAsync(viewer, SecurityConstants.Policies.PipelineRead)).Succeeded);
        Assert.False((await authService.AuthorizeAsync(viewer, SecurityConstants.Policies.PipelineWrite)).Succeeded);
        Assert.False((await authService.AuthorizeAsync(viewer, SecurityConstants.Policies.PipelineExecute)).Succeeded);
        Assert.False((await authService.AuthorizeAsync(viewer, SecurityConstants.Policies.McpAccess)).Succeeded);

        Assert.True((await authService.AuthorizeAsync(owner, SecurityConstants.Policies.PipelineWrite)).Succeeded);
        Assert.True((await authService.AuthorizeAsync(owner, SecurityConstants.Policies.PipelineExecute)).Succeeded);
        Assert.True((await authService.AuthorizeAsync(owner, SecurityConstants.Policies.McpAccess)).Succeeded);
    }

    [Fact]
    public async Task DatabricksOverwrite_WithoutExplicitAuthorization_FailsValidation()
    {
        var node = new DatabricksDestinationNode();
        var result = await node.ValidateAsync(
            new NodeContext(Guid.NewGuid(), Guid.NewGuid(), "dbx-1", new Dictionary<string, object?>
            {
                ["connectionRef"] = "databricks-default",
                ["warehouseId"] = "wh-1",
                ["catalog"] = "hermes",
                ["schema"] = "raw",
                ["table"] = "customers",
                ["writeMode"] = "overwrite",
                ["allowOverwrite"] = false
            }),
            TestContext.Current.CancellationToken);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("explicit authorization", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<string> CreateEightRowCustomerDbAsync()
    {
        var dbPath = Path.Combine(_tempRoot, "customers_sample.db");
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
                (1, 'Ada', 'Lovelace', 'ADA.LOVELACE@EXAMPLE.COM', '2026-11-01T09:15:00Z'),
                (2, 'Alan', 'Turing', 'Alan.Turing@Example.com', '2026-11-02T10:30:00Z'),
                (3, 'Grace', 'Hopper', '   ', '2026-11-03T11:45:00Z'),
                (4, 'Katherine', 'Johnson', 'KATHERINE.JOHNSON@NASA.EXAMPLE', '2026-11-04T14:20:00Z'),
                (5, 'Linus', 'Torvalds', NULL, '2026-11-05T16:05:00Z'),
                (6, 'Margaret', 'Hamilton', 'Margaret.Hamilton@Apollo.Example', '2026-11-06T08:00:00Z'),
                (7, 'Tim', 'Berners-Lee', 'TIMBL@W3C.EXAMPLE', '2026-11-07T12:10:00Z'),
                (8, 'Barbara', 'Liskov', 'barbara.liskov@mit.example', '2026-11-08T15:40:00Z');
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
