using Microsoft.EntityFrameworkCore;

namespace Hermes.Pipeline.Data;

public sealed class PipelineEntity
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int LatestVersion { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PipelineVersionEntity
{
    public Guid Id { get; set; }
    public Guid PipelineId { get; set; }
    public Guid WorkspaceId { get; set; }
    public int Version { get; set; }
    public string GraphJson { get; set; } = "{}";
    public bool IsValid { get; set; }
    public string ValidationErrorsJson { get; set; } = "[]";
    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ConnectionReferenceEntity
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string SecretRef { get; set; } = string.Empty;
    public string MetadataJson { get; set; } = "{}";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PipelineDbContext(DbContextOptions<PipelineDbContext> options) : DbContext(options)
{
    public DbSet<PipelineEntity> Pipelines => Set<PipelineEntity>();
    public DbSet<PipelineVersionEntity> PipelineVersions => Set<PipelineVersionEntity>();
    public DbSet<ConnectionReferenceEntity> Connections => Set<ConnectionReferenceEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PipelineEntity>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Name).HasMaxLength(200).IsRequired();
            entity.Property(p => p.Description).HasMaxLength(1000);
            entity.Property(p => p.CreatedBy).HasMaxLength(200);
            entity.HasIndex(p => new { p.WorkspaceId, p.UpdatedAtUtc });
        });

        modelBuilder.Entity<PipelineVersionEntity>(entity =>
        {
            entity.HasKey(v => v.Id);
            entity.Property(v => v.CreatedBy).HasMaxLength(200);
            entity.HasIndex(v => new { v.PipelineId, v.Version }).IsUnique();
            entity.HasIndex(v => v.WorkspaceId);
        });

        modelBuilder.Entity<ConnectionReferenceEntity>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Name).HasMaxLength(200).IsRequired();
            entity.Property(c => c.Kind).HasMaxLength(50).IsRequired();
            entity.Property(c => c.SecretRef).HasMaxLength(500).IsRequired();
            entity.HasIndex(c => new { c.WorkspaceId, c.Name }).IsUnique();
        });
    }
}
