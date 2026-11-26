using System.Text;
using System.Text.Json;
using Hermes.Contracts;
using Hermes.Execution.Data;
using Hermes.Messaging;
using Hermes.Nodes.BusinessLogic;
using Hermes.Nodes.Core;
using Hermes.Nodes.SQLite;
using Hermes.Security;
using Hermes.Workers.Pipeline;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Extensions.OpenTelemetry;

namespace Hermes.Execution;

public sealed class TemporalClientAccessor(IConfiguration configuration)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ITemporalClient? _client;

    public async Task<ITemporalClient> GetClientAsync(CancellationToken ct = default)
    {
        if (_client is not null)
            return _client;

        await _gate.WaitAsync(ct);
        try
        {
            if (_client is not null)
                return _client;

            var targetHost = configuration["Temporal:TargetHost"] ?? "localhost:7233";
            var ns = configuration["Temporal:Namespace"] ?? "default";
            _client = await TemporalClient.ConnectAsync(new TemporalClientConnectOptions(targetHost)
            {
                Namespace = ns,
                Interceptors = [new TracingInterceptor()]
            });
            return _client;
        }
        finally
        {
            _gate.Release();
        }
    }
}

public static class ExecutionModuleExtensions
{
    private const long MaxUploadBytes = 250L * 1024 * 1024;
    private static readonly byte[] SqliteMagicHeader = Encoding.ASCII.GetBytes("SQLite format 3\0");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IServiceCollection AddExecutionModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("ExecutionDb")
            ?? throw new InvalidOperationException("ConnectionStrings:ExecutionDb is required.");

        services.AddDbContext<ExecutionDbContext>(options => options.UseNpgsql(connectionString));
        services.AddSingleton<TemporalClientAccessor>();
        return services;
    }

    public static async Task InitializeExecutionDbAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ExecutionDbContext>();
        await db.Database.EnsureCreatedAsync(ct);
    }

    public static IEndpointRouteBuilder MapExecutionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/platform/executions/status", () =>
            Results.Ok(new { service = "Hermes.Execution", status = "ready" }))
            .RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapPost("/api/platform/datasets/sqlite", async (
            HttpRequest httpRequest,
            IWorkspaceContextAccessor workspace,
            IConfiguration configuration,
            ExecutionDbContext db,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            if (!httpRequest.HasFormContentType)
                return Results.BadRequest(new { error = "Expected multipart/form-data file upload." });

            var form = await httpRequest.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
                return Results.BadRequest(new { error = "A non-empty SQLite file is required." });

            if (file.Length > MaxUploadBytes)
                return Results.BadRequest(new { error = $"File exceeds {MaxUploadBytes / (1024 * 1024)} MB limit." });

            var rootPath = ResolveDatasetRoot(configuration);
            var datasetId = Guid.NewGuid();
            var safeFileName = Path.GetFileName(file.FileName);
            if (string.IsNullOrWhiteSpace(safeFileName))
                safeFileName = "snapshot.db";

            var relativeRef = $"uploads/{workspace.Current.WorkspaceId:N}/{datasetId:N}_{safeFileName}";
            var fullPath = StagedDatasetStore.ResolveSafePath(rootPath, relativeRef);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

            await using (var target = File.Create(fullPath))
            {
                await file.CopyToAsync(target, ct);
            }

            if (!await HasValidSqliteHeaderAsync(fullPath, ct))
            {
                File.Delete(fullPath);
                return Results.BadRequest(new { error = "Uploaded file is not a valid SQLite 3 database." });
            }

            var tables = await SqliteSourceNode.DiscoverTablesAsync(fullPath, ct);
            var entity = new DatasetArtifactEntity
            {
                Id = datasetId,
                WorkspaceId = workspace.Current.WorkspaceId,
                FileName = safeFileName,
                StorageRef = relativeRef,
                SizeBytes = file.Length,
                TablesJson = JsonSerializer.Serialize(tables, JsonOptions),
                UploadedBy = workspace.Current.UserId ?? "unknown"
            };

            db.DatasetArtifacts.Add(entity);
            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/platform/datasets/sqlite/{entity.Id}", new UploadedDatasetDto(
                entity.Id,
                entity.WorkspaceId,
                entity.FileName,
                entity.StorageRef,
                entity.SizeBytes,
                tables,
                entity.CreatedAtUtc));
        }).RequireAuthorization(SecurityConstants.Policies.PipelineWrite)
          .DisableAntiforgery();

        endpoints.MapGet("/api/platform/datasets/sqlite", async (
            IWorkspaceContextAccessor workspace,
            ExecutionDbContext db,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var artifacts = await db.DatasetArtifacts
                .Where(d => d.WorkspaceId == workspaceId)
                .OrderByDescending(d => d.CreatedAtUtc)
                .ToListAsync(ct);

            return Results.Ok(artifacts.Select(a => new UploadedDatasetDto(
                a.Id,
                a.WorkspaceId,
                a.FileName,
                a.StorageRef,
                a.SizeBytes,
                JsonSerializer.Deserialize<List<string>>(a.TablesJson, JsonOptions) ?? [],
                a.CreatedAtUtc)));
        }).RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapPost("/api/platform/nodes/preview", async (
            NodePreviewRequest request,
            IWorkspaceContextAccessor workspace,
            IConfiguration configuration,
            IEnumerable<IWorkflowNode> nodes,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var sqliteNode = nodes.OfType<SqliteSourceNode>().FirstOrDefault()
                ?? throw new InvalidOperationException("SqliteSourceNode is not registered.");
            var transformNode = nodes.OfType<BusinessLogicTransformNode>().FirstOrDefault()
                ?? throw new InvalidOperationException("BusinessLogicTransformNode is not registered.");

            var rootPath = ResolveDatasetRoot(configuration);
            var previewRunId = Guid.NewGuid();
            try
            {
                if (request.NodeType == "source.sqlite")
                {
                    var ctx = new NodeContext(previewRunId, workspace.Current.WorkspaceId, "preview", request.Configuration, DatasetRootPath: rootPath);
                    var validation = await sqliteNode.ValidateAsync(ctx, ct);
                    if (!validation.IsValid)
                        return Results.BadRequest(new { errors = validation.Errors });

                    return Results.Ok(await sqliteNode.PreviewAsync(ctx, ct));
                }

                if (request.NodeType == "transform.business_logic")
                {
                    var inputRef = request.InputDatasetRef;
                    if (string.IsNullOrWhiteSpace(inputRef) && request.UpstreamGraph is not null)
                    {
                        var sourceInstance = request.UpstreamGraph.Nodes.FirstOrDefault(n => n.Type == "source.sqlite");
                        if (sourceInstance is not null)
                        {
                            var srcResult = await sqliteNode.ExecuteAsync(
                                new NodeContext(previewRunId, workspace.Current.WorkspaceId, sourceInstance.Id, sourceInstance.Configuration, DatasetRootPath: rootPath),
                                ct);
                            inputRef = srcResult.OutputDatasetRef;
                        }
                    }

                    var ctx = new NodeContext(previewRunId, workspace.Current.WorkspaceId, "preview", request.Configuration, inputRef, rootPath);
                    var validation = await transformNode.ValidateAsync(ctx, ct);
                    if (!validation.IsValid)
                        return Results.BadRequest(new { errors = validation.Errors });

                    return Results.Ok(await transformNode.PreviewAsync(ctx, ct));
                }

                return Results.BadRequest(new { error = $"Preview is not supported for node type '{request.NodeType}'." });
            }
            finally
            {
                var tempRunDir = Path.Combine(Path.GetFullPath(rootPath), previewRunId.ToString("N"));
                if (Directory.Exists(tempRunDir))
                    Directory.Delete(tempRunDir, recursive: true);
            }
        }).RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapPost("/api/platform/pipelines/{id:guid}/execute", async (
            Guid id,
            ExecutePipelineRequest? request,
            IWorkspaceContextAccessor workspace,
            IPipelineSnapshotProvider snapshotProvider,
            TemporalClientAccessor temporalAccessor,
            ExecutionDbContext db,
            IConfiguration configuration,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var snapshot = await snapshotProvider.GetVersionAsync(id, workspaceId, request?.Version, ct);
            if (snapshot is null)
                return Results.NotFound();

            if (!snapshot.IsValid)
            {
                return Results.BadRequest(new
                {
                    error = "invalid_pipeline",
                    errors = snapshot.ValidationErrors
                });
            }

            var runId = Guid.NewGuid();
            var workflowId = $"pipeline-{id:N}-run-{runId:N}";
            var rootPath = ResolveDatasetRoot(configuration);
            var temporalClient = await temporalAccessor.GetClientAsync(ct);

            var handle = await temporalClient.StartWorkflowAsync(
                (PipelineWorkflow wf) => wf.RunAsync(new PipelineExecutionInput(runId, snapshot.Graph, rootPath)),
                new WorkflowOptions(workflowId, TemporalTaskQueues.PipelineWorkflows));

            var runEntity = new PipelineRunEntity
            {
                Id = runId,
                PipelineId = id,
                PipelineVersion = snapshot.Version,
                WorkspaceId = workspaceId,
                Status = "Running",
                TemporalWorkflowId = workflowId,
                TemporalRunId = handle.ResultRunId,
                RequestedBy = workspace.Current.UserId ?? "unknown",
                StartedAtUtc = DateTimeOffset.UtcNow
            };

            db.PipelineRuns.Add(runEntity);
            await db.SaveChangesAsync(ct);

            return Results.Accepted($"/api/platform/executions/{runId}", ToRunDto(runEntity, []));
        }).RequireAuthorization(SecurityConstants.Policies.PipelineExecute);

        endpoints.MapGet("/api/platform/executions", async (
            IWorkspaceContextAccessor workspace,
            ExecutionDbContext db,
            TemporalClientAccessor temporalAccessor,
            IRealtimeEventPublisher realtime,
            IEventBus eventBus,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var runs = await db.PipelineRuns
                .Where(r => r.WorkspaceId == workspaceId)
                .OrderByDescending(r => r.StartedAtUtc)
                .Take(25)
                .ToListAsync(ct);

            foreach (var run in runs.Where(r => r.Status == "Running"))
                await SyncRunFromTemporalAsync(run, db, temporalAccessor, realtime, eventBus, ct);

            var runIds = runs.Select(r => r.Id).ToList();
            var nodesByRun = (await db.NodeExecutions
                .Where(n => runIds.Contains(n.RunId) && n.WorkspaceId == workspaceId)
                .ToListAsync(ct))
                .GroupBy(n => n.RunId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<NodeExecutionDto>)g.Select(ToNodeDto).ToList());

            return Results.Ok(runs.Select(r =>
                ToRunDto(r, nodesByRun.TryGetValue(r.Id, out var list) ? list : [])));
        }).RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapGet("/api/platform/executions/{runId:guid}", async (
            Guid runId,
            IWorkspaceContextAccessor workspace,
            ExecutionDbContext db,
            TemporalClientAccessor temporalAccessor,
            IRealtimeEventPublisher realtime,
            IEventBus eventBus,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var run = await db.PipelineRuns
                .FirstOrDefaultAsync(r => r.Id == runId && r.WorkspaceId == workspaceId, ct);

            if (run is null)
                return Results.NotFound();

            if (run.Status == "Running")
                await SyncRunFromTemporalAsync(run, db, temporalAccessor, realtime, eventBus, ct);

            var nodes = await db.NodeExecutions
                .Where(n => n.RunId == runId && n.WorkspaceId == workspaceId)
                .OrderBy(n => n.StartedAtUtc)
                .Select(n => ToNodeDto(n))
                .ToListAsync(ct);

            return Results.Ok(ToRunDto(run, nodes));
        }).RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapPost("/api/platform/executions/{runId:guid}/cancel", async (
            Guid runId,
            IWorkspaceContextAccessor workspace,
            ExecutionDbContext db,
            TemporalClientAccessor temporalAccessor,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var run = await db.PipelineRuns
                .FirstOrDefaultAsync(r => r.Id == runId && r.WorkspaceId == workspaceId, ct);

            if (run is null)
                return Results.NotFound();

            if (run.Status == "Running")
            {
                var client = await temporalAccessor.GetClientAsync(ct);
                var handle = client.GetWorkflowHandle(run.TemporalWorkflowId);
                await handle.CancelAsync();

                run.Status = "Cancelled";
                run.CompletedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
            }

            return Results.Ok(ToRunDto(run, []));
        }).RequireAuthorization(SecurityConstants.Policies.PipelineExecute);

        return endpoints;
    }

    private static async Task SyncRunFromTemporalAsync(
        PipelineRunEntity run,
        ExecutionDbContext db,
        TemporalClientAccessor temporalAccessor,
        IRealtimeEventPublisher realtime,
        IEventBus eventBus,
        CancellationToken ct)
    {
        try
        {
            var client = await temporalAccessor.GetClientAsync(ct);
            var handle = client.GetWorkflowHandle<PipelineWorkflow>(run.TemporalWorkflowId);
            var desc = await handle.DescribeAsync();

            if (desc.Status == WorkflowExecutionStatus.Running)
                return;

            if (desc.Status == WorkflowExecutionStatus.Completed)
            {
                var result = await handle.GetResultAsync<PipelineExecutionResult>();
                run.Status = result.Status;
                run.CompletedAtUtc = desc.CloseTime.HasValue ? (DateTimeOffset)desc.CloseTime.Value : DateTimeOffset.UtcNow;
                run.ErrorMessage = result.Nodes.FirstOrDefault(n => n.ErrorMessage is not null)?.ErrorMessage;

                var existingNodes = await db.NodeExecutions
                    .Where(n => n.RunId == run.Id)
                    .Select(n => n.NodeId)
                    .ToListAsync(ct);

                foreach (var nodeResult in result.Nodes.Where(n => !existingNodes.Contains(n.NodeId)))
                {
                    db.NodeExecutions.Add(new NodeExecutionEntity
                    {
                        Id = Guid.NewGuid(),
                        RunId = run.Id,
                        WorkspaceId = run.WorkspaceId,
                        NodeId = nodeResult.NodeId,
                        NodeType = nodeResult.NodeType,
                        Status = nodeResult.Status,
                        RowsProcessed = nodeResult.RowsProcessed,
                        OutputDatasetRef = nodeResult.OutputDatasetRef,
                        Summary = nodeResult.Summary,
                        StartedAtUtc = nodeResult.StartedAtUtc,
                        CompletedAtUtc = nodeResult.CompletedAtUtc,
                        ErrorMessage = nodeResult.ErrorMessage
                    });

                    var evtType = nodeResult.Status == "Completed"
                        ? PlatformEvents.NodeExecutionCompleted
                        : PlatformEvents.NodeExecutionFailed;
                    await realtime.PublishToWorkspaceAsync(run.WorkspaceId, evtType, nodeResult, ct);
                }

                await db.SaveChangesAsync(ct);
                await realtime.PublishToWorkspaceAsync(run.WorkspaceId, PlatformEvents.PipelineExecutionCompleted, ToRunDto(run, result.Nodes), ct);
                await eventBus.PublishAsync(new EventEnvelope<object>(Guid.NewGuid(), run.Id, run.WorkspaceId, PlatformEvents.PipelineExecutionCompleted, DateTimeOffset.UtcNow, new { run.Id, run.PipelineId, run.Status }), ct);
                return;
            }

            run.Status = desc.Status.ToString();
            run.CompletedAtUtc = desc.CloseTime.HasValue ? (DateTimeOffset)desc.CloseTime.Value : DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // Keep current status if Temporal is transiently unreachable during polling.
        }
    }

    private static async Task<bool> HasValidSqliteHeaderAsync(string filePath, CancellationToken ct)
    {
        var buffer = new byte[SqliteMagicHeader.Length];
        await using var fs = File.OpenRead(filePath);
        var read = await fs.ReadAsync(buffer, ct);
        return read == SqliteMagicHeader.Length && buffer.AsSpan().SequenceEqual(SqliteMagicHeader);
    }

    private static string ResolveDatasetRoot(IConfiguration configuration) =>
        configuration["DatasetStorage:RootPath"]
        ?? Path.Combine(Path.GetTempPath(), "hermes-datasets");

    private static NodeExecutionDto ToNodeDto(NodeExecutionEntity e) =>
        new(e.NodeId, e.NodeType, e.Status, e.RowsProcessed, e.OutputDatasetRef, e.Summary, e.StartedAtUtc, e.CompletedAtUtc, e.ErrorMessage);

    private static PipelineRunDto ToRunDto(PipelineRunEntity r, IReadOnlyList<NodeExecutionDto> nodes) =>
        new(r.Id, r.PipelineId, r.PipelineVersion, r.WorkspaceId, r.Status, r.TemporalWorkflowId, r.TemporalRunId, r.RequestedBy, r.StartedAtUtc, r.CompletedAtUtc, r.ErrorMessage, nodes);
}
