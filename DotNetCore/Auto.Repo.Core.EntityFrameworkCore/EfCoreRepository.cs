using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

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
public sealed class EfCoreRepository<TEntity, TKey> : IRepository<TEntity, TKey>,
    ISoftDeleteRepository<TEntity, TKey>, IBulkRepository<TEntity, TKey>, IAuditHistoryRepository<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    private static readonly JsonSerializerOptions AuditJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly DbContext _context;
    private readonly DbSet<TEntity> _set;
    private readonly Func<TKey, object?[]>? _mapKey;
    private readonly Func<TEntity, TKey>? _readKey;
    private readonly Func<TKey, Expression<Func<TEntity, bool>>>? _parentFilter;
    private readonly Func<string, IDisposable>? _beginAuditScope;
    private readonly Func<string?>? _actorProvider;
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
    /// <param name="actorProvider">Supplies the actor recorded on audit history rows; optional.</param>
    public EfCoreRepository(DbContext context, Func<TKey, object?[]>? mapKey = null,
        Func<TEntity, TKey>? readKey = null, Func<TKey, Expression<Func<TEntity, bool>>>? parentFilter = null,
        Func<string, IDisposable>? beginAuditScope = null, Func<string?>? actorProvider = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _set = context.Set<TEntity>();
        _mapKey = mapKey;
        _readKey = readKey;
        _parentFilter = parentFilter;
        _beginAuditScope = beginAuditScope;
        _actorProvider = actorProvider;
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
        await SaveWithAuditAsync(auditData, cancellationToken);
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
            await SaveWithAuditAsync(auditData, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task<TEntity?> FindAsync(TKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return (await FindEntryAsync(GetKeyValues(key), cancellationToken, trackForWrite: false))?.Entity;
    }

    /// <summary>Returns a composable, no-tracking query using the caller's context.</summary>
    /// <remarks>Entities implementing <see cref="ISoftDeletable"/> are excluded unless <see cref="QueryIncludingDeleted"/> is used.</remarks>
    public IQueryable<TEntity> Query() => typeof(ISoftDeletable).IsAssignableFrom(typeof(TEntity))
        ? _set.AsNoTracking().Where(NotDeletedFilter())
        : _set.AsNoTracking();

    /// <summary>Returns a no-tracking query over all rows, including soft-deleted rows.</summary>
    public IQueryable<TEntity> QueryIncludingDeleted() => _set.AsNoTracking().IgnoreQueryFilters();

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
        return await query.FirstOrDefaultAsync(KeyPredicate(GetKeyValues(key)), cancellationToken);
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
        return await SaveWithAuditAsync(auditData, cancellationToken);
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
        await SaveWithAuditAsync(auditData, cancellationToken);
        return true;
    }

    /// <summary>Marks the entity as soft-deleted. Requires the entity to implement <see cref="ISoftDeletable"/>.</summary>
    public async Task<bool> SoftDeleteAsync(TKey key, string? auditData = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireSoftDeletable();
        using var auditScope = OpenAuditScope(auditData);
        var existing = await FindEntryAsync(GetKeyValues(key), cancellationToken, trackForWrite: true, includeDeleted: true);
        if (existing is null || ((ISoftDeletable)existing.Entity).IsDeleted)
        {
            return false;
        }

        ((ISoftDeletable)existing.Entity).IsDeleted = true;
        await SaveWithAuditAsync(auditData, cancellationToken);
        return true;
    }

    /// <summary>Restores a soft-deleted entity. Requires the entity to implement <see cref="ISoftDeletable"/>.</summary>
    public async Task<bool> RestoreAsync(TKey key, string? auditData = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireSoftDeletable();
        using var auditScope = OpenAuditScope(auditData);
        var existing = await FindEntryAsync(GetKeyValues(key), cancellationToken, trackForWrite: true, includeDeleted: true);
        if (existing is null || !((ISoftDeletable)existing.Entity).IsDeleted)
        {
            return false;
        }

        ((ISoftDeletable)existing.Entity).IsDeleted = false;
        await SaveWithAuditAsync(auditData, cancellationToken);
        return true;
    }

    /// <summary>Finds an entity by key, including soft-deleted rows.</summary>
    public async Task<TEntity?> FindIncludingDeletedAsync(TKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return (await FindEntryAsync(GetKeyValues(key), cancellationToken, trackForWrite: false, includeDeleted: true))?.Entity;
    }

    /// <summary>Inserts a batch of detached entities with one save and audit capture.</summary>
    public async Task<int> BulkInsertAsync(IEnumerable<TEntity> entities, string? auditData = null,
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
                throw new ArgumentException("The batch must not contain null entities.", nameof(entities));
            }
            EnsureNotTracked(entity, nameof(entities));
            batch.Add(entity);
        }
        if (batch.Count == 0)
        {
            return 0;
        }

        await _set.AddRangeAsync(batch, cancellationToken);
        await SaveWithAuditAsync(auditData, cancellationToken);
        return batch.Count;
    }

    /// <summary>Updates existing detached entities by key in one batched save.</summary>
    public async Task<int> BulkUpdateAsync(IEnumerable<TEntity> entities, string? auditData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entities);
        using var auditScope = OpenAuditScope(auditData);
        var batch = MaterializeBulkBatch(entities, nameof(entities));
        if (batch.Count == 0)
        {
            return 0;
        }

        var existing = await LoadTrackedEntitiesAsync(batch.Select(item => item.KeyValues).ToList(), includeDeleted: false, cancellationToken);
        var byKey = existing.ToDictionary(entity => FormatKeyValues(ReadKeyValues(_context.Entry(entity))), StringComparer.Ordinal);
        var updated = 0;
        foreach (var (entity, keyValues) in batch)
        {
            if (byKey.TryGetValue(FormatKeyValues(keyValues), out var found))
            {
                CopyWritableProperties(_context.Entry(found), entity);
                updated++;
            }
        }
        if (updated > 0)
        {
            await SaveWithAuditAsync(auditData, cancellationToken);
        }
        return updated;
    }

    /// <summary>Inserts new entities and updates existing ones by key in one batched save.</summary>
    public async Task<int> BulkUpsertAsync(IEnumerable<TEntity> entities, string? auditData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entities);
        using var auditScope = OpenAuditScope(auditData);
        var batch = MaterializeBulkBatch(entities, nameof(entities));
        if (batch.Count == 0)
        {
            return 0;
        }

        var existing = await LoadTrackedEntitiesAsync(batch.Select(item => item.KeyValues).ToList(), includeDeleted: true, cancellationToken);
        var byKey = existing.ToDictionary(entity => FormatKeyValues(ReadKeyValues(_context.Entry(entity))), StringComparer.Ordinal);
        var written = 0;
        foreach (var (entity, keyValues) in batch)
        {
            if (byKey.TryGetValue(FormatKeyValues(keyValues), out var found))
            {
                CopyWritableProperties(_context.Entry(found), entity);
            }
            else
            {
                _set.Add(entity);
            }
            written++;
        }
        await SaveWithAuditAsync(auditData, cancellationToken);
        return written;
    }

    /// <summary>Deletes entities with the supplied keys in one batched save.</summary>
    public async Task<int> BulkDeleteAsync(IEnumerable<TKey> keys, string? auditData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(keys);
        using var auditScope = OpenAuditScope(auditData);
        var keyValues = MaterializeKeys(keys);
        if (keyValues.Count == 0)
        {
            return 0;
        }

        var existing = await LoadTrackedEntitiesAsync(keyValues, includeDeleted: false, cancellationToken);
        foreach (var entity in existing)
        {
            _set.Remove(entity);
        }
        if (existing.Count > 0)
        {
            await SaveWithAuditAsync(auditData, cancellationToken);
        }
        return existing.Count;
    }

    /// <summary>Soft-deletes entities with the supplied keys in one batched save.</summary>
    public async Task<int> BulkSoftDeleteAsync(IEnumerable<TKey> keys, string? auditData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(keys);
        RequireSoftDeletable();
        using var auditScope = OpenAuditScope(auditData);
        var keyValues = MaterializeKeys(keys);
        if (keyValues.Count == 0)
        {
            return 0;
        }

        var existing = await LoadTrackedEntitiesAsync(keyValues, includeDeleted: true, cancellationToken);
        var changed = 0;
        foreach (var entity in existing)
        {
            var deletable = (ISoftDeletable)entity;
            if (!deletable.IsDeleted)
            {
                deletable.IsDeleted = true;
                changed++;
            }
        }
        if (changed > 0)
        {
            await SaveWithAuditAsync(auditData, cancellationToken);
        }
        return changed;
    }

    /// <summary>Restores soft-deleted entities with the supplied keys in one batched save.</summary>
    public async Task<int> BulkRestoreAsync(IEnumerable<TKey> keys, string? auditData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(keys);
        RequireSoftDeletable();
        using var auditScope = OpenAuditScope(auditData);
        var keyValues = MaterializeKeys(keys);
        if (keyValues.Count == 0)
        {
            return 0;
        }

        var existing = await LoadTrackedEntitiesAsync(keyValues, includeDeleted: true, cancellationToken);
        var changed = 0;
        foreach (var entity in existing)
        {
            var deletable = (ISoftDeletable)entity;
            if (deletable.IsDeleted)
            {
                deletable.IsDeleted = false;
                changed++;
            }
        }
        if (changed > 0)
        {
            await SaveWithAuditAsync(auditData, cancellationToken);
        }
        return changed;
    }

    /// <summary>Reads persisted audit history for the entity with the supplied key, oldest first.</summary>
    public async Task<IReadOnlyList<AuditHistoryEntry>> GetAuditHistoryAsync(TKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_context.Model.FindEntityType(typeof(AutoClutchAuditLog)) is null)
        {
            throw new InvalidOperationException("Audit history requires ModelBuilder.AddAutoClutchAuditLog() on the DbContext model.");
        }

        var entityKey = FormatKeyValues(GetKeyValues(key));
        var entityType = typeof(TEntity).FullName ?? typeof(TEntity).Name;
        var logs = await _context.Set<AutoClutchAuditLog>().AsNoTracking()
            .Where(log => log.EntityType == entityType && log.EntityKey == entityKey)
            .OrderBy(log => log.Timestamp)
            .ThenBy(log => log.Id)
            .ToListAsync(cancellationToken);

        return logs.Select(log => new AuditHistoryEntry(
            log.Id,
            new DateTimeOffset(DateTime.SpecifyKind(log.Timestamp, DateTimeKind.Utc)),
            Enum.TryParse<AuditAction>(log.Action, out var action) ? action : AuditAction.Modified,
            log.EntityType,
            log.EntityKey,
            log.Actor,
            log.AuditData,
            DeserializeChanges(log.ChangesJson))).ToList();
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
        object?[] keyValues, CancellationToken cancellationToken, bool trackForWrite, bool includeDeleted = false)
    {
        var tracker = _context.ChangeTracker;
        var previousTracking = tracker.QueryTrackingBehavior;
        TEntity? entity;
        if (includeDeleted)
        {
            var query = _set.IgnoreQueryFilters().Where(KeyPredicate(keyValues));
            if (trackForWrite && previousTracking != QueryTrackingBehavior.TrackAll)
            {
                tracker.QueryTrackingBehavior = QueryTrackingBehavior.TrackAll;
                try
                {
                    entity = await query.FirstOrDefaultAsync(cancellationToken);
                }
                finally
                {
                    tracker.QueryTrackingBehavior = previousTracking;
                }
            }
            else
            {
                entity = await query.FirstOrDefaultAsync(cancellationToken);
            }
        }
        else if (trackForWrite && previousTracking != QueryTrackingBehavior.TrackAll)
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

        if (!includeDeleted && entity is ISoftDeletable { IsDeleted: true })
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

    private static void RequireSoftDeletable()
    {
        if (!typeof(ISoftDeletable).IsAssignableFrom(typeof(TEntity)))
        {
            throw new NotSupportedException($"{typeof(TEntity).Name} does not implement {nameof(ISoftDeletable)}.");
        }
    }

    private static Expression<Func<TEntity, bool>> NotDeletedFilter()
    {
        var entity = Expression.Parameter(typeof(TEntity), "entity");
        var property = Expression.Call(typeof(EF), nameof(EF.Property), [typeof(bool)], entity,
            Expression.Constant(nameof(ISoftDeletable.IsDeleted)));
        return Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(property, Expression.Constant(false)), entity);
    }

    private Expression<Func<TEntity, bool>> KeyPredicate(object?[] keyValues)
    {
        var entity = Expression.Parameter(typeof(TEntity), "entity");
        return Expression.Lambda<Func<TEntity, bool>>(BuildKeyBody(keyValues, entity), entity);
    }

    private Expression BuildKeyBody(object?[] keyValues, ParameterExpression entity)
    {
        Expression? predicate = null;
        for (var i = 0; i < keyValues.Length; i++)
        {
            var property = _keyProperties[i];
            var access = Expression.Call(typeof(EF), nameof(EF.Property), [property.ClrType], entity,
                Expression.Constant(property.Name));
            var keyValue = keyValues[i];
            Expression<Func<object?>> capture = () => keyValue;
            var value = Expression.Convert(capture.Body, property.ClrType);
            var equals = Expression.Call(typeof(object), nameof(object.Equals), Type.EmptyTypes,
                Expression.Convert(access, typeof(object)), Expression.Convert(value, typeof(object)));
            predicate = predicate is null ? equals : Expression.AndAlso(predicate, equals);
        }
        return predicate!;
    }

    private object?[] ReadKeyValues(EntityEntry entry)
    {
        var values = new object?[_keyProperties.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = entry.Property(_keyProperties[i].Name).CurrentValue;
        }
        return values;
    }

    private object?[] ReadDetachedKeyValues(TEntity entity, string parameterName)
    {
        var entry = _context.Entry(entity);
        var values = new object?[_keyProperties.Count];
        for (var i = 0; i < values.Length; i++)
        {
            if (_keyProperties[i].IsShadowProperty())
            {
                throw new ArgumentException("Bulk operations require entities with non-shadow primary keys.", parameterName);
            }
            values[i] = entry.Property(_keyProperties[i].Name).CurrentValue;
        }
        return values;
    }

    private List<(TEntity Entity, object?[] KeyValues)> MaterializeBulkBatch(IEnumerable<TEntity> entities, string parameterName)
    {
        var batch = new List<(TEntity Entity, object?[] KeyValues)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            if (entity is null)
            {
                throw new ArgumentException("The batch must not contain null entities.", parameterName);
            }
            EnsureNotTracked(entity, parameterName);
            var keyValues = ReadDetachedKeyValues(entity, parameterName);
            if (!seen.Add(FormatKeyValues(keyValues)))
            {
                throw new ArgumentException("Each batch entity must have a distinct primary key.", parameterName);
            }
            batch.Add((entity, keyValues));
        }
        return batch;
    }

    private List<object?[]> MaterializeKeys(IEnumerable<TKey> keys)
    {
        var values = new List<object?[]>();
        foreach (var key in keys)
        {
            values.Add(GetKeyValues(key));
        }
        return values;
    }

    private async Task<List<TEntity>> LoadTrackedEntitiesAsync(IReadOnlyList<object?[]> keyValuesList, bool includeDeleted,
        CancellationToken cancellationToken)
    {
        var distinct = new List<object?[]>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var keyValues in keyValuesList)
        {
            if (seen.Add(FormatKeyValues(keyValues)))
            {
                distinct.Add(keyValues);
            }
        }
        if (distinct.Count == 0)
        {
            return [];
        }

        var entity = Expression.Parameter(typeof(TEntity), "entity");
        Expression? body = null;
        foreach (var keyValues in distinct)
        {
            var part = BuildKeyBody(keyValues, entity);
            body = body is null ? part : Expression.OrElse(body, part);
        }
        var predicate = Expression.Lambda<Func<TEntity, bool>>(body!, entity);
        IQueryable<TEntity> query = _set;
        if (includeDeleted)
        {
            query = query.IgnoreQueryFilters();
        }
        else if (typeof(ISoftDeletable).IsAssignableFrom(typeof(TEntity)))
        {
            query = query.Where(NotDeletedFilter());
        }

        var tracker = _context.ChangeTracker;
        var previousTracking = tracker.QueryTrackingBehavior;
        if (previousTracking != QueryTrackingBehavior.TrackAll)
        {
            tracker.QueryTrackingBehavior = QueryTrackingBehavior.TrackAll;
        }
        try
        {
            return await query.Where(predicate).ToListAsync(cancellationToken);
        }
        finally
        {
            tracker.QueryTrackingBehavior = previousTracking;
        }
    }

    private void CopyWritableProperties(EntityEntry<TEntity> existing, TEntity incoming)
    {
        var replacement = _context.Entry(incoming);
        if (replacement.Metadata != existing.Metadata)
        {
            throw new ArgumentException("The replacement must have the same mapped entity type as the existing entity.", nameof(incoming));
        }
        foreach (var target in existing.Properties)
        {
            var metadata = target.Metadata;
            if (!metadata.IsKey() && !metadata.IsShadowProperty() && metadata.GetAfterSaveBehavior() == PropertySaveBehavior.Save)
            {
                target.CurrentValue = replacement.Property(metadata.Name).CurrentValue;
            }
        }
    }

    private async Task<int> SaveWithAuditAsync(string? auditData, CancellationToken cancellationToken)
    {
        var pending = BuildPendingAudit();
        if (pending.Count == 0)
        {
            return await _context.SaveChangesAsync(cancellationToken);
        }

        var database = _context.Database;
        IDbContextTransaction? transaction = null;
        try
        {
            if (database.GetService<IDbContextOptions>().Extensions.Any(IsRelationalProvider) && database.CurrentTransaction is null)
            {
                transaction = await database.BeginTransactionAsync(cancellationToken);
            }
            await _context.SaveChangesAsync(cancellationToken);
            var actor = _actorProvider?.Invoke();
            var logs = new List<AutoClutchAuditLog>(pending.Count);
            foreach (var item in pending)
            {
                var keyValues = item.KeyValues ?? ReadKeyValues(item.Entry);
                var changes = item.ComputeChangesAfterSave ? BuildCurrentChanges(item.Entry) : item.Changes;
                logs.Add(new AutoClutchAuditLog
                {
                    Id = Guid.NewGuid(),
                    Timestamp = DateTime.UtcNow,
                    Action = item.Action.ToString(),
                    EntityType = item.EntityType,
                    EntityKey = FormatKeyValues(keyValues),
                    Actor = actor,
                    AuditData = auditData,
                    ChangesJson = JsonSerializer.Serialize(changes, AuditJsonOptions),
                });
            }
            _context.Set<AutoClutchAuditLog>().AddRange(logs);
            await _context.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
            return pending.Count;
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    private List<PendingAudit> BuildPendingAudit()
    {
        if (_context.Model.FindEntityType(typeof(AutoClutchAuditLog)) is null)
        {
            return [];
        }

        _context.ChangeTracker.DetectChanges();
        var pending = new List<PendingAudit>();
        foreach (var entry in _context.ChangeTracker.Entries().ToList())
        {
            if (entry.Entity is AutoClutchAuditLog)
            {
                continue;
            }
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            var action = DetermineAction(entry);
            var entityType = entry.Metadata.ClrType.FullName ?? entry.Metadata.ClrType.Name;
            if (entry.State == EntityState.Added)
            {
                pending.Add(new PendingAudit(entry, action, entityType, [], null, ComputeChangesAfterSave: true));
            }
            else
            {
                pending.Add(new PendingAudit(entry, action, entityType, BuildChanges(entry), ReadKeyValues(entry), ComputeChangesAfterSave: false));
            }
        }
        return pending;
    }

    private static AuditAction DetermineAction(EntityEntry entry)
    {
        if (entry.State == EntityState.Modified && entry.Entity is ISoftDeletable)
        {
            var property = entry.Properties.FirstOrDefault(candidate => candidate.Metadata.Name == nameof(ISoftDeletable.IsDeleted));
            if (property is not null)
            {
                var original = property.OriginalValue as bool? ?? false;
                var current = property.CurrentValue as bool? ?? false;
                if (!original && current)
                {
                    return AuditAction.SoftDeleted;
                }
                if (original && !current)
                {
                    return AuditAction.Restored;
                }
            }
        }

        return entry.State switch
        {
            EntityState.Added => AuditAction.Added,
            EntityState.Deleted => AuditAction.Deleted,
            _ => AuditAction.Modified,
        };
    }

    private static List<AuditFieldChange> BuildChanges(EntityEntry entry)
    {
        var changes = new List<AuditFieldChange>();
        foreach (var property in entry.Properties)
        {
            if (property.Metadata.IsShadowProperty())
            {
                continue;
            }
            if (entry.State == EntityState.Modified && !property.IsModified)
            {
                continue;
            }
            var original = entry.State == EntityState.Added ? null : FormatAuditValue(property.OriginalValue);
            var current = entry.State == EntityState.Deleted ? null : FormatAuditValue(property.CurrentValue);
            changes.Add(new AuditFieldChange(property.Metadata.Name, original, current));
        }
        return changes;
    }

    private static List<AuditFieldChange> BuildCurrentChanges(EntityEntry entry)
    {
        var changes = new List<AuditFieldChange>();
        foreach (var property in entry.Properties)
        {
            if (property.Metadata.IsShadowProperty())
            {
                continue;
            }
            changes.Add(new AuditFieldChange(property.Metadata.Name, null, FormatAuditValue(property.CurrentValue)));
        }
        return changes;
    }

    private static string? FormatAuditValue(object? value) => value switch
    {
        null => null,
        string text => text,
        DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O", CultureInfo.InvariantCulture),
        byte[] bytes => Convert.ToBase64String(bytes),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static string FormatKeyValues(object?[] values) =>
        string.Join(",", values.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty));

    private static IReadOnlyList<AuditFieldChange> DeserializeChanges(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<AuditFieldChange>>(json, AuditJsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private sealed record PendingAudit(
        EntityEntry Entry,
        AuditAction Action,
        string EntityType,
        List<AuditFieldChange> Changes,
        object?[]? KeyValues,
        bool ComputeChangesAfterSave);
}
