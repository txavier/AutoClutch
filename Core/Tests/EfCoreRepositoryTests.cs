using AutoClutch.Repo.Core;
using AutoClutch.Repo.Core.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AutoClutch.Tests;

public sealed class EfCoreRepositoryTests : IAsyncLifetime
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"autoclutch-ef-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task CrudPersistsAcrossContextsUsingTheMappedGeneratedKey()
    {
        int key;
        await using (var db = OpenContext())
        {
            IRepository<Product, int> repository = new EfCoreRepository<Product, int>(db);
            var product = await repository.AddAsync(new Product { Name = "original" });
            key = product.Number;
            Assert.True(key > 0);
        }

        await using (var db = OpenContext())
        {
            var repository = new EfCoreRepository<Product, int>(db);
            var tracked = await repository.FindAsync(key);
            Assert.NotNull(tracked);
            Assert.Equal("original", tracked.Name);
            Assert.True(await repository.UpdateAsync(key, new Product { Number = key, Name = "updated" }));
            Assert.Same(tracked, await repository.FindAsync(key));
            Assert.Equal("updated", tracked.Name);
        }

        await using (var db = OpenContext())
        {
            var repository = new EfCoreRepository<Product, int>(db);
            Assert.Equal("updated", (await repository.FindAsync(key))?.Name);
            Assert.True(await repository.DeleteAsync(key));
        }

        await using (var db = OpenContext())
        {
            Assert.Null(await new EfCoreRepository<Product, int>(db).FindAsync(key));
        }
    }

    [Fact]
    public async Task MismatchedReplacementIsRejectedBeforeChangingTrackedValues()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Product, int>(db);
        var product = await repository.AddAsync(new Product { Name = "original" });

        var error = await Assert.ThrowsAsync<ArgumentException>(() => repository.UpdateAsync(
            product.Number, new Product { Number = product.Number + 1, Name = "wrong" }));

        Assert.Equal("entity", error.ParamName);
        Assert.Equal("original", product.Name);
        Assert.Equal(EntityState.Unchanged, db.Entry(product).State);
    }

    [Fact]
    public async Task MissingRowDoesNotGetUpsertedOrDeleted()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Product, int>(db);
        const int key = 42;

        Assert.False(await repository.UpdateAsync(key, new Product { Number = key, Name = "missing" }));
        Assert.False(await repository.DeleteAsync(key));
        Assert.Null(await repository.FindAsync(key));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task CompositeMappingUsesTheEfPrimaryKeyOrder()
    {
        var key = new StockKey(Number: 7, Warehouse: "east");
        await using (var db = OpenContext())
        {
            var repository = OpenStockRepository(db);
            await repository.AddAsync(new Stock { Number = key.Number, Warehouse = key.Warehouse, Quantity = 1 });
            await repository.AddAsync(new Stock { Number = key.Number, Warehouse = "west", Quantity = 2 });
        }

        await using (var db = OpenContext())
        {
            var repository = OpenStockRepository(db);
            Assert.Equal(1, (await repository.FindAsync(key))?.Quantity);
            await Assert.ThrowsAsync<ArgumentException>(() => repository.UpdateAsync(
                key, new Stock { Number = key.Number, Warehouse = "west", Quantity = 99 }));
            Assert.True(await repository.UpdateAsync(
                key, new Stock { Number = key.Number, Warehouse = key.Warehouse, Quantity = 3 }));
        }

        await using (var db = OpenContext())
        {
            var repository = OpenStockRepository(db);
            Assert.Equal(3, (await repository.FindAsync(key))?.Quantity);
            Assert.True(await repository.DeleteAsync(key));
            Assert.Null(await repository.FindAsync(key));
            Assert.Equal(2, (await repository.FindAsync(key with { Warehouse = "west" }))?.Quantity);
        }
    }

    [Fact]
    public async Task CompositeMapMustSupplyAllKeyValuesInTheModelOrder()
    {
        await using var db = OpenContext();
        Assert.Throws<ArgumentException>(() => new EfCoreRepository<Stock, StockKey>(db));
        var repository = new EfCoreRepository<Stock, StockKey>(db, key => [key.Number, key.Warehouse]);

        await Assert.ThrowsAsync<ArgumentException>(() => repository.FindAsync(new StockKey(7, "east")));
    }

    [Fact]
    public async Task UpdatePersistsWhenTheContextDefaultsToNoTracking()
    {
        int key;
        await using (var db = OpenContext())
        {
            var repository = new EfCoreRepository<Product, int>(db);
            key = (await repository.AddAsync(new Product { Name = "original" })).Number;
        }

        await using (var db = OpenContext())
        {
            db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
            var repository = new EfCoreRepository<Product, int>(db);
            Assert.True(await repository.UpdateAsync(key, new Product { Number = key, Name = "updated" }));
            Assert.Equal(QueryTrackingBehavior.NoTracking, db.ChangeTracker.QueryTrackingBehavior);
        }

        await using (var db = OpenContext())
        {
            Assert.Equal("updated", (await db.Set<Product>().FindAsync(key))?.Name);
        }
    }

    [Fact]
    public async Task PendingInsertDoesNotGetSavedOrDiscardedByUpdateOrDelete()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Product, int>(db);
        var product = new Product { Number = 42, Name = "pending" };
        db.Add(product);

        Assert.Null(await repository.FindAsync(product.Number));
        Assert.False(await repository.UpdateAsync(product.Number, new Product { Number = product.Number, Name = "update" }));
        Assert.False(await repository.DeleteAsync(product.Number));
        Assert.Equal(EntityState.Added, db.Entry(product).State);
        Assert.Equal("pending", product.Name);
        await using var verifier = OpenContext();
        Assert.Null(await verifier.Set<Product>().FindAsync(product.Number));
    }

    [Fact]
    public async Task PendingDeleteDoesNotGetSavedByAnotherOperationOnThatEntity()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Product, int>(db);
        var product = await repository.AddAsync(new Product { Name = "stored" });
        db.Remove(product);

        Assert.Null(await repository.FindAsync(product.Number));
        Assert.False(await repository.DeleteAsync(product.Number));
        Assert.Equal(EntityState.Deleted, db.Entry(product).State);
        await using var verifier = OpenContext();
        Assert.NotNull(await verifier.Set<Product>().FindAsync(product.Number));
    }

    [Fact]
    public async Task AddRejectsAnAlreadyTrackedEntity()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Product, int>(db);
        var product = await repository.AddAsync(new Product { Name = "stored" });

        await Assert.ThrowsAsync<ArgumentException>(() => repository.AddAsync(product));
        Assert.Equal(EntityState.Unchanged, db.Entry(product).State);
    }

    [Fact]
    public async Task CancellationStopsOperationsEvenIfTheEntityIsAlreadyTracked()
    {
        await using var db = OpenContext();
        var repository = new EfCoreRepository<Product, int>(db);
        var tracked = await repository.AddAsync(new Product { Name = "stored" });
        var token = new CancellationToken(canceled: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.FindAsync(tracked.Number, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.AddAsync(new Product { Name = "new" }, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.UpdateAsync(
            tracked.Number, new Product { Number = tracked.Number, Name = "update" }, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.DeleteAsync(tracked.Number, token));
        Assert.Equal("stored", tracked.Name);
        Assert.Equal(EntityState.Unchanged, Assert.Single(db.ChangeTracker.Entries()).State);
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

    private TestContext OpenContext()
    {
        var connection = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false };
        var options = new DbContextOptionsBuilder<TestContext>().UseSqlite(connection.ToString()).Options;
        return new TestContext(options);
    }

    private static EfCoreRepository<Stock, StockKey> OpenStockRepository(TestContext db)
    {
        return new EfCoreRepository<Stock, StockKey>(db, key => [key.Warehouse, key.Number]);
    }

    private sealed class TestContext(DbContextOptions<TestContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Product>().HasKey(product => product.Number);
            modelBuilder.Entity<Stock>().HasKey(stock => new { stock.Warehouse, stock.Number });
        }
    }

    private readonly record struct StockKey(int Number, string Warehouse);

    private sealed class Stock
    {
        public int Number { get; set; }
        public string Warehouse { get; set; } = "";
        public int Quantity { get; set; }
    }

    private sealed class Product
    {
        public int Number { get; set; }
        public string Name { get; set; } = "";
    }
}
