using System.Text.Json;
using Hermes.Contracts;
using Hermes.Messaging;
using Hermes.Nodes.BusinessLogic;
using Hermes.Nodes.Core;
using Hermes.Nodes.Databricks;
using Hermes.Nodes.End;
using Hermes.Nodes.SQLite;
using Hermes.Nodes.Start;
using Hermes.Pipeline.Data;
using Hermes.Pipeline.Validation;
using Hermes.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hermes.Pipeline;

public static class PipelineModuleExtensions
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Guid DefaultWorkspaceId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static IServiceCollection AddPipelineModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("PipelineDb")
            ?? throw new InvalidOperationException("ConnectionStrings:PipelineDb is required.");

        services.AddDbContext<PipelineDbContext>(options => options.UseNpgsql(connectionString));

        services.AddSingleton<IWorkflowNode, TriggerManualNode>();
        services.AddSingleton<IWorkflowNode, SqliteSourceNode>();
        services.AddSingleton<IWorkflowNode, BusinessLogicTransformNode>();
        services.AddSingleton<IWorkflowNode, DatabricksDestinationNode>();
        services.AddSingleton<IWorkflowNode, ActionEndNode>();
        services.AddSingleton<PipelineGraphValidator>();
        services.AddScoped<IPipelineSnapshotProvider, PipelineSnapshotProvider>();

        return services;
    }

    public static async Task InitializePipelineDbAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PipelineDbContext>();
        await db.Database.EnsureCreatedAsync(ct);

        if (!await db.Connections.AnyAsync(c => c.WorkspaceId == DefaultWorkspaceId, ct))
        {
            db.Connections.Add(new ConnectionReferenceEntity
            {
                Id = Guid.NewGuid(),
                WorkspaceId = DefaultWorkspaceId,
                Name = "databricks-default",
                Kind = "databricks",
                SecretRef = "env://DATABRICKS_TOKEN",
                MetadataJson = JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["catalog"] = "hermes",
                    ["schema"] = "raw"
                }, JsonOptions)
            });
            await db.SaveChangesAsync(ct);
        }

        if (!await db.Pipelines.AnyAsync(p => p.WorkspaceId == DefaultWorkspaceId, ct))
        {
            var pipelineId = Guid.Parse("22222222-2222-2222-2222-222222222222");
            var sampleGraph = BuildStarterGraph(pipelineId, DefaultWorkspaceId);
            var validator = scope.ServiceProvider.GetRequiredService<PipelineGraphValidator>();
            var validation = await validator.ValidateAsync(sampleGraph, ct);

            db.Pipelines.Add(new PipelineEntity
            {
                Id = pipelineId,
                WorkspaceId = DefaultWorkspaceId,
                Name = sampleGraph.Name,
                Description = "Starter PoC pipeline: SQLite customers snapshot -> business rules -> Databricks",
                LatestVersion = 1,
                CreatedBy = "system"
            });

            db.PipelineVersions.Add(new PipelineVersionEntity
            {
                Id = Guid.NewGuid(),
                PipelineId = pipelineId,
                WorkspaceId = DefaultWorkspaceId,
                Version = 1,
                GraphJson = JsonSerializer.Serialize(sampleGraph, JsonOptions),
                IsValid = validation.IsValid,
                ValidationErrorsJson = JsonSerializer.Serialize(validation.Errors, JsonOptions),
                CreatedBy = "system"
            });

            await db.SaveChangesAsync(ct);
        }
    }

    public static IEndpointRouteBuilder MapPipelineEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/platform/nodes", (IEnumerable<IWorkflowNode> nodes) =>
            Results.Ok(nodes
                .Select(n => n.Descriptor)
                .OrderBy(d => d.Category)
                .ThenBy(d => d.DisplayName)))
            .RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapGet("/api/platform/me", (IWorkspaceContextAccessor workspace) =>
            Results.Ok(workspace.Current))
            .RequireAuthorization(SecurityConstants.Policies.AuthenticatedUser);

        endpoints.MapPost("/api/platform/pipelines/validate", async (
            PipelineGraph graph,
            IWorkspaceContextAccessor workspace,
            PipelineGraphValidator validator,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var scopedGraph = graph with { WorkspaceId = workspace.Current.WorkspaceId };
            var validation = await validator.ValidateAsync(scopedGraph, ct);
            return Results.Ok(validation);
        }).RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapGet("/api/platform/pipelines", async (
            IWorkspaceContextAccessor workspace,
            PipelineDbContext db,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var items = await db.Pipelines
                .Where(p => p.WorkspaceId == workspaceId)
                .OrderByDescending(p => p.UpdatedAtUtc)
                .Select(p => new PipelineSummaryDto(p.Id, p.WorkspaceId, p.Name, p.Description, p.LatestVersion, p.UpdatedAtUtc))
                .ToListAsync(ct);

            return Results.Ok(items);
        }).RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapGet("/api/platform/pipelines/{id:guid}", async (
            Guid id,
            int? version,
            IWorkspaceContextAccessor workspace,
            PipelineDbContext db,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var pipeline = await db.Pipelines
                .FirstOrDefaultAsync(p => p.Id == id && p.WorkspaceId == workspaceId, ct);

            if (pipeline is null)
                return Results.NotFound();

            var targetVersion = version ?? pipeline.LatestVersion;
            var versionEntity = await db.PipelineVersions
                .FirstOrDefaultAsync(v => v.PipelineId == id && v.WorkspaceId == workspaceId && v.Version == targetVersion, ct);

            if (versionEntity is null)
                return Results.NotFound();

            return Results.Ok(ToVersionDto(pipeline, versionEntity));
        }).RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapPost("/api/platform/pipelines", async (
            CreatePipelineRequest request,
            IWorkspaceContextAccessor workspace,
            PipelineDbContext db,
            PipelineGraphValidator validator,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var pipelineId = request.Graph.PipelineId == Guid.Empty ? Guid.NewGuid() : request.Graph.PipelineId;
            var normalizedGraph = request.Graph with
            {
                PipelineId = pipelineId,
                WorkspaceId = workspaceId,
                Name = request.Name,
                Version = 1
            };

            var validation = await validator.ValidateAsync(normalizedGraph, ct);
            var now = DateTimeOffset.UtcNow;
            var actor = workspace.Current.UserId ?? "unknown";

            var pipeline = new PipelineEntity
            {
                Id = pipelineId,
                WorkspaceId = workspaceId,
                Name = request.Name.Trim(),
                Description = request.Description,
                LatestVersion = 1,
                CreatedBy = actor,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };

            var versionEntity = new PipelineVersionEntity
            {
                Id = Guid.NewGuid(),
                PipelineId = pipelineId,
                WorkspaceId = workspaceId,
                Version = 1,
                GraphJson = JsonSerializer.Serialize(normalizedGraph, JsonOptions),
                IsValid = validation.IsValid,
                ValidationErrorsJson = JsonSerializer.Serialize(validation.Errors, JsonOptions),
                CreatedBy = actor,
                CreatedAtUtc = now
            };

            db.Pipelines.Add(pipeline);
            db.PipelineVersions.Add(versionEntity);
            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/platform/pipelines/{pipelineId}", ToVersionDto(pipeline, versionEntity));
        }).RequireAuthorization(SecurityConstants.Policies.PipelineWrite);

        endpoints.MapPut("/api/platform/pipelines/{id:guid}", async (
            Guid id,
            UpdatePipelineRequest request,
            IWorkspaceContextAccessor workspace,
            PipelineDbContext db,
            PipelineGraphValidator validator,
            IRealtimeEventPublisher realtime,
            IEventBus eventBus,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var pipeline = await db.Pipelines
                .FirstOrDefaultAsync(p => p.Id == id && p.WorkspaceId == workspaceId, ct);

            if (pipeline is null)
                return Results.NotFound();

            if (pipeline.LatestVersion != request.ExpectedVersion)
            {
                return Results.Conflict(new
                {
                    error = "stale_pipeline_version",
                    message = $"Expected version {request.ExpectedVersion}, but current version is {pipeline.LatestVersion}."
                });
            }

            var nextVersion = pipeline.LatestVersion + 1;
            var normalizedGraph = request.Graph with
            {
                PipelineId = id,
                WorkspaceId = workspaceId,
                Name = request.Name,
                Version = nextVersion
            };

            var validation = await validator.ValidateAsync(normalizedGraph, ct);
            var now = DateTimeOffset.UtcNow;
            var actor = workspace.Current.UserId ?? "unknown";

            pipeline.Name = request.Name.Trim();
            pipeline.Description = request.Description;
            pipeline.LatestVersion = nextVersion;
            pipeline.UpdatedAtUtc = now;

            var versionEntity = new PipelineVersionEntity
            {
                Id = Guid.NewGuid(),
                PipelineId = id,
                WorkspaceId = workspaceId,
                Version = nextVersion,
                GraphJson = JsonSerializer.Serialize(normalizedGraph, JsonOptions),
                IsValid = validation.IsValid,
                ValidationErrorsJson = JsonSerializer.Serialize(validation.Errors, JsonOptions),
                CreatedBy = actor,
                CreatedAtUtc = now
            };

            db.PipelineVersions.Add(versionEntity);
            await db.SaveChangesAsync(ct);

            var dto = ToVersionDto(pipeline, versionEntity);
            await realtime.PublishToWorkspaceAsync(workspaceId, PlatformEvents.PipelineUpdated, new { pipelineId = id, version = nextVersion }, ct);
            await eventBus.PublishAsync(new EventEnvelope<object>(Guid.NewGuid(), Guid.NewGuid(), workspaceId, PlatformEvents.PipelineUpdated, DateTimeOffset.UtcNow, new { pipelineId = id, version = nextVersion }), ct);

            return Results.Ok(dto);
        }).RequireAuthorization(SecurityConstants.Policies.PipelineWrite);

        endpoints.MapDelete("/api/platform/pipelines/{id:guid}", async (
            Guid id,
            IWorkspaceContextAccessor workspace,
            PipelineDbContext db,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var pipeline = await db.Pipelines
                .FirstOrDefaultAsync(p => p.Id == id && p.WorkspaceId == workspaceId, ct);

            if (pipeline is null)
                return Results.NotFound();

            var versions = await db.PipelineVersions
                .Where(v => v.PipelineId == id && v.WorkspaceId == workspaceId)
                .ToListAsync(ct);

            db.PipelineVersions.RemoveRange(versions);
            db.Pipelines.Remove(pipeline);
            await db.SaveChangesAsync(ct);

            return Results.NoContent();
        }).RequireAuthorization(SecurityConstants.Policies.PipelineWrite);

        endpoints.MapGet("/api/platform/connections", async (
            IWorkspaceContextAccessor workspace,
            PipelineDbContext db,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var rows = await db.Connections
                .Where(c => c.WorkspaceId == workspaceId)
                .OrderBy(c => c.Name)
                .ToListAsync(ct);

            return Results.Ok(rows.Select(c => new ConnectionReferenceDto(
                c.Id,
                c.WorkspaceId,
                c.Name,
                c.Kind,
                c.SecretRef,
                JsonSerializer.Deserialize<Dictionary<string, string>>(c.MetadataJson, JsonOptions) ?? [],
                c.CreatedAtUtc)));
        }).RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapPost("/api/platform/connections", async (
            CreateConnectionReferenceRequest request,
            IWorkspaceContextAccessor workspace,
            PipelineDbContext db,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var entity = new ConnectionReferenceEntity
            {
                Id = Guid.NewGuid(),
                WorkspaceId = workspace.Current.WorkspaceId,
                Name = request.Name.Trim(),
                Kind = request.Kind.Trim(),
                SecretRef = request.SecretRef.Trim(),
                MetadataJson = JsonSerializer.Serialize(request.Metadata ?? [], JsonOptions)
            };

            db.Connections.Add(entity);
            await db.SaveChangesAsync(ct);

            var dto = new ConnectionReferenceDto(
                entity.Id,
                entity.WorkspaceId,
                entity.Name,
                entity.Kind,
                entity.SecretRef,
                request.Metadata ?? [],
                entity.CreatedAtUtc);

            return Results.Created($"/api/platform/connections/{entity.Id}", dto);
        }).RequireAuthorization(SecurityConstants.Policies.PipelineWrite);

        return endpoints;
    }

    internal static PipelineVersionDto ToVersionDto(PipelineEntity pipeline, PipelineVersionEntity version)
    {
        var graph = JsonSerializer.Deserialize<PipelineGraph>(version.GraphJson, JsonOptions)!;
        var errors = JsonSerializer.Deserialize<List<string>>(version.ValidationErrorsJson, JsonOptions) ?? [];
        return new PipelineVersionDto(
            pipeline.Id,
            pipeline.WorkspaceId,
            pipeline.Name,
            pipeline.Description,
            version.Version,
            version.IsValid,
            errors,
            graph,
            version.CreatedAtUtc);
    }

    private sealed class PipelineSnapshotProvider(PipelineDbContext db) : IPipelineSnapshotProvider
    {
        public async Task<PipelineVersionDto?> GetVersionAsync(Guid pipelineId, Guid workspaceId, int? version, CancellationToken ct = default)
        {
            var pipeline = await db.Pipelines
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == pipelineId && p.WorkspaceId == workspaceId, ct);

            if (pipeline is null)
                return null;

            var targetVersion = version ?? pipeline.LatestVersion;
            var versionEntity = await db.PipelineVersions
                .AsNoTracking()
                .FirstOrDefaultAsync(v => v.PipelineId == pipelineId && v.WorkspaceId == workspaceId && v.Version == targetVersion, ct);

            return versionEntity is null ? null : ToVersionDto(pipeline, versionEntity);
        }
    }

    public static PipelineGraph BuildStarterGraph(Guid pipelineId, Guid workspaceId) =>
        new(
            PipelineId: pipelineId,
            WorkspaceId: workspaceId,
            Name: "Customer SQLite to Databricks",
            Version: 1,
            Nodes:
            [
                new NodeInstance("start-1", "trigger.manual", "1.0.0", new() { ["runLabel"] = "manual-run" }, new CanvasPosition(60, 180)),
                new NodeInstance("sqlite-1", "source.sqlite", "1.0.0", new() { ["snapshotPath"] = "customers.db", ["tableOrQuery"] = "customers", ["batchSize"] = 1000 }, new CanvasPosition(300, 180)),
                new NodeInstance("transform-1", "transform.business_logic", "1.0.0", new() { ["rulesJson"] = "[{\"op\":\"rename\",\"from\":\"id\",\"to\":\"customer_id\"}]", ["timestampTimezone"] = "UTC", ["errorPolicy"] = "fail" }, new CanvasPosition(560, 180)),
                new NodeInstance("dbx-1", "destination.databricks", "1.0.0", new() { ["connectionRef"] = "databricks-default", ["warehouseId"] = "demo-warehouse", ["catalog"] = "hermes", ["schema"] = "raw", ["table"] = "customers", ["writeMode"] = "merge", ["mergeKeys"] = "customer_id" }, new CanvasPosition(820, 180)),
                new NodeInstance("end-1", "action.end", "1.0.0", new() { ["emitSummaryNotification"] = true }, new CanvasPosition(1080, 180))
            ],
            Edges:
            [
                new PipelineEdge("e-1", "start-1", "out", "sqlite-1", "in"),
                new PipelineEdge("e-2", "sqlite-1", "out", "transform-1", "in"),
                new PipelineEdge("e-3", "transform-1", "out", "dbx-1", "in"),
                new PipelineEdge("e-4", "dbx-1", "out", "end-1", "in")
            ]);
}
