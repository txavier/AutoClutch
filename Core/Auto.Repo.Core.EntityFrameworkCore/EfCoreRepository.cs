using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AutoClutch.Repo.Core.EntityFrameworkCore;

/// <summary>An asynchronous repository for an entity mapped by an EF Core context.</summary>
/// <remarks>
/// Use a caller-owned, scoped context and do not use it concurrently. Each successful write calls
/// <see cref="DbContext.SaveChangesAsync(CancellationToken)"/>, which also saves any other pending
/// changes in the context. Use a dedicated scope if those changes must not be saved together.
/// Reads use EF's tracked instance when available; they do not refresh it from the database.
/// Pending inserts and deletes are treated as absent. EF errors (including concurrency failures)
/// propagate. After a failed write, discard the scope or resolve its pending changes before reusing it.
/// </remarks>
public sealed class EfCoreRepository<TEntity, TKey> : IRepository<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    private readonly DbContext _context;
    private readonly DbSet<TEntity> _set;
    private readonly Func<TKey, object?[]>? _mapKey;
    private readonly IReadOnlyList<IProperty> _keyProperties;

    /// <summary>Creates a repository for an entity with a mapped primary key.</summary>
    /// <param name="context">The caller-owned EF Core context.</param>
    /// <param name="mapKey">
    /// For a composite key, maps its components to CLR values in EF's configured primary-key order.
    /// Omit for a single-column key when <typeparamref name="TKey"/> is the mapped CLR type.
    /// </param>
    public EfCoreRepository(DbContext context, Func<TKey, object?[]>? mapKey = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _set = context.Set<TEntity>();
        _mapKey = mapKey;
        _keyProperties = context.Model.FindEntityType(typeof(TEntity))?.FindPrimaryKey()?.Properties
            ?? throw new ArgumentException($"{typeof(TEntity).Name} must be mapped with a primary key.", nameof(context));

        if (_keyProperties.Count != 1 && mapKey is null)
        {
            throw new ArgumentException("A composite primary key requires an explicit key mapping.", nameof(mapKey));
        }
    }

    /// <summary>Inserts a new, untracked entity and returns it with any generated values.</summary>
    public async Task<TEntity> AddAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entity);
        if (_context.Entry(entity).State != EntityState.Detached)
        {
            throw new ArgumentException("The entity to insert must not already be tracked by this context.", nameof(entity));
        }

        await _set.AddAsync(entity, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        return entity;
    }

    /// <inheritdoc />
    public async Task<TEntity?> FindAsync(TKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return (await FindEntryAsync(GetKeyValues(key), cancellationToken, trackForWrite: false))?.Entity;
    }

    /// <summary>
    /// Updates writable mapped scalar properties, not keys or navigations, on the existing tracked
    /// instance. The replacement must have the requested key; no row is inserted if the key is absent.
    /// </summary>
    public async Task<bool> UpdateAsync(TKey key, TEntity entity, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entity);
        var keyValues = GetKeyValues(key);
        var replacement = _context.Entry(entity);
        for (var i = 0; i < _keyProperties.Count; i++)
        {
            var property = _keyProperties[i];
            if ((property.IsShadowProperty() && replacement.State == EntityState.Detached)
                || !property.GetKeyValueComparer().Equals(keyValues[i], replacement.Property(property.Name).CurrentValue))
            {
                throw new ArgumentException("The replacement entity must carry the requested primary key. Shadow key values require a tracked entity.", nameof(entity));
            }
        }

        var existing = await FindEntryAsync(keyValues, cancellationToken, trackForWrite: true);
        if (existing is null)
        {
            return false;
        }

        if (replacement.Metadata != existing.Metadata)
        {
            throw new ArgumentException("The replacement must have the same mapped entity type as the existing entity.", nameof(entity));
        }

        foreach (var target in existing.Properties)
        {
            var metadata = target.Metadata;
            if (!metadata.IsKey() && !metadata.IsShadowProperty() && metadata.GetAfterSaveBehavior() == PropertySaveBehavior.Save)
            {
                target.CurrentValue = replacement.Property(metadata.Name).CurrentValue;
            }
        }
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(TKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var existing = await FindEntryAsync(GetKeyValues(key), cancellationToken, trackForWrite: true);
        if (existing is null)
        {
            return false;
        }

        _set.Remove(existing.Entity);
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async ValueTask<EntityEntry<TEntity>?> FindEntryAsync(
        object?[] keyValues, CancellationToken cancellationToken, bool trackForWrite)
    {
        var tracker = _context.ChangeTracker;
        var previousTracking = tracker.QueryTrackingBehavior;
        TEntity? entity;
        if (trackForWrite && previousTracking != QueryTrackingBehavior.TrackAll)
        {
            // Materialize into the tracker so EF retains shadow values and concurrency originals.
            tracker.QueryTrackingBehavior = QueryTrackingBehavior.TrackAll;
            try
            {
                entity = await _set.FindAsync(keyValues, cancellationToken);
            }
            finally
            {
                tracker.QueryTrackingBehavior = previousTracking;
            }
        }
        else
        {
            entity = await _set.FindAsync(keyValues, cancellationToken);
        }

        if (entity is null)
        {
            return null;
        }

        var entry = _context.Entry(entity);
        return entry.State is EntityState.Added or EntityState.Deleted ? null : entry;
    }

    private object?[] GetKeyValues(TKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        object?[]? values = _mapKey is null ? [key] : _mapKey(key);
        if (values is null || values.Length != _keyProperties.Count)
        {
            throw new ArgumentException($"Expected {_keyProperties.Count} primary-key value(s) in model order.", nameof(key));
        }

        for (var i = 0; i < values.Length; i++)
        {
            var property = _keyProperties[i];
            var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (!type.IsInstanceOfType(values[i]))
            {
                throw new ArgumentException($"Primary-key value '{property.Name}' must be a non-null {type.Name}.", nameof(key));
            }
        }

        return values;
    }
}
