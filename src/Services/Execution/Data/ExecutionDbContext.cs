using Microsoft.EntityFrameworkCore;

namespace Hermes.Execution.Data;

public sealed class PipelineRunEntity
{
    public Guid Id { get; set; }
    public Guid PipelineId { get; set; }
    public int PipelineVersion { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Status { get; set; } = "Running";
    public string TemporalWorkflowId { get; set; } = string.Empty;
    public string? TemporalRunId { get; set; }
    public string RequestedBy { get; set; } = string.Empty;
    public DateTimeOffset StartedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class NodeExecutionEntity
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public Guid WorkspaceId { get; set; }
    public string NodeId { get; set; } = string.Empty;
    public string NodeType { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public long RowsProcessed { get; set; }
    public string? OutputDatasetRef { get; set; }
    public string? Summary { get; set; }
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class DatasetArtifactEntity
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string StorageRef { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string TablesJson { get; set; } = "[]";
    public string UploadedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ExecutionDbContext(DbContextOptions<ExecutionDbContext> options) : DbContext(options)
{
    public DbSet<PipelineRunEntity> PipelineRuns => Set<PipelineRunEntity>();
    public DbSet<NodeExecutionEntity> NodeExecutions => Set<NodeExecutionEntity>();
    public DbSet<DatasetArtifactEntity> DatasetArtifacts => Set<DatasetArtifactEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PipelineRunEntity>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Status).HasMaxLength(40).IsRequired();
            entity.Property(r => r.TemporalWorkflowId).HasMaxLength(200).IsRequired();
            entity.Property(r => r.RequestedBy).HasMaxLength(200);
            entity.HasIndex(r => new { r.WorkspaceId, r.StartedAtUtc });
        });

        modelBuilder.Entity<NodeExecutionEntity>(entity =>
        {
            entity.HasKey(n => n.Id);
            entity.Property(n => n.NodeId).HasMaxLength(100).IsRequired();
            entity.Property(n => n.NodeType).HasMaxLength(100).IsRequired();
            entity.Property(n => n.Status).HasMaxLength(40).IsRequired();
            entity.HasIndex(n => new { n.RunId, n.NodeId }).IsUnique();
        });

        modelBuilder.Entity<DatasetArtifactEntity>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.Property(d => d.FileName).HasMaxLength(260).IsRequired();
            entity.Property(d => d.StorageRef).HasMaxLength(500).IsRequired();
            entity.HasIndex(d => new { d.WorkspaceId, d.CreatedAtUtc });
        });
    }
}
