namespace AutoClutch.Repo.Core;

/// <summary>The kind of change recorded in an audit history entry.</summary>
public enum AuditAction
{
    /// <summary>An entity was inserted.</summary>
    Added,
    /// <summary>An entity was updated.</summary>
    Modified,
    /// <summary>An entity was physically deleted.</summary>
    Deleted,
    /// <summary>An entity was marked soft-deleted.</summary>
    SoftDeleted,
    /// <summary>A soft-deleted entity was restored.</summary>
    Restored
}

/// <summary>One property change recorded in an audit history entry.</summary>
/// <param name="Property">The mapped property name.</param>
/// <param name="OriginalValue">The value before the change, formatted invariantly.</param>
/// <param name="CurrentValue">The value after the change, formatted invariantly.</param>
public sealed record AuditFieldChange(string Property, string? OriginalValue, string? CurrentValue);

/// <summary>A persisted audit history entry for an entity change.</summary>
/// <param name="Id">Unique entry identifier.</param>
/// <param name="Timestamp">When the change was recorded.</param>
/// <param name="Action">The kind of change.</param>
/// <param name="EntityType">The CLR type full name of the changed entity.</param>
/// <param name="EntityKey">The formatted primary key of the changed entity.</param>
/// <param name="Actor">The actor supplied by the repository's actor provider, when configured.</param>
/// <param name="AuditData">The host-supplied audit payload for the write, when provided.</param>
/// <param name="Changes">The property values captured for the change.</param>
public sealed record AuditHistoryEntry(
    Guid Id,
    DateTimeOffset Timestamp,
    AuditAction Action,
    string EntityType,
    string EntityKey,
    string? Actor,
    string? AuditData,
    IReadOnlyList<AuditFieldChange> Changes);

/// <summary>Reads persisted audit history for an entity type.</summary>
public interface IAuditHistoryRepository<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    /// <summary>Returns the audit history for the entity with <paramref name="key"/>, oldest first.</summary>
    Task<IReadOnlyList<AuditHistoryEntry>> GetAuditHistoryAsync(TKey key, CancellationToken cancellationToken = default);
}
