namespace AutoClutch.Core;

public interface IEntityReader<TEntity, in TKey> where TEntity : class where TKey : notnull
{
    /// <summary>Finds an entity by its key, or returns null if it does not exist.</summary>
    Task<TEntity?> FindAsync(TKey key, CancellationToken cancellationToken = default);
}
