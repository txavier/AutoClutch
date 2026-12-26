using System.Linq.Expressions;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AutoClutch.Repo.Core.EntityFrameworkCore;

/// <summary>An asynchronous repository for an entity mapped by an EF Core context.</summary>
/// <remarks>
/// Use a caller-owned, scoped context and do not use it concurrently. Each successful write calls
/// <see cref="DbContext.SaveChangesAsync(CancellationToken)"/>, which also saves any other pending
/// changes in the context. Use a dedicated scope if those changes must not be saved together.
/// Unscoped <see cref="FindAsync"/> uses EF's tracked instance when available and does not refresh it.
/// That lookup treats pending inserts and deletes as absent. EF errors (including concurrency failures)
/// propagate. After a failed write, discard the scope or resolve its pending changes before reusing it.
/// </remarks>
public sealed class EfCoreRepository<TEntity, TKey> : IRepository<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    private readonly DbContext _context;
    private readonly DbSet<TEntity> _set;
    private readonly Func<TKey, object?[]>? _mapKey;
    private readonly Func<TEntity, TKey>? _readKey;
    private readonly Func<TKey, Expression<Func<TEntity, bool>>>? _parentFilter;
    private readonly Func<string, IDisposable>? _beginAuditScope;
    private readonly IReadOnlyList<IProperty> _keyProperties;

    /// <summary>Creates a repository using the entity's mapped scalar primary key.</summary>
    public EfCoreRepository(DbContext context) : this(context, mapKey: null, readKey: null)
    {
    }

    /// <summary>Creates a repository for an entity with a mapped primary key.</summary>
    /// <param name="context">The caller-owned EF Core context.</param>
    /// <param name="mapKey">
    /// For a composite key, maps its components to CLR values in EF's configured primary-key order.
    /// Omit for a single-column key when <typeparamref name="TKey"/> is the mapped CLR type.
    /// </param>
    public EfCoreRepository(DbContext context, Func<TKey, object?[]>? mapKey = null)
        : this(context, mapKey, readKey: null)
    {
    }

    /// <summary>Creates a repository with optional key, parent, and audit mappings.</summary>
    /// <param name="context">The caller-owned EF Core context.</param>
    /// <param name="mapKey">Maps the application key to CLR values in EF primary-key order.</param>
    /// <param name="readKey">Reads the application key from the saved entity when it cannot be read directly from EF primary-key metadata.</param>
    /// <param name="parentFilter">Creates an EF-translatable predicate for the requested parent.</param>
    /// <param name="beginAuditScope">Applies audit metadata for the duration of a write and restores prior audit state when disposed.</param>
    public EfCoreRepository(DbContext context, Func<TKey, object?[]>? mapKey = null,
        Func<TEntity, TKey>? readKey = null, Func<TKey, Expression<Func<TEntity, bool>>>? parentFilter = null,
        Func<string, IDisposable>? beginAuditScope = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _set = context.Set<TEntity>();
        _mapKey = mapKey;
        _readKey = readKey;
        _parentFilter = parentFilter;
        _beginAuditScope = beginAuditScope;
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
        await AddEntryAsync(entity, auditData: null, cancellationToken);
        return entity;
    }

    /// <summary>Inserts an entity and returns its primary key after EF saves generated values.</summary>
    public async Task<TKey> AddWithKeyAsync(TEntity entity, string? auditData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entity);
        if (_readKey is null && (_keyProperties.Count != 1 || !typeof(TKey).IsAssignableFrom(_keyProperties[0].ClrType)))
        {
            throw new InvalidOperationException("Returning this primary key requires an explicit inverse key mapping.");
        }

        var entry = await AddEntryAsync(entity, auditData, cancellationToken);
        if (_readKey is not null)
        {
            return _readKey(entry.Entity) ?? throw new InvalidOperationException("The inverse key mapping returned null.");
        }

        return entry.Property(_keyProperties[0].Name).CurrentValue is TKey key
            ? key
            : throw new InvalidOperationException("EF did not materialize the saved primary key as the requested type.");
    }

    private async Task<EntityEntry<TEntity>> AddEntryAsync(TEntity entity, string? auditData,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entity);
        EnsureNotTracked(entity, nameof(entity));
        using var auditScope = OpenAuditScope(auditData);
        var entry = await _set.AddAsync(entity, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        return entry;
    }

    private void EnsureNotTracked(TEntity entity, string parameterName)
    {
        if (_context.Entry(entity).State != EntityState.Detached)
        {
            throw new ArgumentException("The entity to insert must not already be tracked by this context.", parameterName);
        }
    }

    private IDisposable? OpenAuditScope(string? auditData)
    {
        if (string.IsNullOrEmpty(auditData))
        {
            return null;
        }

        return _beginAuditScope?.Invoke(auditData)
            ?? throw new InvalidOperationException("Audit data requires an audit scope configured for this repository.");
    }

    /// <summary>Adds untracked entities with one asynchronous save. An empty range does not save.</summary>
    public async Task AddRangeAsync(IEnumerable<TEntity> entities, string? auditData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entities);
        using var auditScope = OpenAuditScope(auditData);
        var batch = new List<TEntity>();
        foreach (var entity in entities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entity is null)
            {
                throw new ArgumentException("The range must not contain null entities.", nameof(entities));
            }
            EnsureNotTracked(entity, nameof(entities));
            batch.Add(entity);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (batch.Count != 0)
        {
            await _set.AddRangeAsync(batch, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task<TEntity?> FindAsync(TKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return (await FindEntryAsync(GetKeyValues(key), cancellationToken, trackForWrite: false))?.Entity;
    }

    /// <summary>Returns a composable, no-tracking query using the caller's context.</summary>
    public IQueryable<TEntity> Query() => _set.AsNoTracking();

    /// <summary>Returns a no-tracking query restricted by the configured parent filter.</summary>
    public IQueryable<TEntity> Query(TKey parentKey)
    {
        ArgumentNullException.ThrowIfNull(parentKey);
        var filter = _parentFilter?.Invoke(parentKey)
            ?? throw new InvalidOperationException("Parent-scoped reads require an explicit parent filter.");
        return Query().Where(filter);
    }

    /// <summary>Materializes an untracked list of entities.</summary>
    public async Task<IReadOnlyList<TEntity>> ListAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Query().ToListAsync(cancellationToken);
    }

    /// <summary>Materializes an untracked list restricted by the configured parent filter.</summary>
    public async Task<IReadOnlyList<TEntity>> ListAsync(TKey parentKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Query(parentKey).ToListAsync(cancellationToken);
    }

    /// <summary>Finds an untracked entity by both its persisted parent and its primary key.</summary>
    public async Task<TEntity?> FindInParentAsync(TKey parentKey, TKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = Query(parentKey);
        var keyValues = GetKeyValues(key);
        var entity = Expression.Parameter(typeof(TEntity), "entity");
        Expression? predicate = null;
        for (var i = 0; i < keyValues.Length; i++)
        {
            var property = _keyProperties[i];
            var access = Expression.Call(typeof(EF), nameof(EF.Property), [property.ClrType], entity,
                Expression.Constant(property.Name));
            // Use a captured value so EF can parameterize the query, as with an ordinary LINQ predicate.
            var keyValue = keyValues[i];
            Expression<Func<object?>> capture = () => keyValue;
            var value = Expression.Convert(capture.Body, property.ClrType);
            var equals = Expression.Call(typeof(object), nameof(object.Equals), Type.EmptyTypes,
                Expression.Convert(access, typeof(object)), Expression.Convert(value, typeof(object)));
            predicate = predicate is null ? equals : Expression.AndAlso(predicate, equals);
        }
        return await query.FirstOrDefaultAsync(Expression.Lambda<Func<TEntity, bool>>(predicate!, entity), cancellationToken);
    }

    /// <summary>
    /// Updates writable mapped scalar properties, not keys or navigations, on the existing tracked
    /// instance. The replacement must have the requested key; no row is inserted if the key is absent.
    /// </summary>
    public async Task<bool> UpdateAsync(TKey key, TEntity entity, CancellationToken cancellationToken = default)
        => (await UpdateEntryAsync(key, entity, auditData: null, cancellationToken)).HasValue;

    /// <summary>Returns the number of entries written by EF, or zero if the entity is missing.</summary>
    public Task<int> UpdateWithCountAsync(TKey key, TEntity entity, CancellationToken cancellationToken = default) =>
        UpdateWithAuditCountAsync(key, entity, cancellationToken: cancellationToken);

    /// <summary>Updates an entity with optional custom audit data and returns the EF save count.</summary>
    public async Task<int> UpdateWithAuditCountAsync(TKey key, TEntity entity, string? auditData = null,
        CancellationToken cancellationToken = default)
        => (await UpdateEntryAsync(key, entity, auditData, cancellationToken)).GetValueOrDefault();

    private async Task<int?> UpdateEntryAsync(TKey key, TEntity entity, string? auditData,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entity);
        using var auditScope = OpenAuditScope(auditData);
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
            return null;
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
        return await _context.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(TKey key, CancellationToken cancellationToken = default)
        => DeleteWithAuditAsync(key, auditData: null, cancellationToken);

    /// <summary>Deletes an existing entity, or returns false if it is missing.</summary>
    public async Task<bool> DeleteWithAuditAsync(TKey key, string? auditData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var auditScope = OpenAuditScope(auditData);
        var existing = await FindEntryAsync(GetKeyValues(key), cancellationToken, trackForWrite: true);
        if (existing is null)
        {
            return false;
        }

        _set.Remove(existing.Entity);
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Stops tracking an entity without saving; useful for discarding a failed insert.</summary>
    /// <remarks>This does not clear the change tracker or undo object mutations. Inspect any related entries separately.</remarks>
    public void Detach(TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        _context.Entry(entity).State = EntityState.Detached;
    }

    /// <summary>Runs a unit of work in a relational transaction under EF's configured execution strategy.</summary>
    /// <remarks>
    /// Use a dedicated scope without a current transaction or unsaved changes. Tracking is reset for
    /// each attempt; load or create entities inside the callback and save changes there explicitly.
    /// The callback may be replayed, including after an ambiguous commit failure. Design the work to
    /// be idempotent and do not perform non-repeatable external side effects in the callback.
    /// </remarks>
    public async Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(operation);
        var database = _context.Database;
        if (!database.GetService<IDbContextOptions>().Extensions.Any(IsRelationalProvider))
        {
            throw new NotSupportedException("Repository transactions require an EF Core relational provider.");
        }
        if (database.CurrentTransaction is not null || Transaction.Current is not null || database.GetEnlistedTransaction() is not null)
        {
            throw new InvalidOperationException("A repository transaction cannot run inside an existing transaction.");
        }

        var tracker = _context.ChangeTracker;
        if (!tracker.AutoDetectChangesEnabled)
        {
            tracker.DetectChanges();
        }
        if (tracker.HasChanges())
        {
            throw new InvalidOperationException("Save or discard pending context changes before starting a repository transaction.");
        }

        return await database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            token.ThrowIfCancellationRequested();
            tracker.Clear();
            try
            {
                // Disposal rolls back an uncommitted relational transaction without using the canceled token.
                await using var transaction = await database.BeginTransactionAsync(token);
                var result = await operation(token);
                token.ThrowIfCancellationRequested();
                await transaction.CommitAsync(token);
                return result;
            }
            catch
            {
                tracker.Clear();
                throw;
            }
        }, cancellationToken);
    }

    private static bool IsRelationalProvider(IDbContextOptionsExtension extension)
    {
        if (!extension.Info.IsDatabaseProvider)
        {
            return false;
        }

        // Match EF's public relational provider marker without requiring the Relational assembly
        // for document-only consumers. Neither provider names nor transaction warnings are probes.
        for (Type? type = extension.GetType(); type is not null; type = type.BaseType)
        {
            if (type.FullName == "Microsoft.EntityFrameworkCore.Infrastructure.RelationalOptionsExtension"
                && type.Assembly.GetName().Name == "Microsoft.EntityFrameworkCore.Relational")
            {
                return true;
            }
        }
        return false;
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
