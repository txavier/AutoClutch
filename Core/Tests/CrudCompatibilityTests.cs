using System.Net;
using System.Net.Http.Json;
using System.Numerics;
using System.Security.Claims;
using AutoClutch.Controller.Core;
using AutoClutch.Core;
using AutoClutch.Repo.Core;
using AutoClutch.Service.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace AutoClutch.Core.Tests;

public class CrudCompatibilityTests
{
    [Fact]
    public async Task ServicePreservesRepositoryKeysCountsAndCancellation()
    {
        var repository = new TestRepository<long>();
        IEntityReader<Item, long> service = new RepositoryService<Item, long>(repository);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var item = new Item(4, 0);

        Assert.Equal(6_000_000_000L, await service.AddWithKeyAsync(item, token));
        Assert.Equal((null, token), repository.Call);
        Assert.Equal(3, await service.UpdateWithCountAsync(4, item, "test-actor", token));
        Assert.Equal((null, token), repository.Call);
        Assert.True(await service.DeleteAsync(4, token));
        Assert.Equal((null, token), repository.Call);
    }

    [Fact]
    public async Task ServiceReadsHonorParentScopeAndCancellation()
    {
        var repository = new TestRepository<long>();
        var service = new RepositoryService<Item, long>(repository);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;

        Assert.Equal(4L, (await service.Get(4, token))?.Id);
        Assert.Equal((null, token), repository.Call);
        Assert.Equal(4L, (await service.Get(0, 4, token))?.Id);
        Assert.Equal((null, token), repository.Call);
        Assert.Null(await service.Get(8, 4, token));
        Assert.Equal(2, (await service.List(token))!.Count());
        Assert.Equal((null, token), repository.Call);
        Assert.Equal(4L, Assert.Single((await service.List(0, token))!).Id);
        Assert.Equal((null, token), repository.Call);
        Assert.Equal(2, service.GetQueryable().Count());
        Assert.Equal(5L, Assert.Single(service.GetQueryable(8)).Id);
    }

    [Fact]
    public async Task ServiceAuditOverrideCanSupplyAmbientActorForWrites()
    {
        var repository = new TestRepository<long>();
        var service = new AuditedService(repository);
        var item = new Item(4, 0);

        await service.AddWithKeyAsync(item);
        Assert.Equal("audit:ambient", repository.Call.Audit);
        await service.UpdateWithCountAsync(4, item, "test-actor");
        Assert.Equal("audit:test-actor", repository.Call.Audit);
        await service.DeleteAsync(4);
        Assert.Equal("audit:ambient", repository.Call.Audit);
    }

    [Theory]
    [InlineData("crud-long")]
    [InlineData("crud-int")]
    public async Task OptionalParentIdDistinguishesMissingZeroAndMalformed(string route)
    {
        await using var app = await CreateApp();
        using var client = app.GetTestClient();

        Assert.Equal(new[] { 4L, 5L }, (await client.GetFromJsonAsync<Item[]>(route))!.Select(item => item.Id));
        Assert.Equal(4L, Assert.Single((await client.GetFromJsonAsync<Item[]>($"{route}?parentId=0"))!).Id);
        Assert.Empty((await client.GetFromJsonAsync<Item[]>($"{route}?parentId=123"))!);
        using var malformed = await client.GetAsync($"{route}?parentId=invalid");
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
    }

    [Fact]
    public async Task LookupOnlyControllerDoesNotInheritWriteActions()
    {
        await using var app = await CreateApp();
        using var client = app.GetTestClient();
        using var refused = await client.DeleteAsync("lookup-only/4");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, refused.StatusCode);
        Assert.Equal(4L, (await client.GetFromJsonAsync<Item>("lookup-only/4"))?.Id);
    }

    [Fact]
    public async Task CreatedLocationResolvesViaInheritedGetAndUsesRepositoryKey()
    {
        await using var app = await CreateApp();
        using var client = app.GetTestClient();
        using var created = await client.PostAsJsonAsync("crud-long", new Item(0, 8));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("/crud-long/6000000000", created.Headers.Location?.AbsolutePath);
        Assert.Equal("create-stamp", (await created.Content.ReadFromJsonAsync<Item>())?.AuditStamp);
        Assert.Equal(6_000_000_000L, (await client.GetFromJsonAsync<Item>(created.Headers.Location))?.Id);
    }

    [Theory]
    [InlineData(4L, 4L, HttpStatusCode.OK, 3)]
    [InlineData(5L, 5L, HttpStatusCode.OK, 0)]
    [InlineData(13L, 13L, HttpStatusCode.NotFound, null)]
    [InlineData(4L, 5L, HttpStatusCode.BadRequest, null)]
    public async Task UpdatePreservesCountsAndRejectsMissingOrMismatchedKeys(long id, long bodyId,
        HttpStatusCode expectedStatus, int? expectedCount)
    {
        await using var app = await CreateApp(builder => builder.Services.AddScoped<IEntityReader<Item, long>, AuditedService>());
        using var client = app.GetTestClient();
        using var response = await client.PutAsJsonAsync($"crud-long/{id}", new Item(bodyId, 0));

        Assert.Equal(expectedStatus, response.StatusCode);
        var repository = (TestRepository<long>)app.Services.GetRequiredService<IRepository<Item, long>>();
        if (expectedCount.HasValue)
        {
            Assert.Equal(expectedCount.Value, await response.Content.ReadFromJsonAsync<int>());
        }

        if (id == bodyId)
        {
            Assert.Equal("update-stamp", repository.UpdatedEntity?.AuditStamp);
            Assert.Equal("audit:test-actor", repository.UpdateActor);
        }
        else
        {
            Assert.Null(repository.UpdatedEntity);
        }
    }

    [Fact]
    public async Task DeleteReturnsNoContentWhenRemovedAndNotFoundWhenAlreadyMissing()
    {
        await using var app = await CreateApp();
        using var client = app.GetTestClient();
        using var deleted = await client.DeleteAsync("crud-long/4");
        using var missing = await client.DeleteAsync("crud-long/4");
        using var get = await client.GetAsync("crud-long/4");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
    }

    [Fact]
    public async Task DeleteReturnsBadRequestWhenAnExistingEntityCannotBeDeleted()
    {
        await using var app = await CreateApp(builder =>
            builder.Services.AddScoped<IEntityReader<Item, long>, DeleteRefusingService>());
        using var client = app.GetTestClient();
        using var refused = await client.DeleteAsync("crud-long/4");
        using var missing = await client.DeleteAsync("crud-long/99");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task ControllerUsesRequestAbortedForSingleArgumentActionsAndExplicitUpdateToken()
    {
        var repository = new TestRepository<long>();
        var controller = new CompatibilityLongController(new RepositoryService<Item, long>(repository));
        using var aborted = new CancellationTokenSource();
        using var update = new CancellationTokenSource();
        controller.ControllerContext = new() { HttpContext = new DefaultHttpContext { RequestAborted = aborted.Token } };
        controller.Request.QueryString = new QueryString("?parentId=0");
        aborted.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.List(0));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.Get(4));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.Create(new Item(0, 0)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.Delete(4));
        Assert.IsType<OkObjectResult>(await controller.Update(4, new Item(4, 0), update.Token));
        Assert.Equal((null, update.Token), repository.Call);
    }

    [Fact]
    public async Task ControllerValidatesDirectNullBodiesAndUsesDefaultsWithoutARequest()
    {
        var repository = new TestRepository<int>();
        var controller = new CompatibilityIntController(new RepositoryService<Item, int>(repository));

        Assert.IsType<BadRequestObjectResult>(await controller.Create(null!));
        Assert.IsType<BadRequestObjectResult>(await controller.Update(4, null!, default));
        var listed = Assert.IsType<OkObjectResult>((await controller.List(0)).Result);
        Assert.Equal(4L, Assert.Single(Assert.IsAssignableFrom<IEnumerable<Item>>(listed.Value)).Id);
        Assert.IsType<OkObjectResult>((await controller.Get(4)).Result);
        Assert.IsType<CreatedAtActionResult>(await controller.Create(new Item(0, 0)));
        Assert.IsType<OkObjectResult>(await controller.Update(4, new Item(4, 0), default));
        Assert.IsType<NoContentResult>(await controller.Delete(4));
        Assert.Equal((null, default), repository.Call);
    }

    [Fact]
    public async Task NullListGivesGenericProblemAndExceptionsAreHandledByHost()
    {
        await using var app = await CreateApp(builder => builder.Services.AddScoped<IEntityReader<Item, long>, FailingService>());
        using var client = app.GetTestClient();
        using var nullList = await client.GetAsync("crud-long");
        using var failedGet = await client.GetAsync("crud-long/4");

        Assert.Equal(HttpStatusCode.InternalServerError, nullList.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, failedGet.StatusCode);
        Assert.DoesNotContain(FailingService.InternalError, await failedGet.Content.ReadAsStringAsync());
    }

    private static async Task<WebApplication> CreateApp(Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IRepository<Item, long>, TestRepository<long>>();
        builder.Services.AddSingleton<IRepository<Item, int>, TestRepository<int>>();
        builder.Services.AddScoped<IEntityReader<Item, long>, RepositoryService<Item, long>>();
        builder.Services.AddScoped<IEntityReader<Item, int>, RepositoryService<Item, int>>();
        builder.Services.AddControllers().AddApplicationPart(typeof(CrudCompatibilityTests).Assembly);
        builder.Services.AddProblemDetails();
        configure?.Invoke(builder);
        var app = builder.Build();
        app.UseExceptionHandler();
        app.Use((context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "test-actor")], "Test"));
            return next(context);
        });
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    public sealed record Item(long Id, long ParentId)
    {
        public string? AuditStamp { get; set; }
    }

    private sealed class AuditedService(IRepository<Item, long> repository) : RepositoryService<Item, long>(repository)
    {
        protected override string GetAuditData(string? actor) => $"audit:{actor ?? "ambient"}";
    }

    private sealed class DeleteRefusingService(IRepository<Item, long> repository)
        : RepositoryService<Item, long>(repository)
    {
        public override Task<bool> DeleteAsync(long id, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class FailingService(IRepository<Item, long> repository) : RepositoryService<Item, long>(repository)
    {
        public const string InternalError = "Synthetic provider detail";
        public override Task<Item?> Get(long id, CancellationToken ct = default) => throw new InvalidOperationException(InternalError);
        public override Task<IEnumerable<Item>?> List(CancellationToken ct = default) => Task.FromResult<IEnumerable<Item>?>(null);
    }

    private sealed class TestRepository<TKey> : IRepository<Item, TKey> where TKey : struct, INumberBase<TKey>
    {
        private readonly List<Item> _items = [new(4, 0), new(5, 8)];
        public (string? Audit, CancellationToken Token) Call { get; private set; }
        public Item? UpdatedEntity { get; private set; }
        public string? UpdateActor { get; private set; }

        private Task<T> Reply<T>(T result, CancellationToken token, string? audit = null)
        {
            token.ThrowIfCancellationRequested();
            Call = (audit, token);
            return Task.FromResult(result);
        }

        public Task<Item?> FindAsync(TKey key, CancellationToken cancellationToken = default) =>
            Reply(_items.SingleOrDefault(item => item.Id == long.CreateChecked(key)), cancellationToken);

        public Task<TKey> AddWithKeyAsync(Item entity, string? auditData = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = typeof(TKey) == typeof(int) ? 6_000L : 6_000_000_000L;
            _items.Add(entity with { Id = id });
            return Reply(TKey.CreateChecked(id), cancellationToken, auditData);
        }

        public Task<int> UpdateWithAuditCountAsync(TKey key, Item entity, string? auditData = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            UpdatedEntity = entity;
            UpdateActor = auditData;
            return Reply(long.CreateChecked(key) == 4 ? 3 : 0, cancellationToken, auditData);
        }

        public Task<bool> DeleteWithAuditAsync(TKey key, string? auditData = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Reply(_items.RemoveAll(item => item.Id == long.CreateChecked(key)) > 0, cancellationToken, auditData);
        }

        public async Task<Item> AddAsync(Item entity, CancellationToken cancellationToken = default)
        {
            var key = await AddWithKeyAsync(entity, cancellationToken: cancellationToken);
            return (await FindAsync(key, cancellationToken))!;
        }

        public async Task<bool> UpdateAsync(TKey key, Item entity, CancellationToken cancellationToken = default)
        {
            if (await FindAsync(key, cancellationToken) is null)
            {
                return false;
            }

            await UpdateWithAuditCountAsync(key, entity, cancellationToken: cancellationToken);
            return true;
        }

        public Task<bool> DeleteAsync(TKey key, CancellationToken cancellationToken = default) =>
            DeleteWithAuditAsync(key, cancellationToken: cancellationToken);

        public Task<IReadOnlyList<Item>> ListAsync(CancellationToken cancellationToken = default) =>
            Reply<IReadOnlyList<Item>>(_items, cancellationToken);

        public Task<IReadOnlyList<Item>> ListAsync(TKey parentKey, CancellationToken cancellationToken = default) =>
            Reply<IReadOnlyList<Item>>(Query(parentKey).ToArray(), cancellationToken);

        public IQueryable<Item> Query() => _items.AsQueryable();
        public IQueryable<Item> Query(TKey parentKey) => Query().Where(item => item.ParentId == long.CreateChecked(parentKey));

        public Task AddRangeAsync(IEnumerable<Item> entities, string? auditData = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Item?> FindInParentAsync(TKey parentKey, TKey key, CancellationToken cancellationToken = default) =>
            Reply(Query(parentKey).SingleOrDefault(item => item.Id == long.CreateChecked(key)), cancellationToken);

        public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> operation,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}

[Route("crud-long")]
public sealed class CompatibilityLongController(IEntityReader<CrudCompatibilityTests.Item, long> service)
    : RepositoryController<CrudCompatibilityTests.Item, IEntityReader<CrudCompatibilityTests.Item, long>, long>(service)
{
    protected override long GetEntityKey(CrudCompatibilityTests.Item entity) => entity.Id;
    protected override void PrepareForCreate(CrudCompatibilityTests.Item entity) => entity.AuditStamp = "create-stamp";
    protected override void PrepareForUpdate(CrudCompatibilityTests.Item entity) => entity.AuditStamp = "update-stamp";
}

[Route("lookup-only")]
public sealed class CompatibilityLookupController(IRepository<CrudCompatibilityTests.Item, int> repository)
    : RepositoryController<CrudCompatibilityTests.Item, int>(repository)
{
    [HttpGet("{id}")]
    public Task<ActionResult<CrudCompatibilityTests.Item>> Get(int id, CancellationToken ct) => GetByKeyAsync(id, ct);
}

[Route("crud-int")]
public sealed class CompatibilityIntController(IEntityReader<CrudCompatibilityTests.Item, int> service)
    : RepositoryController<CrudCompatibilityTests.Item, IEntityReader<CrudCompatibilityTests.Item, int>, int>(service)
{
    protected override int GetEntityKey(CrudCompatibilityTests.Item entity) => checked((int)entity.Id);
}