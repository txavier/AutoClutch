using AutoClutch.Core;
using AutoClutch.Repo.Core;

namespace AutoClutch.Service.Core;

/// <summary>Provides basic repository access and exposes advanced operations when the repository supports them.</summary>
public class RepositoryService<TEntity, TKey>(IRepository<TEntity, TKey> repository)
    : IEntityReader<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    private readonly IRepository<TEntity, TKey> _repository = repository ?? throw new ArgumentNullException(nameof(repository));

    public virtual Task<TEntity?> FindAsync(TKey key, CancellationToken cancellationToken = default) =>
        _repository.FindAsync(key, cancellationToken);

    public virtual Task<TEntity> AddAsync(TEntity entity, CancellationToken cancellationToken = default) =>
        _repository.AddAsync(entity, cancellationToken);

    public virtual Task<bool> UpdateAsync(TKey key, TEntity entity, CancellationToken cancellationToken = default) =>
        _repository.UpdateAsync(key, entity, cancellationToken);

    public virtual Task<bool> DeleteAsync(TKey key, CancellationToken cancellationToken = default)
    {
        var auditData = GetAuditData(null);
        return auditData is null
            ? _repository.DeleteAsync(key, cancellationToken)
            : _repository.DeleteWithAuditAsync(key, auditData, cancellationToken);
    }

    public virtual Task<TEntity?> Get(TKey id, CancellationToken ct = default) => FindAsync(id, ct);

    public virtual Task<TEntity?> Get(TKey parentId, TKey id, CancellationToken ct = default) =>
        _repository.FindInParentAsync(parentId, id, ct);

    public virtual async Task<IEnumerable<TEntity>?> List(CancellationToken ct = default) =>
        await _repository.ListAsync(ct);

    public virtual async Task<IEnumerable<TEntity>?> List(TKey parentId, CancellationToken ct = default) =>
        await _repository.ListAsync(parentId, ct);

    public virtual IQueryable<TEntity> GetQueryable() => _repository.Query();

    public virtual IQueryable<TEntity> GetQueryable(TKey parentId) => _repository.Query(parentId);

    public virtual Task<TKey> AddWithKeyAsync(TEntity entity, CancellationToken ct = default) =>
        _repository.AddWithKeyAsync(entity, GetAuditData(null), ct);

    public virtual Task<int> UpdateWithCountAsync(TKey id, TEntity entity, string? loggedInUserName = null,
        CancellationToken ct = default) => _repository.UpdateWithAuditCountAsync(id, entity, GetAuditData(loggedInUserName), ct);

    /// <summary>Optionally produces audit data from the current operation's actor.</summary>
    /// <remarks>By default no extra audit payload is produced; host auditing remains active. Override this
    /// only when the repository has a corresponding audit scope. The CRUD contract supplies an actor for updates.</remarks>
    protected virtual string? GetAuditData(string? actor) => null;
}
