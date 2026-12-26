using AutoClutch.Core;

namespace AutoClutch.Repo.Core;

/// <summary>Provides basic CRUD and optional provider-specific repository operations.</summary>
/// <remarks>Optional operations throw <see cref="NotSupportedException"/> unless the repository implements them.
/// In particular, a missing parent scope must not fall back to an unfiltered lookup.</remarks>
public interface IRepository<TEntity, TKey> : IEntityReader<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    abstract Task<TEntity> IEntityReader<TEntity, TKey>.AddAsync(TEntity entity, CancellationToken cancellationToken);
    abstract Task<bool> IEntityReader<TEntity, TKey>.UpdateAsync(TKey key, TEntity entity, CancellationToken cancellationToken);
    abstract Task<bool> IEntityReader<TEntity, TKey>.DeleteAsync(TKey key, CancellationToken cancellationToken);

    Task<TEntity?> IEntityReader<TEntity, TKey>.Get(TKey parentId, TKey id, CancellationToken ct) =>
        FindInParentAsync(parentId, id, ct);

    async Task<IEnumerable<TEntity>?> IEntityReader<TEntity, TKey>.List(CancellationToken ct) => await ListAsync(ct);

    async Task<IEnumerable<TEntity>?> IEntityReader<TEntity, TKey>.List(TKey parentId, CancellationToken ct) =>
        await ListAsync(parentId, ct);

    IQueryable<TEntity> IEntityReader<TEntity, TKey>.GetQueryable() => Query();

    IQueryable<TEntity> IEntityReader<TEntity, TKey>.GetQueryable(TKey parentId) => Query(parentId);

    Task<TKey> IEntityReader<TEntity, TKey>.AddWithKeyAsync(TEntity entity, CancellationToken ct) =>
        AddWithKeyAsync(entity, auditData: null, cancellationToken: ct);

    // An actor is not custom audit data. Hosts can translate it in RepositoryService.
    Task<int> IEntityReader<TEntity, TKey>.UpdateWithCountAsync(TKey id, TEntity entity, string? loggedInUserName, CancellationToken ct) =>
        UpdateWithAuditCountAsync(id, entity, auditData: null, cancellationToken: ct);

    /// <summary>Inserts an entity and returns its stored key.</summary>
    Task<TKey> AddWithKeyAsync(TEntity entity, string? auditData = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This repository does not support returning generated keys.");

    /// <summary>Inserts a batch of entities in a single save operation.</summary>
    Task AddRangeAsync(IEnumerable<TEntity> entities, string? auditData = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This repository does not support batch inserts.");

    /// <summary>Updates an entity and reports the provider's save count.</summary>
    Task<int> UpdateWithAuditCountAsync(TKey key, TEntity entity, string? auditData = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This repository does not support returning update counts.");

    /// <summary>Deletes an entity with optional audit data. The default supports deletion without audit data only.</summary>
    Task<bool> DeleteWithAuditAsync(TKey key, string? auditData = null, CancellationToken cancellationToken = default) =>
        string.IsNullOrEmpty(auditData)
            ? DeleteAsync(key, cancellationToken)
            : throw new NotSupportedException("This repository does not support custom delete audit data.");

    Task<IReadOnlyList<TEntity>> ListAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This repository does not support listing entities.");

    Task<IReadOnlyList<TEntity>> ListAsync(TKey parentKey, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This repository does not support parent-scoped lists.");

    IQueryable<TEntity> Query() => throw new NotSupportedException("This repository does not support composable queries.");

    IQueryable<TEntity> Query(TKey parentKey) =>
        throw new NotSupportedException("This repository does not support parent-scoped queries.");

    Task<TEntity?> FindInParentAsync(TKey parentKey, TKey key, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This repository does not support parent-scoped lookups.");

    Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This repository does not support executing work in a transaction.");
}
