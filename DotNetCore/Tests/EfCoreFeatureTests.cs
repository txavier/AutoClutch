using Audit.Core.Providers;
using Audit.EntityFramework;
using AutoClutch.Repo.Core;
using AutoClutch.Repo.Core.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AutoClutch.Tests;

public sealed class EfCoreFeatureTests
{
    private static readonly object AuditConfigurationLock = new();

    [Fact]
    public async Task SoftDeleteHidesEntityAndRestoreBringsItBack()
    {
        await using var fixture = await FeatureFixture.CreateAsync();
        var repository = fixture.Repository;
        var item = await repository.AddAsync(new SoftItem { Name = "first", Price = 1m, CreatedAt = DateTime.UtcNow, Data = [1, 2] });
        var id = item.Id;

        Assert.True(await repository.SoftDeleteAsync(id, "soft-delete"));
        Assert.False(await repository.SoftDeleteAsync(id));
        Assert.Null(await repository.FindAsync(id));
        Assert.Empty(repository.Query().ToList());
        Assert.Empty(await repository.ListAsync());
        var deleted = await repository.FindIncludingDeletedAsync(id);
        Assert.NotNull(deleted);
        Assert.True(deleted.IsDeleted);
        Assert.Single(repository.QueryIncludingDeleted().ToList());

        Assert.True(await repository.RestoreAsync(id, "restore"));
        Assert.False(await repository.RestoreAsync(id));
        Assert.NotNull(await repository.FindAsync(id));
        Assert.Single(repository.Query().ToList());
        Assert.False(await repository.SoftDeleteAsync(999));
        Assert.False(await repository.RestoreAsync(999));
    }

    [Fact]
    public async Task SoftDeleteRejectsEntitiesThatAreNotSoftDeletable()
    {
        await using var fixture = await FeatureFixture.CreateAsync();
        var repository = new EfCoreRepository<PlainItem, int>(fixture.Context);

        Assert.Throws<NotSupportedException>(() => repository.SoftDeleteAsync(1).GetAwaiter().GetResult());
        await Assert.ThrowsAsync<NotSupportedException>(() => repository.RestoreAsync(1));
        await Assert.ThrowsAsync<NotSupportedException>(() => repository.BulkSoftDeleteAsync([1]));
        await Assert.ThrowsAsync<NotSupportedException>(() => repository.BulkRestoreAsync([1]));
        Assert.Empty(repository.QueryIncludingDeleted().ToList());
    }

    [Fact]
    public async Task AuditHistoryRecordsWritesSoftDeletesAndRestores()
    {
        await using var fixture = await FeatureFixture.CreateAsync();
        var repository = fixture.Repository;
        var now = new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var key = await repository.AddWithKeyAsync(
            new SoftItem { Name = "original", Price = 1.5m, CreatedAt = now, Data = [1, 2, 3] }, "create-audit");
        Assert.True(await repository.SoftDeleteAsync(key, "delete-audit"));
        Assert.True(await repository.RestoreAsync(key, "restore-audit"));
        Assert.Equal(1, await repository.UpdateWithAuditCountAsync(
            key, new SoftItem { Id = key, Name = "updated", Price = 2.5m, CreatedAt = now, Data = [4] }, "update-audit"));
        Assert.True(await repository.DeleteWithAuditAsync(key, "hard-delete-audit"));

        var history = await repository.GetAuditHistoryAsync(key);
        Assert.Equal(
            new[] { AuditAction.Added, AuditAction.SoftDeleted, AuditAction.Restored, AuditAction.Modified, AuditAction.Deleted },
            history.Select(entry => entry.Action).ToArray());
        Assert.All(history, entry => Assert.Equal("tester", entry.Actor));
        Assert.Equal("create-audit", history[0].AuditData);
        Assert.Equal("delete-audit", history[1].AuditData);
        Assert.Equal("restore-audit", history[2].AuditData);
        Assert.Equal("update-audit", history[3].AuditData);
        Assert.Equal("hard-delete-audit", history[4].AuditData);
        Assert.Contains(history[0].Changes, change => change.Property == "Name" && change.OriginalValue == null && change.CurrentValue == "original");
        Assert.Contains(history[0].Changes, change => change.Property == "CreatedAt" && change.CurrentValue == now.ToString("O"));
        Assert.Contains(history[0].Changes, change => change.Property == "Data" && change.CurrentValue == Convert.ToBase64String([1, 2, 3]));
        Assert.Contains(history[1].Changes, change => change.Property == "IsDeleted" && change.OriginalValue == "False" && change.CurrentValue == "True");
        Assert.Contains(history[2].Changes, change => change.Property == "IsDeleted" && change.OriginalValue == "True" && change.CurrentValue == "False");
        Assert.Equal(new[] { "Data", "Name", "Price" }, history[3].Changes.Select(change => change.Property).OrderBy(name => name).ToArray());
        Assert.Contains(history[3].Changes, change => change.Property == "Name" && change.OriginalValue == "original" && change.CurrentValue == "updated");
        Assert.Contains(history[4].Changes, change => change.Property == "Name" && change.OriginalValue == "updated" && change.CurrentValue == null);
    }

    [Fact]
    public async Task AuditHistoryRequiresMappingAndHandlesMalformedRows()
    {
        await using var fixture = await FeatureFixture.CreateAsync();
        var noAuditOptions = new DbContextOptionsBuilder<NoAuditContext>().UseSqlite(fixture.Connection).Options;
        await using var noAuditContext = new NoAuditContext(noAuditOptions);
        var noAudit = new EfCoreRepository<PlainItem, int>(noAuditContext);
        await Assert.ThrowsAsync<InvalidOperationException>(() => noAudit.GetAuditHistoryAsync(1));

        // The fixture model has the audit table mapped; malformed rows are tolerated.
        fixture.Context.Set<AutoClutchAuditLog>().Add(new AutoClutchAuditLog
        {
            Id = Guid.NewGuid(),
            Timestamp = DateTime.UtcNow,
            Action = "NotAnAction",
            EntityType = typeof(SoftItem).FullName!,
            EntityKey = "42",
            ChangesJson = "not-json",
        });
        await fixture.Context.SaveChangesAsync();
        var repository = fixture.Repository;
        var history = await repository.GetAuditHistoryAsync(42);
        var entry = Assert.Single(history);
        Assert.Equal(AuditAction.Modified, entry.Action);
        Assert.Empty(entry.Changes);
    }

    [Fact]
    public async Task BulkOperationsWriteAuditHistory()
    {
        await using var fixture = await FeatureFixture.CreateAsync();
        var repository = fixture.Repository;

        Assert.Equal(2, await repository.BulkInsertAsync(
            [new SoftItem { Name = "one", Price = 1m }, new SoftItem { Name = "two", Price = 2m }], "bulk-insert"));
        var ids = repository.Query().OrderBy(item => item.Id).Select(item => item.Id).ToList();
        Assert.Equal(2, ids.Count);
        Assert.All(await repository.GetAuditHistoryAsync(ids[0]), entry => Assert.Equal(AuditAction.Added, entry.Action));
        Assert.Equal("bulk-insert", (await repository.GetAuditHistoryAsync(ids[0]))[0].AuditData);

        Assert.Equal(1, await repository.BulkUpdateAsync(
            [new SoftItem { Id = ids[0], Name = "one-updated", Price = 5m }, new SoftItem { Id = 999, Name = "missing" }], "bulk-update"));
        Assert.Equal("one-updated", (await repository.FindAsync(ids[0]))?.Name);
        var updatedHistory = await repository.GetAuditHistoryAsync(ids[0]);
        Assert.Contains(updatedHistory, entry => entry.Action == AuditAction.Modified &&
            entry.Changes.Any(change => change.Property == "Name" && change.OriginalValue == "one" && change.CurrentValue == "one-updated"));

        Assert.Equal(2, await repository.BulkUpsertAsync(
            [new SoftItem { Id = ids[0], Name = "merged", Price = 6m }, new SoftItem { Id = 50, Name = "inserted", Price = 7m }], "bulk-upsert"));
        Assert.Equal("merged", (await repository.FindAsync(ids[0]))?.Name);
        Assert.Equal("inserted", (await repository.FindAsync(50))?.Name);
        Assert.Contains(await repository.GetAuditHistoryAsync(50), entry => entry.Action == AuditAction.Added);

        Assert.Equal(1, await repository.BulkDeleteAsync([ids[0], 999], "bulk-delete"));
        Assert.Null(await repository.FindAsync(ids[0]));
        Assert.Contains(await repository.GetAuditHistoryAsync(ids[0]), entry => entry.Action == AuditAction.Deleted && entry.AuditData == "bulk-delete");

        Assert.Equal(2, await repository.BulkSoftDeleteAsync([ids[1], 50], "bulk-soft"));
        Assert.Null(await repository.FindAsync(ids[1]));
        Assert.Equal(0, await repository.BulkSoftDeleteAsync([ids[1], 50]));
        Assert.Contains(await repository.GetAuditHistoryAsync(ids[1]), entry => entry.Action == AuditAction.SoftDeleted);
        Assert.Equal(2, await repository.BulkRestoreAsync([ids[1], 50], "bulk-restore"));
        Assert.NotNull(await repository.FindAsync(ids[1]));
        Assert.Equal(0, await repository.BulkRestoreAsync([ids[1], 50]));
        Assert.Contains(await repository.GetAuditHistoryAsync(ids[1]), entry => entry.Action == AuditAction.Restored && entry.AuditData == "bulk-restore");
    }

    [Fact]
    public async Task BulkOperationsHandleEmptyBatchesAndValidateInput()
    {
        await using var fixture = await FeatureFixture.CreateAsync();
        var repository = fixture.Repository;

        Assert.Equal(0, await repository.BulkInsertAsync([]));
        Assert.Equal(0, await repository.BulkUpdateAsync([]));
        Assert.Equal(0, await repository.BulkUpsertAsync([]));
        Assert.Equal(0, await repository.BulkDeleteAsync([]));
        Assert.Equal(0, await repository.BulkSoftDeleteAsync([]));
        Assert.Equal(0, await repository.BulkRestoreAsync([]));

        await Assert.ThrowsAsync<ArgumentNullException>(() => repository.BulkInsertAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.BulkInsertAsync([null!]));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.BulkUpdateAsync(
            [new SoftItem { Id = 1, Name = "a" }, new SoftItem { Id = 1, Name = "b" }]));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.BulkUpsertAsync(
            [new SoftItem { Id = 2, Name = "a" }, new SoftItem { Id = 2, Name = "b" }]));
        await Assert.ThrowsAsync<ArgumentNullException>(() => repository.BulkDeleteAsync(null!));

        var tracked = await repository.AddAsync(new SoftItem { Name = "tracked" });
        await Assert.ThrowsAsync<ArgumentException>(() => repository.BulkInsertAsync([tracked]));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.BulkUpdateAsync([tracked]));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.BulkUpsertAsync([tracked]));
    }

    [Fact]
    public async Task BulkOperationsWorkWithoutAuditMapping()
    {
        await using var fixture = await FeatureFixture.CreateAsync();
        var repository = new EfCoreRepository<PlainItem, int>(fixture.Context);

        Assert.Equal(2, await repository.BulkInsertAsync([new PlainItem { Name = "a" }, new PlainItem { Name = "b" }]));
        var first = (await repository.ListAsync()).OrderBy(item => item.Id).First();
        first.Name = "changed";
        Assert.Equal(1, await repository.BulkUpdateAsync([first]));
        Assert.Equal(2, await repository.BulkUpsertAsync([first, new PlainItem { Id = 20, Name = "new" }]));
        Assert.Equal(2, await repository.BulkDeleteAsync([first.Id, 20]));
    }

    [Fact]
    public async Task NullArgumentsAndCancellationAreValidated()
    {
        await using var fixture = await FeatureFixture.CreateAsync();
        var repository = fixture.Repository;

        await Assert.ThrowsAsync<ArgumentNullException>(() => repository.BulkUpdateAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => repository.BulkUpsertAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => repository.BulkSoftDeleteAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => repository.BulkRestoreAsync(null!));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.SoftDeleteAsync(1, cancellationToken: cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.RestoreAsync(1, cancellationToken: cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.BulkInsertAsync([], cancellationToken: cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.BulkSoftDeleteAsync([], cancellationToken: cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.GetAuditHistoryAsync(1, cancellation.Token));
    }

    [Fact]
    public async Task AuditNetInterceptorExtensionAddsInterceptorAndCapturesEvents()
    {
        lock (AuditConfigurationLock)
        {
            var previous = Audit.Core.Configuration.DataProvider;
            var provider = new InMemoryDataProvider();
            try
            {
                Audit.Core.Configuration.DataProvider = provider;
                var builder = new DbContextOptionsBuilder<NoAuditContext>();
                Assert.Same(builder, builder.AddAutoClutchAuditInterceptor());
                Assert.Same(builder, ((DbContextOptionsBuilder)builder).AddAutoClutchAuditInterceptor());
                Assert.Throws<ArgumentNullException>(() => ((DbContextOptionsBuilder)null!).AddAutoClutchAuditInterceptor());
                Assert.Throws<ArgumentNullException>(() => ((DbContextOptionsBuilder<NoAuditContext>)null!).AddAutoClutchAuditInterceptor());

                using var connection = new SqliteConnection("DataSource=:memory:");
                connection.Open();
                var options = new DbContextOptionsBuilder<NoAuditContext>()
                    .UseSqlite(connection)
                    .AddAutoClutchAuditInterceptor(new AuditSaveChangesInterceptor())
                    .Options;
                using (var context = new NoAuditContext(options))
                {
                    context.Database.EnsureCreated();
                    context.PlainItems.Add(new PlainItem { Name = "audited-by-auditnet" });
                    context.SaveChanges();
                }
                Assert.Contains(provider.GetAllEvents(), auditEvent => auditEvent.ToJson().Contains("audited-by-auditnet", StringComparison.Ordinal));
            }
            finally
            {
                Audit.Core.Configuration.DataProvider = previous;
            }
        }
        await Task.CompletedTask;
    }

    private sealed class FeatureFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private FeatureFixture(SqliteConnection connection, FeatureContext context)
        {
            _connection = connection;
            Context = context;
            Repository = new EfCoreRepository<SoftItem, int>(
                context, beginAuditScope: _ => new NoopDisposable(), actorProvider: () => "tester");
        }

        public FeatureContext Context { get; }
        public SqliteConnection Connection => _connection;
        public EfCoreRepository<SoftItem, int> Repository { get; }

        public static async Task<FeatureFixture> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<FeatureContext>().UseSqlite(connection).Options;
            var context = new FeatureContext(options);
            await context.Database.EnsureCreatedAsync();
            return new FeatureFixture(connection, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class FeatureContext(DbContextOptions<FeatureContext> options) : DbContext(options)
    {
        public DbSet<SoftItem> SoftItems => Set<SoftItem>();
        public DbSet<PlainItem> PlainItems => Set<PlainItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddAutoClutchAuditLog();
            modelBuilder.ApplySoftDeleteQueryFilter<SoftItem>();
        }
    }

    private sealed class NoAuditContext(DbContextOptions<NoAuditContext> options) : DbContext(options)
    {
        public DbSet<PlainItem> PlainItems => Set<PlainItem>();
    }

    private sealed class SoftItem : ISoftDeletable
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public DateTime CreatedAt { get; set; }
        public byte[] Data { get; set; } = [];
        public bool IsDeleted { get; set; }
    }

    private sealed class PlainItem
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }
}
