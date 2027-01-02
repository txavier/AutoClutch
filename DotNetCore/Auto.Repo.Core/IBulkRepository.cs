namespace AutoClutch.Repo.Core;

/// <summary>
/// Optional batch write operations. Implementations may use EF Core tracking batches or
/// provider-specific set-based commands, and must apply the same audit and soft-delete rules as
/// the single-entity operations.
/// </summary>
public interface IBulkRepository<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    /// <summary>Inserts a batch of entities and returns the number of entities written.</summary>
    Task<int> BulkInsertAsync(IEnumerable<TEntity> entities, string? auditData = null, CancellationToken cancellationToken = default);

    /// <summary>Updates existing entities by key and returns the number of entities updated.</summary>
    Task<int> BulkUpdateAsync(IEnumerable<TEntity> entities, string? auditData = null, CancellationToken cancellationToken = default);

    /// <summary>Inserts new entities and updates existing entities by key (merge/upsert), returning the number written.</summary>
    Task<int> BulkUpsertAsync(IEnumerable<TEntity> entities, string? auditData = null, CancellationToken cancellationToken = default);

    /// <summary>Deletes the entities with the supplied keys and returns the number deleted.</summary>
    Task<int> BulkDeleteAsync(IEnumerable<TKey> keys, string? auditData = null, CancellationToken cancellationToken = default);

    /// <summary>Soft-deletes the entities with the supplied keys and returns the number marked deleted.</summary>
    Task<int> BulkSoftDeleteAsync(IEnumerable<TKey> keys, string? auditData = null, CancellationToken cancellationToken = default);

    /// <summary>Restores the soft-deleted entities with the supplied keys and returns the number restored.</summary>
    Task<int> BulkRestoreAsync(IEnumerable<TKey> keys, string? auditData = null, CancellationToken cancellationToken = default);
}
