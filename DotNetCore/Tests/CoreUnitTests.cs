using AutoClutch.Controller.Core;
using AutoClutch.Core;
using AutoClutch.Log.Core;
using AutoClutch.Repo.Core;
using AutoClutch.Service.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace AutoClutch.Tests;

public class RepositoryServiceTests
{
    private readonly MemoryRepository _repository = new();
    private static readonly Item Initial = new(1, "original");

    [Fact]
    public async Task AddReturnsStoredEntityAndForwardsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var service = new RepositoryService<Item, int>(_repository);

        Assert.Equal(Initial, await service.AddAsync(Initial, cancellation.Token));
        Assert.Equal(cancellation.Token, _repository.LastToken);
        Assert.Equal(Initial, await _repository.FindAsync(1));
    }

    [Fact]
    public async Task BasicRepositoryDoesNotSilentlyInsertWhenGeneratedKeysAreUnsupported()
    {
        var service = new RepositoryService<Item, int>(_repository);
        var crud = Assert.IsAssignableFrom<IEntityReader<Item, int>>(service);

        await Assert.ThrowsAsync<NotSupportedException>(async () => await crud.AddWithKeyAsync(Initial));
        Assert.Null(await _repository.FindAsync(Initial.Id));
    }

    [Fact]
    public async Task BasicRepositoryDoesNotSilentlyDeleteWhenAuditDataCannotBeRecorded()
    {
        IRepository<Item, int> repository = _repository;
        await repository.AddAsync(Initial);

        await Assert.ThrowsAsync<NotSupportedException>(async () => await repository.DeleteWithAuditAsync(Initial.Id, "audit-data"));
        Assert.Equal(Initial, await repository.FindAsync(Initial.Id));
        Assert.True(await repository.DeleteWithAuditAsync(Initial.Id));
    }

    [Fact]
    public async Task BasicRepositoryDoesNotFallBackToAnUnscopedQuery()
    {
        IRepository<Item, int> repository = _repository;
        await repository.AddAsync(Initial);

        Assert.Throws<NotSupportedException>(() => repository.Query(2));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await repository.FindInParentAsync(2, Initial.Id));
    }

    [Fact]
    public async Task BasicRepositoryRejectsUnsupportedOperationsWithoutDoingPartialWork()
    {
        IRepository<Item, int> repository = _repository;
        await repository.AddAsync(Initial);
        var updated = Initial with { Name = "updated" };
        var other = Initial with { Id = 2 };
        var callbackRan = false;

        Assert.Throws<NotSupportedException>(() => repository.Query());
        await Assert.ThrowsAsync<NotSupportedException>(async () => await repository.ListAsync());
        await Assert.ThrowsAsync<NotSupportedException>(async () => await repository.ListAsync(2));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await repository.AddRangeAsync([other]));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await repository.UpdateWithCountAsync(Initial.Id, updated));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await repository.ExecuteInTransactionAsync(_ =>
        {
            callbackRan = true;
            return Task.FromResult(0);
        }));
        Assert.False(callbackRan);
        Assert.Null(await repository.FindAsync(other.Id));
        Assert.Equal(Initial, await repository.FindAsync(Initial.Id));
    }

    [Fact]
    public async Task FindReturnsStoredEntityAndForwardsCancellation()
    {
        await _repository.AddAsync(Initial);
        using var cancellation = new CancellationTokenSource();
        IEntityReader<Item, int> reader = new RepositoryService<Item, int>(_repository);

        Assert.Equal(Initial, await reader.FindAsync(1, cancellation.Token));
        Assert.Equal(cancellation.Token, _repository.LastToken);
    }

    [Fact]
    public async Task UpdateReplacesExistingEntityAndForwardsCancellation()
    {
        await _repository.AddAsync(Initial);
        var updated = Initial with { Name = "updated" };
        using var cancellation = new CancellationTokenSource();
        var service = new RepositoryService<Item, int>(_repository);

        Assert.True(await service.UpdateAsync(1, updated, cancellation.Token));
        Assert.Equal(cancellation.Token, _repository.LastToken);
        Assert.Equal(updated, await _repository.FindAsync(1));
    }

    [Fact]
    public async Task UpdateDoesNotInsertMissingEntity()
    {
        var service = new RepositoryService<Item, int>(_repository);

        Assert.False(await service.UpdateAsync(1, Initial));
        Assert.Null(await _repository.FindAsync(1));
    }

    [Fact]
    public async Task DeleteRemovesEntityAndForwardsCancellation()
    {
        await _repository.AddAsync(Initial);
        using var cancellation = new CancellationTokenSource();
        var service = new RepositoryService<Item, int>(_repository);

        Assert.True(await service.DeleteAsync(1, cancellation.Token));
        Assert.Equal(cancellation.Token, _repository.LastToken);
        Assert.Null(await _repository.FindAsync(1));
    }

    [Fact]
    public async Task DeleteReturnsFalseForMissingEntity()
    {
        var service = new RepositoryService<Item, int>(_repository);

        Assert.False(await service.DeleteAsync(1));
    }
}

public class RepositoryControllerTests
{
    [Fact]
    public async Task LookupReturnsOkWithEntityAndForwardsCancellation()
    {
        var entity = new Item(1, "item");
        var repository = new MemoryRepository();
        await repository.AddAsync(entity);
        using var cancellation = new CancellationTokenSource();
        var controller = new ItemsController(repository);

        var result = await controller.LookupAsync(1, cancellation.Token);

        Assert.Equal(entity, Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(cancellation.Token, repository.LastToken);
    }

    [Fact]
    public async Task LookupReturnsNotFoundForMissingEntity()
    {
        var controller = new ItemsController(new MemoryRepository());

        var result = await controller.LookupAsync(1);

        Assert.IsType<NotFoundResult>(result.Result);
    }

    [Fact]
    public async Task LookupOnlyReaderRejectsWritesAndDoesNotBroadenScopedReads()
    {
        var entity = new Item(1, "read-only");
        IEntityReader<Item, int> reader = new LookupOnlyReader(entity);

        Assert.Same(entity, await reader.Get(1));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await reader.AddAsync(entity));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await reader.AddWithKeyAsync(entity));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await reader.UpdateAsync(1, entity));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await reader.UpdateWithCountAsync(1, entity));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await reader.DeleteAsync(1));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await reader.Get(2, 1));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await reader.List());
        await Assert.ThrowsAsync<NotSupportedException>(async () => await reader.List(2));
        Assert.Throws<NotSupportedException>(() => reader.GetQueryable());
        Assert.Throws<NotSupportedException>(() => reader.GetQueryable(2));
        Assert.Same(entity, await reader.FindAsync(1));
    }

    private sealed class LookupOnlyReader(Item entity) : IEntityReader<Item, int>
    {
        public Task<Item?> FindAsync(int key, CancellationToken cancellationToken = default) =>
            Task.FromResult(key == entity.Id ? entity : null);
    }

    private sealed class ItemsController(IEntityReader<Item, int> reader) : RepositoryController<Item, int>(reader)
    {
        internal Task<ActionResult<Item>> LookupAsync(int key, CancellationToken cancellationToken = default) =>
            GetByKeyAsync(key, cancellationToken);
    }
}

public class AuditLoggerTests
{
    [Theory]
    [InlineData("test-user")]
    [InlineData(null)]
    public void RecordEmitsStructuredAuditEvent(string? actor)
    {
        var logger = new RecordingLogger();

        new AuditLogger(logger).Record("updated", "1", actor);

        Assert.Equal(LogLevel.Information, logger.Level);
        Assert.Equal("updated", logger.Fields["Action"]);
        Assert.Equal("1", logger.Fields["EntityKey"]);
        Assert.Equal(actor, logger.Fields["Actor"]);
    }

    private sealed class RecordingLogger : ILogger<AuditLogger>
    {
        public LogLevel Level { get; private set; }
        public IReadOnlyDictionary<string, object?> Fields { get; private set; } = new Dictionary<string, object?>();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Level = logLevel;
            Fields = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(state).ToDictionary();
        }
    }
}

internal sealed record Item(int Id, string Name);

internal sealed class MemoryRepository : IRepository<Item, int>
{
    private readonly Dictionary<int, Item> _items = new();
    public CancellationToken LastToken { get; private set; }

    public Task<Item> AddAsync(Item entity, CancellationToken cancellationToken = default)
    {
        LastToken = cancellationToken;
        _items.Add(entity.Id, entity);
        return Task.FromResult(entity);
    }

    public Task<Item?> FindAsync(int key, CancellationToken cancellationToken = default)
    {
        LastToken = cancellationToken;
        return Task.FromResult(_items.GetValueOrDefault(key));
    }

    public Task<bool> UpdateAsync(int key, Item entity, CancellationToken cancellationToken = default)
    {
        LastToken = cancellationToken;
        if (!_items.ContainsKey(key))
        {
            return Task.FromResult(false);
        }

        _items[key] = entity;
        return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(int key, CancellationToken cancellationToken = default)
    {
        LastToken = cancellationToken;
        return Task.FromResult(_items.Remove(key));
    }
}