using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AutoClutch.Repo.Core.EntityFrameworkCore;

/// <summary>Persisted audit history row written by <see cref="EfCoreRepository{TEntity, TKey}"/>.</summary>
public sealed class AutoClutchAuditLog
{
    /// <summary>Unique entry identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>When the change was recorded (UTC).</summary>
    public DateTime Timestamp { get; set; }

    /// <summary>The audit action name.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>The CLR type full name of the changed entity.</summary>
    public string EntityType { get; set; } = string.Empty;

    /// <summary>The formatted primary key of the changed entity.</summary>
    public string EntityKey { get; set; } = string.Empty;

    /// <summary>The actor reported by the repository's actor provider, when configured.</summary>
    public string? Actor { get; set; }

    /// <summary>The host audit payload supplied for the write, when provided.</summary>
    public string? AuditData { get; set; }

    /// <summary>JSON array of property changes.</summary>
    public string ChangesJson { get; set; } = "[]";
}

/// <summary>EF Core model configuration helpers for the AutoClutch repository.</summary>
public static class AutoClutchEfCoreExtensions
{
    /// <summary>Maps the <see cref="AutoClutchAuditLog"/> table used by repository audit history.</summary>
    public static ModelBuilder AddAutoClutchAuditLog(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<AutoClutchAuditLog>(ConfigureAuditLog);
        return modelBuilder;
    }

    /// <summary>Adds a global query filter excluding soft-deleted rows for a mapped entity.</summary>
    public static ModelBuilder ApplySoftDeleteQueryFilter<TEntity>(this ModelBuilder modelBuilder)
        where TEntity : class, ISoftDeletable
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<TEntity>().HasQueryFilter(entity => !entity.IsDeleted);
        return modelBuilder;
    }

    private static void ConfigureAuditLog(EntityTypeBuilder<AutoClutchAuditLog> entity)
    {
        entity.ToTable("AutoClutchAuditLogs");
        entity.HasKey(log => log.Id);
        entity.Property(log => log.Action).HasMaxLength(32).IsRequired();
        entity.Property(log => log.EntityType).HasMaxLength(512).IsRequired();
        entity.Property(log => log.EntityKey).HasMaxLength(1024).IsRequired();
        entity.Property(log => log.Actor).HasMaxLength(256);
        entity.Property(log => log.ChangesJson).IsRequired();
        entity.HasIndex(log => new { log.EntityType, log.EntityKey });
    }
}
