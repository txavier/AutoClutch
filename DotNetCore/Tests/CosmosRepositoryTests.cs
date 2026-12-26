using AutoClutch.Repo.Core.CosmosDb;
using AutoClutch.Repo.Core.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace AutoClutch.Core.Tests;

public sealed class CosmosRepositoryTests
{
    private const string DatabaseName = "autoclutch_offline_test";
    private const string ContainerName = "documents";
    private static readonly string OfflineConnectionString =
        $"AccountEndpoint=https://cosmos.invalid/;AccountKey={Convert.ToBase64String(new byte[64])};";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConfiguresCosmosWithTheFullHierarchicalDocumentKey(bool useTypedBuilder)
    {
        using var db = CreateContext(useTypedBuilder);

        Assert.Equal("Microsoft.EntityFrameworkCore.Cosmos", db.Database.ProviderName);
        Assert.Equal(DatabaseName, db.Database.GetCosmosDatabaseId());
        var entity = db.Model.FindEntityType(typeof(Document));
        Assert.NotNull(entity);
        Assert.Equal(ContainerName, entity.GetContainer());
        var idProperty = entity.FindProperty(nameof(Document.Id));
        Assert.NotNull(idProperty);
        Assert.Equal("id", CosmosPropertyExtensions.GetJsonPropertyName(idProperty));
        Assert.Equal([nameof(Document.Tenant), nameof(Document.Region), nameof(Document.Active)],
            entity.GetPartitionKeyPropertyNames());
        Assert.Equal([nameof(Document.Id), nameof(Document.Tenant), nameof(Document.Region), nameof(Document.Active)],
            entity.FindPrimaryKey()!.Properties.Select(property => property.Name));
    }

    [Fact]
    public async Task FindsTrackedDocumentsWithTheSameIdInDifferentPartitions()
    {
        await using var db = CreateContext();
        var repository = CreateRepository(db);
        Document[] documents =
        [
            new("document-1", "tenant-a", "east", true),
            new("document-1", "tenant-b", "east", true),
            new("document-1", "tenant-a", "west", true),
            new("document-1", "tenant-a", "east", false)
        ];
        db.AttachRange(documents);

        foreach (var document in documents)
        {
            Assert.Same(document, await repository.FindAsync(KeyOf(document)));
        }
    }

    [Theory]
    [InlineData("document-2", "tenant-a", "east", true)]
    [InlineData("document-1", "tenant-b", "east", true)]
    [InlineData("document-1", "tenant-a", "west", true)]
    [InlineData("document-1", "tenant-a", "east", false)]
    public async Task RejectsAReplacementWithADifferentIdOrPartitionComponent(
        string id, string tenant, string region, bool active)
    {
        await using var db = CreateContext();
        var repository = CreateRepository(db);
        var original = new Document("document-1", "tenant-a", "east", true);
        var replacement = new Document(id, tenant, region, active);
        db.Attach(original);

        await Assert.ThrowsAsync<ArgumentException>("entity", () => repository.UpdateAsync(KeyOf(original), replacement));

        var tracked = Assert.Single(db.ChangeTracker.Entries<Document>());
        Assert.Same(original, tracked.Entity);
        Assert.Equal(EntityState.Unchanged, tracked.State);
    }

    [Fact]
    public async Task PreCanceledOperationsLeaveTheTrackerUnchanged()
    {
        await using var db = CreateContext();
        var document = new Document("document-1", "tenant-a", "east", true);
        var key = KeyOf(document);
        var repository = new EfCoreRepository<Document, DocumentKey>(db, _ =>
            throw new InvalidOperationException("Canceled operations must not map the key."));
        var token = new CancellationToken(canceled: true);

        Assert.Equal(token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => repository.AddAsync(document, token))).CancellationToken);
        Assert.Equal(token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => repository.FindAsync(key, token))).CancellationToken);
        Assert.Equal(token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => repository.UpdateAsync(key, document, token))).CancellationToken);
        Assert.Equal(token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => repository.DeleteAsync(key, token))).CancellationToken);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    private static EfCoreRepository<Document, DocumentKey> CreateRepository(CosmosTestContext db)
    {
        return new(db, key => [key.Id, key.Tenant, key.Region, key.Active]);
    }

    private static DocumentKey KeyOf(Document document)
    {
        return new(document.Id, document.Tenant, document.Region, document.Active);
    }

    private static CosmosTestContext CreateContext(bool useTypedBuilder = true)
    {
        var builder = new DbContextOptionsBuilder<CosmosTestContext>();
        if (useTypedBuilder)
        {
            // The assignment also verifies that the typed overload preserves the builder type.
            DbContextOptionsBuilder<CosmosTestContext> configured =
                builder.UseAutoClutchCosmosDb(OfflineConnectionString, DatabaseName, ConfigureOffline);
            Assert.Same(builder, configured);
        }
        else
        {
            Assert.Same(builder, ((DbContextOptionsBuilder)builder)
                .UseAutoClutchCosmosDb(OfflineConnectionString, DatabaseName, ConfigureOffline));
        }

        Assert.True(builder.IsConfigured);
        return new CosmosTestContext(builder.Options);
    }

    private static void ConfigureOffline(CosmosDbContextOptionsBuilder options)
    {
        options.ConnectionMode(Microsoft.Azure.Cosmos.ConnectionMode.Gateway)
            .HttpClientFactory(() => new HttpClient(new NoNetworkHandler()));
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("Offline Cosmos tests must not issue HTTP requests.");
        }
    }

    private sealed class CosmosTestContext(DbContextOptions<CosmosTestContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Document>()
                .ToContainer(ContainerName)
                .HasPartitionKey(document => new { document.Tenant, document.Region, document.Active });
        }
    }

    private sealed record Document(string Id, string Tenant, string Region, bool Active);

    private readonly record struct DocumentKey(string Id, string Tenant, string Region, bool Active);
}
