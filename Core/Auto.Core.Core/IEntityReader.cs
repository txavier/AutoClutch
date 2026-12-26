namespace AutoClutch.Core;

/// <summary>Provider-neutral entity access. Implementations can support lookup only or add query and write operations.</summary>
public interface IEntityReader<TEntity, TKey> where TEntity : class where TKey : notnull
{
    /// <summary>Finds an entity by its key, or returns null if it does not exist.</summary>
    Task<TEntity?> FindAsync(TKey key, CancellationToken cancellationToken = default);

    Task<TEntity?> Get(TKey id, CancellationToken ct = default) => FindAsync(id, ct);

    Task<TEntity?> Get(TKey parentId, TKey id, CancellationToken ct = default) =>
        throw new NotSupportedException("This entity provider does not support parent-scoped lookups.");

    Task<IEnumerable<TEntity>?> List(CancellationToken ct = default) =>
        throw new NotSupportedException("This entity provider does not support listing entities.");

    Task<IEnumerable<TEntity>?> List(TKey parentId, CancellationToken ct = default) =>
        throw new NotSupportedException("This entity provider does not support parent-scoped lists.");

    IQueryable<TEntity> GetQueryable() => throw new NotSupportedException("This entity provider does not support composable queries.");

    IQueryable<TEntity> GetQueryable(TKey parentId) =>
        throw new NotSupportedException("This entity provider does not support parent-scoped queries.");

    /// <summary>Inserts an entity and returns the saved entity.</summary>
    Task<TEntity> AddAsync(TEntity entity, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This entity provider does not support inserts.");

    /// <summary>Inserts an entity and returns its generated or assigned key.</summary>
    Task<TKey> AddWithKeyAsync(TEntity entity, CancellationToken ct = default) =>
        throw new NotSupportedException("This entity provider does not support returning generated keys.");

    /// <summary>Updates an entity and returns whether the key was found.</summary>
    Task<bool> UpdateAsync(TKey key, TEntity entity, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This entity provider does not support updates.");

    /// <summary>Updates an entity and returns the provider's save count.</summary>
    Task<int> UpdateWithCountAsync(TKey id, TEntity entity, string? loggedInUserName = null, CancellationToken ct = default) =>
        throw new NotSupportedException("This entity provider does not support returning update counts.");

    Task<bool> DeleteAsync(TKey key, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This entity provider does not support deletes.");
}
