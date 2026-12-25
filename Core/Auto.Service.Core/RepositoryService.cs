using AutoClutch.Core;
using AutoClutch.Repo.Core;

namespace AutoClutch.Service.Core;

public class RepositoryService<TEntity, TKey>(IRepository<TEntity, TKey> repository) : IEntityReader<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    public Task<TEntity?> FindAsync(TKey key, CancellationToken cancellationToken = default) =>
        repository.FindAsync(key, cancellationToken);

    public Task<TEntity> AddAsync(TEntity entity, CancellationToken cancellationToken = default) =>
        repository.AddAsync(entity, cancellationToken);

    public Task<bool> UpdateAsync(TKey key, TEntity entity, CancellationToken cancellationToken = default) =>
        repository.UpdateAsync(key, entity, cancellationToken);

    public Task<bool> DeleteAsync(TKey key, CancellationToken cancellationToken = default) =>
        repository.DeleteAsync(key, cancellationToken);
}
