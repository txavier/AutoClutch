using AutoClutch.Repo.Core;
using AutoClutch.Repo.Core.EntityFrameworkCore;
using AutoClutch.Repo.Core.MongoDB;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace AutoClutch.Tests;

public sealed class MongoRepositoryTests
{
    private const string OfflineConnectionString = "mongodb://127.0.0.1:1";
    private const string DatabaseName = "autoclutch_offline_test";
    private const string CollectionName = "products";

    [Fact]
    public void TypedOptionsConfigureMongoDbAndMapTheObjectIdPrimaryKey()
    {
        var builder = new DbContextOptionsBuilder<MongoTestContext>();
        Assert.Same(builder, builder.UseAutoClutchMongoDb(OfflineConnectionString, DatabaseName));
        using var db = new MongoTestContext(builder.Options);

        Assert.Equal("MongoDB.EntityFrameworkCore", db.Database.ProviderName);
        var options = Assert.IsType<MongoOptionsExtension>(builder.Options.FindExtension<MongoOptionsExtension>());
        Assert.Equal(OfflineConnectionString, options.ConnectionString);
        Assert.Equal(DatabaseName, options.DatabaseName);
        var entity = db.Model.FindEntityType(typeof(Product));
        Assert.NotNull(entity);
        Assert.Equal(CollectionName, entity.GetCollectionName());
        var key = entity.FindPrimaryKey();
        Assert.NotNull(key);
        var property = Assert.Single(key.Properties);
        Assert.Equal(nameof(Product.Id), property.Name);
        Assert.Equal(typeof(ObjectId), property.ClrType);
        Assert.Equal("_id", property.GetElementName());
    }

    [Fact]
    public void UntypedOptionsPreserveTheDefaultTransactionBehavior()
    {
        var builder = new DbContextOptionsBuilder();
        Assert.Same(builder, builder.UseAutoClutchMongoDb(OfflineConnectionString, DatabaseName));
        using var db = new MongoTestContext(builder.Options);

        Assert.Equal("MongoDB.EntityFrameworkCore", db.Database.ProviderName);
        Assert.Equal(AutoTransactionBehavior.WhenNeeded, db.Database.AutoTransactionBehavior);
    }

    [Theory]
    [InlineData(" ", DatabaseName, "connectionString")]
    [InlineData(OfflineConnectionString, " ", "databaseName")]
    public void OptionsRejectBlankConnectionDetails(string connectionString, string databaseName, string parameterName)
    {
        var builder = new DbContextOptionsBuilder();

        Assert.Throws<ArgumentException>(parameterName,
            () => builder.UseAutoClutchMongoDb(connectionString, databaseName));
    }

    [Fact]
    public async Task SharedRepositoryFindsTheTrackedDocumentByObjectId()
    {
        using var db = CreateContext();
        var product = new Product { Id = ObjectId.GenerateNewId(), Name = "Sample" };
        db.Attach(product);
        IRepository<Product, ObjectId> repository = new EfCoreRepository<Product, ObjectId>(db);

        Assert.Same(product, await repository.FindAsync(product.Id));
    }

    [Fact]
    public async Task SharedRepositoryRejectsAnUpdateWithAMismatchedObjectId()
    {
        using var db = CreateContext();
        var replacement = new Product { Id = ObjectId.GenerateNewId() };
        IRepository<Product, ObjectId> repository = new EfCoreRepository<Product, ObjectId>(db);

        await Assert.ThrowsAsync<ArgumentException>("entity",
            () => repository.UpdateAsync(ObjectId.GenerateNewId(), replacement));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    private static MongoTestContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<MongoTestContext>()
            .UseAutoClutchMongoDb(OfflineConnectionString, DatabaseName).Options;
        return new MongoTestContext(options);
    }

    private sealed class MongoTestContext(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Product>().ToCollection(CollectionName);
        }
    }

    private sealed class Product
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
    }
}
