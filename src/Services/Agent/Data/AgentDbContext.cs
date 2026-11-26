using Microsoft.EntityFrameworkCore;

namespace Hermes.Agent.Data;

public sealed class ChatSessionEntity
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid? PipelineId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string Title { get; set; } = "Hermes Chat";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ChatMessageEntity
{
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Role { get; set; } = "user";
    public string Content { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PipelinePatchProposalEntity
{
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public Guid PipelineId { get; set; }
    public Guid WorkspaceId { get; set; }
    public int BaseVersion { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string OperationsJson { get; set; } = "[]";
    public string ProposedGraphJson { get; set; } = "{}";
    public bool IsValid { get; set; }
    public string ValidationErrorsJson { get; set; } = "[]";
    public string Status { get; set; } = "Pending";
    public string RequestedBy { get; set; } = string.Empty;
    public string? ApprovedBy { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DecidedAtUtc { get; set; }
}

public sealed class AgentDbContext(DbContextOptions<AgentDbContext> options) : DbContext(options)
{
    public DbSet<ChatSessionEntity> ChatSessions => Set<ChatSessionEntity>();
    public DbSet<ChatMessageEntity> ChatMessages => Set<ChatMessageEntity>();
    public DbSet<PipelinePatchProposalEntity> PatchProposals => Set<PipelinePatchProposalEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ChatSessionEntity>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Title).HasMaxLength(200);
            entity.Property(s => s.UserId).HasMaxLength(200);
            entity.HasIndex(s => new { s.WorkspaceId, s.UpdatedAtUtc });
        });

        modelBuilder.Entity<ChatMessageEntity>(entity =>
        {
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Role).HasMaxLength(32);
            entity.HasIndex(m => new { m.SessionId, m.CreatedAtUtc });
        });

        modelBuilder.Entity<PipelinePatchProposalEntity>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Status).HasMaxLength(32);
            entity.Property(p => p.RequestedBy).HasMaxLength(200);
            entity.Property(p => p.ApprovedBy).HasMaxLength(200);
            entity.HasIndex(p => new { p.WorkspaceId, p.Status, p.CreatedAtUtc });
        });
    }
}
