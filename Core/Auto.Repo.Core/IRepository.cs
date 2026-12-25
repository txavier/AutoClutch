using AutoClutch.Core;

namespace AutoClutch.Repo.Core;

public interface IRepository<TEntity, in TKey> : IEntityReader<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    /// <summary>Adds an entity and returns the stored entity.</summary>
    Task<TEntity> AddAsync(TEntity entity, CancellationToken cancellationToken = default);

    /// <summary>Updates an existing entity, or returns false if the key does not exist.</summary>
    Task<bool> UpdateAsync(TKey key, TEntity entity, CancellationToken cancellationToken = default);

    /// <summary>Deletes an existing entity, or returns false if the key does not exist.</summary>
    Task<bool> DeleteAsync(TKey key, CancellationToken cancellationToken = default);
}
