namespace AutoClutch.Repo.Core;

/// <summary>
/// Optional repository operations for entities implementing <see cref="ISoftDeletable"/>.
/// </summary>
/// <remarks>
/// The entity type must implement <see cref="ISoftDeletable"/>; repositories that do not support
/// soft delete throw <see cref="NotSupportedException"/> from these operations. Normal reads
/// exclude soft-deleted entities unless a <c>...IncludingDeleted</c> member is used.
/// </remarks>
public interface ISoftDeleteRepository<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    /// <summary>Marks the entity as deleted. Returns false when it is missing or already deleted.</summary>
    Task<bool> SoftDeleteAsync(TKey key, string? auditData = null, CancellationToken cancellationToken = default);

    /// <summary>Clears the deleted flag. Returns false when it is missing or not deleted.</summary>
    Task<bool> RestoreAsync(TKey key, string? auditData = null, CancellationToken cancellationToken = default);

    /// <summary>Finds an entity by key, including soft-deleted rows.</summary>
    Task<TEntity?> FindIncludingDeletedAsync(TKey key, CancellationToken cancellationToken = default);

    /// <summary>Returns a query over all rows, including soft-deleted rows.</summary>
    IQueryable<TEntity> QueryIncludingDeleted();
}
