using AutoClutch.Core;
using AutoClutch.Repo.Core;
using AutoClutch.Repo.Core.EntityFrameworkCore;
using AutoClutch.Service.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MongoDB.EntityFrameworkCore.Extensions;

namespace AutoClutch.Tests;

public sealed class RepositoryOperationsTests : IAsyncLifetime
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"autoclutch-operations-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task AddWithKeyReturnsTheGeneratedMappedScalarKey()
    {
        int key;
        await using (var db = OpenContext())
        {
            IRepository<Item, int> repository = new EfCoreRepository<Item, int>(db);
            var item = new Item { Label = "first" };
            key = await repository.AddWithKeyAsync(item);
            Assert.True(key > 0);
            Assert.Equal(item.Number, key);
        }
        await using var read = OpenContext();
        Assert.Equal("first", (await read.Items.FindAsync(key))?.Label);
    }

    [Fact]
    public async Task OneServiceSupportsEntityAndKeyWritesWithoutChangingTheirReturnSemantics()
    {
        await using var db = OpenContext();
        var service = new RepositoryService<Item, int>(new EfCoreRepository<Item, int>(db));
        IEntityReader<Item, int> contract = service;

        var first = new Item { Label = "first" };
        Assert.Same(first, await contract.AddAsync(first));
        var second = new Item { Label = "second" };
        var key = await contract.AddWithKeyAsync(second);
        Assert.Equal(second.Number, key);
        Assert.True(key > first.Number);
        Assert.True(await contract.UpdateAsync(first.Number, first));
        Assert.Equal(0, await contract.UpdateWithCountAsync(first.Number, first));
        second.Label = "updated";
        Assert.Equal(1, await contract.UpdateWithCountAsync(second.Number, second));
        Assert.Equal("updated", (await service.FindAsync(second.Number))?.Label);
    }

    [Fact]
    public async Task UnifiedReaderForwardsToRepositoryWithoutTreatingTheActorAsAuditData()
    {
        await using var db = OpenContext();
        var first = new Item { Label = "first" };
        IEntityReader<Item, int> reader = new EfCoreRepository<Item, int>(db);
        var key = await reader.AddWithKeyAsync(first);
        first.Label = "updated";
        Assert.Equal(1, await reader.UpdateWithCountAsync(key, first, loggedInUserName: "test-actor"));
        Assert.Equal("updated", (await reader.Get(key))?.Label);
        Assert.Single(reader.GetQueryable());
        Assert.Single((await reader.List())!);
    }

    [Fact]
    public void LegacyConstructorRetainsItsOptionalKeyMapper()
    {
        var constructor = typeof(EfCoreRepository<Item, int>).GetConstructor([typeof(DbContext), typeof(Func<int, object?[]>)])!;
        Assert.True(constructor.GetParameters()[1].IsOptional);
        Assert.Null(constructor.GetParameters()[1].DefaultValue);
    }

    [Fact]
    public async Task AddWithKeyReadsGeneratedShadowKeyValues()
    {
        int key;
        await using (var db = OpenContext())
        {
            var repository = new EfCoreRepository<ShadowItem, int>(db);
            var item = new ShadowItem { Label = "shadow" };
            key = await repository.AddWithKeyAsync(item);
            Assert.True(key > 0);
            Assert.Equal(key, db.Entry(item).Property<int>("Number").CurrentValue);
        }
        await using var read = OpenContext();
        Assert.Equal("shadow", (await read.Set<ShadowItem>().FindAsync(key))?.Label);
    }

    [Fact]
    public async Task AddWithKeySupportsAnExplicitInverseMapping()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, ItemKey>(db,
            mapKey: key => [key.Number], readKey: item => new ItemKey(item.Number));
        var item = new Item();
        var key = await repository.AddWithKeyAsync(item);
        Assert.True(key.Number > 0);
        Assert.Same(item, await repository.FindAsync(key));
    }

    [Fact]
    public async Task MissingInverseMappingForAnIncompatibleKeyFailsBeforeInsert()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, ItemKey>(db, mapKey: key => [key.Number]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddWithKeyAsync(new Item()));
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Empty(await db.Items.ToListAsync());
    }

    [Fact]
    public async Task AddRangeSavesOnceAndExposesAuditDataOnlyDuringTheWrite()
    {
        await using var db = OpenContext();
        db.AuditData = "outer";
        var repository = new EfCoreRepository<Item, int>(db, beginAuditScope: data => BeginAudit(db, data));
        var items = new Item[] { new(), new() };
        await repository.AddRangeAsync(items, "batch");
        await repository.AddRangeAsync([]);
        Assert.Equal(new[] { "batch" }, db.SavedAuditData);
        Assert.Equal("outer", db.AuditData);
        Assert.All(items, item => Assert.True(item.Number > 0));
        await using var read = OpenContext();
        Assert.Equal(2, await read.Items.CountAsync());
    }

    [Fact]
    public async Task AddRangeRejectsTrackedInputBeforeAddingOtherItems()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db);
        var tracked = await repository.AddAsync(new Item());
        var untracked = new Item();
        await Assert.ThrowsAsync<ArgumentException>(() => repository.AddRangeAsync([untracked, tracked]));
        Assert.Equal(EntityState.Detached, db.Entry(untracked).State);
        Assert.Single(db.SavedAuditData);
    }

    [Fact]
    public async Task CancellationDuringBatchEnumerationLeavesTheContextUnchanged()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db, beginAuditScope: data => BeginAudit(db, data));
        using var cancellation = new CancellationTokenSource();
        IEnumerable<Item> Batch()
        {
            yield return new Item();
            cancellation.Cancel();
            yield return new Item();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.AddRangeAsync(Batch(), "batch", cancellation.Token));
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Empty(db.SavedAuditData);
        Assert.Null(db.AuditData);
    }

    [Fact]
    public async Task UpdateWithCountReturnsTheActualSaveResultIncludingZero()
    {
        await using var db = OpenContext();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var repository = new EfCoreRepository<Item, int>(db, beginAuditScope: data => BeginAudit(db, data));
        var key = await repository.AddWithKeyAsync(new Item { Label = "original" }, "insert");
        db.ChangeTracker.Clear();
        Assert.Equal(0, await repository.UpdateWithCountAsync(key, new Item { Number = key, Label = "original" }));
        Assert.True(await repository.UpdateAsync(key, new Item { Number = key, Label = "original" }));
        db.Items.Add(new Item { Label = "also saved" });
        Assert.Equal(2, await repository.UpdateWithAuditCountAsync(key, new Item { Number = key, Label = "changed" }, "update"));
        Assert.Equal(0, await repository.UpdateWithCountAsync(-1, new Item { Number = -1 }));
        Assert.Equal(new string?[] { "insert", null, null, "update" }, db.SavedAuditData);
        Assert.Null(db.AuditData);
        Assert.Equal(QueryTrackingBehavior.NoTracking, db.ChangeTracker.QueryTrackingBehavior);
        await using var read = OpenContext();
        Assert.Equal("changed", (await read.Items.FindAsync(key))?.Label);
    }

    [Fact]
    public async Task AuditedDeleteReportsMissingRowsWithoutSaving()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db, beginAuditScope: data => BeginAudit(db, data));
        var key = await repository.AddWithKeyAsync(new Item());
        Assert.True(await repository.DeleteWithAuditAsync(key, "delete"));
        Assert.False(await repository.DeleteWithAuditAsync(key, "missing"));
        Assert.Equal(new string?[] { null, "delete" }, db.SavedAuditData);
        Assert.Null(db.AuditData);
        await using var read = OpenContext();
        Assert.Null(await read.Items.FindAsync(key));
    }

    [Fact]
    public async Task AuditScopeRestoresStateAfterADatabaseError()
    {
        await using (var seed = OpenContext())
        {
            await new EfCoreRepository<Item, int>(seed).AddAsync(new Item { Number = 14 });
        }
        await using var db = OpenContext();
        db.AuditData = "outer";
        var repository = new EfCoreRepository<Item, int>(db, beginAuditScope: data => BeginAudit(db, data));
        await Assert.ThrowsAsync<DbUpdateException>(() => repository.AddWithKeyAsync(new Item { Number = 14 }, "insert"));
        Assert.Equal(new[] { "insert" }, db.SavedAuditData);
        Assert.Equal("outer", db.AuditData);
    }

    [Fact]
    public async Task DetachLetsTheCallerRecoverFromAFailedInsertWithoutClearingOtherChanges()
    {
        await using (var seed = OpenContext())
        {
            await new EfCoreRepository<Item, int>(seed).AddAsync(new Item { Number = 14 });
        }
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db);
        var duplicate = new Item { Number = 14 };
        await Assert.ThrowsAsync<DbUpdateException>(() => repository.AddWithKeyAsync(duplicate));
        Assert.Equal(EntityState.Added, db.Entry(duplicate).State);
        var pending = db.Add(new Item { Label = "unrelated" });
        repository.Detach(duplicate);
        repository.Detach(duplicate);
        Assert.Equal(EntityState.Detached, db.Entry(duplicate).State);
        Assert.Equal(EntityState.Added, pending.State);
        Assert.Single(db.SavedAuditData);

        await repository.AddAsync(new Item { Label = "recovered" });
        await using var read = OpenContext();
        Assert.Equal(3, await read.Items.CountAsync());
    }

    [Fact]
    public async Task NonEmptyAuditDataWithoutAnAuditScopeCannotMutateOrSave()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db);
        var item = await repository.AddAsync(new Item { Label = "original" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddWithKeyAsync(new Item(), " "));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddRangeAsync([new Item()], "audit"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.UpdateWithAuditCountAsync(item.Number,
            new Item { Number = item.Number, Label = "changed" }, "audit"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.DeleteWithAuditAsync(item.Number, "audit"));
        Assert.Equal("original", item.Label);
        Assert.Equal(EntityState.Unchanged, Assert.Single(db.ChangeTracker.Entries()).State);
        Assert.Single(db.SavedAuditData);
    }

    [Fact]
    public async Task ScopedReadsUseThePersistedParentAndKeepQueriesComposableAndDetached()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db, parentFilter: parent => item => item.Owner == parent);
        var first = new Item { Owner = 10, Label = "first" };
        await repository.AddRangeAsync([first, new Item { Owner = 20, Label = "second" }]);
        first.Owner = 20;
        Assert.Null(await repository.FindInParentAsync(20, first.Number));
        var actual = await repository.FindInParentAsync(10, first.Number);
        Assert.NotSame(first, actual);
        Assert.Equal(10, actual?.Owner);
        Assert.Equal(EntityState.Detached, db.Entry(actual!).State);
        Assert.Equal("second", await repository.Query(20).Where(item => item.Number > 0).Select(item => item.Label).SingleAsync());
        Assert.Equal(first.Number, Assert.Single(await repository.ListAsync(10)).Number);
        Assert.Equal(2, (await repository.ListAsync()).Count);
        db.ChangeTracker.Clear();
        Assert.Equal(2, await repository.Query().CountAsync());
        Assert.All(await repository.ListAsync(), item => Assert.Equal(EntityState.Detached, db.Entry(item).State));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task ScopedReadsWithoutAnExplicitFilterFailClosed()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db);
        Assert.Throws<InvalidOperationException>(() => repository.Query(10));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.ListAsync(10));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.FindInParentAsync(10, 20));
        var nullFilter = new EfCoreRepository<Item, int>(db, parentFilter: _ => null!);
        Assert.Throws<InvalidOperationException>(() => nullFilter.Query(10));
    }

    [Fact]
    public async Task ScopedFindUsesAllCompositeKeyComponentsIncludingShadowProperties()
    {
        await using var db = OpenContext();
        foreach (var warehouse in new[] { "east", "west" })
        {
            var entry = db.Entry(new Stock { Number = 7 });
            entry.Property("Warehouse").CurrentValue = warehouse;
            entry.State = EntityState.Added;
        }
        await db.SaveChangesAsync();
        var repository = new EfCoreRepository<Stock, StockKey>(db,
            mapKey: key => [key.Number, key.Warehouse],
            parentFilter: key => item => EF.Property<string>(item, "Warehouse") == key.Warehouse);
        Assert.Null(await repository.FindInParentAsync(new StockKey(0, "west"), new StockKey(7, "east")));
        Assert.Null(await repository.FindInParentAsync(new StockKey(0, "east"), new StockKey(8, "east")));
        Assert.NotNull(await repository.FindInParentAsync(new StockKey(0, "east"), new StockKey(7, "east")));
    }

    [Fact]
    public async Task ScopedFindTranslatesAnEfValueConvertedKey()
    {
        await using var db = OpenContext();
        var item = new ConvertedItem { Key = new ConvertedKey(7), Owner = 3 };
        db.Add(item);
        await db.SaveChangesAsync();
        var repository = new EfCoreRepository<ConvertedItem, ConvertedKey>(db,
            parentFilter: key => candidate => candidate.Owner == key.Value);
        Assert.NotNull(await repository.FindInParentAsync(new ConvertedKey(3), item.Key));
        Assert.Null(await repository.FindInParentAsync(new ConvertedKey(4), item.Key));
        Assert.Null(await repository.FindInParentAsync(new ConvertedKey(3), new ConvertedKey(8)));
    }

    [Fact]
    public async Task PreCanceledOperationsDoNotInvokeCallerHooksOrSave()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db,
            parentFilter: _ => throw new InvalidOperationException(),
            beginAuditScope: _ => throw new InvalidOperationException());
        var token = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.AddWithKeyAsync(new Item(), "audit", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.AddRangeAsync([new Item()], "audit", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.UpdateWithAuditCountAsync(1, new Item { Number = 1 }, "audit", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.DeleteWithAuditAsync(1, "audit", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.ListAsync(token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.ListAsync(10, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.FindInParentAsync(10, 20, token));
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Empty(db.SavedAuditData);
    }

    [Fact]
    public async Task TransactionCommitsWritesAndReturnsCallbackResult()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db);
        using var cancellation = new CancellationTokenSource();
        var result = await repository.ExecuteInTransactionAsync(async token =>
        {
            Assert.Equal(cancellation.Token, token);
            Assert.NotNull(db.Database.CurrentTransaction);
            await repository.AddWithKeyAsync(new Item { Label = "committed" }, cancellationToken: token);
            return "result";
        }, cancellation.Token);
        Assert.Equal("result", result);
        Assert.Null(db.Database.CurrentTransaction);
        await using var read = OpenContext();
        Assert.Equal("committed", (await read.Items.SingleAsync()).Label);
    }

    [Fact]
    public async Task TransactionRollsBackOnCancellationEvenWhenTheCallbackReturnsNormally()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db);
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.ExecuteInTransactionAsync(async token =>
        {
            await repository.AddWithKeyAsync(new Item(), cancellationToken: token);
            cancellation.Cancel();
            return 1;
        }, cancellation.Token));
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Null(db.Database.CurrentTransaction);
        await using var read = OpenContext();
        Assert.False(await read.Items.AnyAsync());
    }

    [Fact]
    public async Task TransientFailureRetriesTheEntireTransactionWithoutStaleTracking()
    {
        await using var db = OpenContext(retry: true);
        var repository = new EfCoreRepository<Item, int>(db);
        var attempts = 0;
        await repository.ExecuteInTransactionAsync(async token =>
        {
            Assert.Empty(db.ChangeTracker.Entries());
            attempts++;
            await repository.AddWithKeyAsync(new Item { Label = $"attempt {attempts}" }, cancellationToken: token);
            if (attempts == 1)
            {
                db.Add(new Item { Label = "stale" });
                throw new RetryableTestException();
            }
            return true;
        });
        Assert.Equal(2, attempts);
        await using var read = OpenContext();
        Assert.Equal("attempt 2", (await read.Items.SingleAsync()).Label);
    }

    [Fact]
    public async Task TransactionRejectsPendingChangesWithoutDiscardingThem()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db);
        var pending = db.Add(new Item());
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.ExecuteInTransactionAsync<int>(
            _ => throw new Exception("The callback must not run.")));
        Assert.Equal(EntityState.Added, pending.State);
        Assert.Null(db.Database.CurrentTransaction);
    }

    [Fact]
    public async Task TransactionRejectsAnExistingTransactionWithoutEndingIt()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Item, int>(db);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.ExecuteInTransactionAsync<int>(
            _ => throw new Exception("The callback must not run.")));
        Assert.Same(transaction, db.Database.CurrentTransaction);
    }

    [Fact]
    public async Task TransactionRejectsTheMongoProviderWithoutInvokingTheCallback()
    {
        await using var db = new DocumentContext(new DbContextOptionsBuilder<DocumentContext>()
            .UseMongoDB("mongodb://127.0.0.1:1", "autoclutch_offline_test").Options);
        var repository = new EfCoreRepository<Document, int>(db);
        await Assert.ThrowsAsync<NotSupportedException>(() => repository.ExecuteInTransactionAsync<int>(
            _ => throw new Exception("The callback must not run.")));
    }

    public async Task InitializeAsync()
    {
        await using var db = OpenContext();
        await db.Database.EnsureCreatedAsync();
    }

    public Task DisposeAsync()
    {
        File.Delete(_databasePath);
        return Task.CompletedTask;
    }

    private ItemContext OpenContext(bool retry = false) => new(new DbContextOptionsBuilder<ItemContext>()
        .UseSqlite(new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString(),
            options =>
            {
                if (retry)
                {
                    options.ExecutionStrategy(dependencies => new TestExecutionStrategy(dependencies));
                }
            }).Options);

    private sealed class RetryableTestException : Exception;

    private sealed class TestExecutionStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, 1, TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is RetryableTestException;
    }

    private sealed class Document
    {
        public int Id { get; set; }
    }

    private sealed class DocumentContext(DbContextOptions<DocumentContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Document>();
    }

    private readonly record struct ItemKey(int Number);
    private readonly record struct StockKey(int Number, string Warehouse);

    private sealed class Stock
    {
        public int Number { get; set; }
    }

    private sealed class ShadowItem
    {
        public string Label { get; set; } = string.Empty;
    }

    private readonly struct ConvertedKey(int value)
    {
        public int Value { get; } = value;
    }

    private sealed class ConvertedItem
    {
        public ConvertedKey Key { get; set; }
        public int Owner { get; set; }
    }

    private static IDisposable BeginAudit(ItemContext db, string data)
    {
        var previous = db.AuditData;
        db.AuditData = data;
        return new AuditScope(() => db.AuditData = previous);
    }

    private sealed class AuditScope(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    private sealed class Item
    {
        public int Number { get; set; }
        public int Owner { get; set; }
        public string Label { get; set; } = string.Empty;
    }

    private sealed class ItemContext(DbContextOptions<ItemContext> options) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();
        public string? AuditData { get; set; }
        public List<string?> SavedAuditData { get; } = [];

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SavedAuditData.Add(AuditData);
            return base.SaveChangesAsync(cancellationToken);
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Item>().HasKey(item => item.Number);
            modelBuilder.Entity<Stock>().Property<string>("Warehouse");
            modelBuilder.Entity<Stock>().HasKey(nameof(Stock.Number), "Warehouse");
            modelBuilder.Entity<ShadowItem>().Property<int>("Number").ValueGeneratedOnAdd();
            modelBuilder.Entity<ShadowItem>().HasKey("Number");
            modelBuilder.Entity<ConvertedItem>().HasKey(item => item.Key);
            modelBuilder.Entity<ConvertedItem>().Property(item => item.Key)
                .HasConversion(key => key.Value, value => new ConvertedKey(value));
        }
    }
}