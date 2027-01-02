using System.Net;
using System.Text;
using System.Text.Json;
using AutoClutch.AutoError;
using AutoClutch.Core;
using AutoClutch.ODataApiController.Core;
using AutoClutch.Repo.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.OData;
using Microsoft.AspNetCore.OData.Results;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OData.ModelBuilder;

namespace AutoClutch.Tests;

public class ODataWriteTests
{
    [Fact]
    public async Task PostCreatesEntityAndReturnsCreated()
    {
        var store = new WidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();

        using var response = await client.PostAsync(
            "/odata/Widgets",
            new StringContent("{\"name\":\"Hammer\",\"price\":5}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Hammer", json.RootElement.GetProperty("Name").GetString());
        Assert.Contains(store.Widgets, widget => widget.Name == "Hammer" && widget.Price == 5m);
    }

    [Fact]
    public async Task PutUpdatesExistingEntity()
    {
        var store = new WidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();

        using var response = await client.PutAsync(
            "/odata/Widgets(1)",
            new StringContent("{\"id\":1,\"name\":\"Renamed\",\"price\":9}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var widget = Assert.Single(store.Widgets, item => item.Id == 1);
        Assert.Equal("Renamed", widget.Name);
        Assert.Equal(9m, widget.Price);
    }

    [Fact]
    public async Task PutMissingEntityReturnsNotFound()
    {
        var store = new WidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();

        using var response = await client.PutAsync(
            "/odata/Widgets(99)",
            new StringContent("{\"id\":99,\"name\":\"Ghost\",\"price\":1}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task PatchAppliesDeltaToStoredEntity()
    {
        var store = new WidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();

        using var response = await client.PatchAsync(
            "/odata/Widgets(1)",
            new StringContent("{\"name\":\"Patched\"}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var widget = Assert.Single(store.Widgets, item => item.Id == 1);
        Assert.Equal("Patched", widget.Name);
        Assert.Equal(1m, widget.Price);
    }

    [Fact]
    public async Task PatchMissingEntityReturnsNotFound()
    {
        var store = new WidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();

        using var response = await client.PatchAsync(
            "/odata/Widgets(99)",
            new StringContent("{\"name\":\"Patched\"}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteExistingEntityReturnsNoContent()
    {
        var store = new WidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();

        using var response = await client.DeleteAsync("/odata/Widgets(2)");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.DoesNotContain(store.Widgets, widget => widget.Id == 2);
    }

    [Fact]
    public async Task DeleteWithSoftDeleteUsesSoftDeleteRepository()
    {
        var store = new SoftWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();

        using var deleted = await client.DeleteAsync("/odata/Widgets(1)?softDelete=true");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.True(store.IsSoftDeleted(1));

        using var missing = await client.DeleteAsync("/odata/Widgets(1)?softDelete=true");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task DeleteWithSoftDeleteReturnsMethodNotAllowedWhenUnsupported()
    {
        var store = new WidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();

        using var response = await client.DeleteAsync("/odata/Widgets(1)?softDelete=true");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task DeleteMissingEntityReturnsNotFound()
    {
        var store = new WidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();

        using var response = await client.DeleteAsync("/odata/Widgets(99)");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CrudControllerStillServesCollectionQueries()
    {
        var store = new WidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/odata/Widgets?$filter=price%20gt%201&$orderby=name");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = json.RootElement.GetProperty("value").EnumerateArray().ToList();
        Assert.Single(items);
        Assert.Equal("Saw", items[0].GetProperty("Name").GetString());
    }

    [Fact]
    public async Task PostWithNullEntityReturnsBadRequest()
    {
        var store = new WidgetStore();
        var controller = new WidgetsController(store, store);

        var result = await controller.Post(null!, CancellationToken.None);

        Assert.IsType<BadRequestODataResult>(result);
    }

    [Fact]
    public async Task PatchWithNullDeltaReturnsBadRequest()
    {
        var store = new WidgetStore();
        var controller = new WidgetsController(store, store);

        var result = await controller.Patch(1, null!, CancellationToken.None);

        Assert.IsType<BadRequestODataResult>(result);
    }

    [Fact]
    public async Task PostOnLookupOnlyReaderReturnsMethodNotAllowedAndRecordsError()
    {
        var errors = new ErrorService();
        var controller = new LookupOnlyWidgetsController(new LookupOnlyStore(), errors);

        var result = await controller.Post(new Widget { Id = 9, Name = "Nope", Price = 1m }, CancellationToken.None);

        var status = Assert.IsType<Microsoft.AspNetCore.Mvc.ObjectResult>(result);
        Assert.Equal(405, status.StatusCode);
        Assert.True(errors.HasErrors);
    }

    [Fact]
    public async Task PutFailingWithExistingEntityReturnsBadRequestAndRecordsError()
    {
        var errors = new ErrorService();
        var store = new FailingWidgetStore { FailUpdate = true };
        var controller = new WidgetsController(store, store, errors);

        var result = await controller.Put(1, new Widget { Id = 1, Name = "x", Price = 1m }, CancellationToken.None);

        Assert.IsType<BadRequestODataResult>(result);
        Assert.True(errors.HasErrors);
    }

    [Fact]
    public async Task DeleteFailingWithExistingEntityReturnsBadRequestAndRecordsError()
    {
        var errors = new ErrorService();
        var store = new FailingWidgetStore { FailDelete = true };
        var controller = new WidgetsController(store, store, errors);

        var result = await controller.Delete(1, CancellationToken.None);

        Assert.IsType<BadRequestODataResult>(result);
        Assert.True(errors.HasErrors);
    }

    [Fact]
    public async Task UnexpectedRepositoryExceptionReturnsInternalServerErrorWithoutLeakingMessage()
    {
        var errors = new ErrorService();
        var store = new FailingWidgetStore { ThrowOnUpdate = true };
        var controller = new WidgetsController(store, store, errors);

        var result = await controller.Put(1, new Widget { Id = 1, Name = "x", Price = 1m }, CancellationToken.None);

        var status = Assert.IsType<Microsoft.AspNetCore.Mvc.ObjectResult>(result);
        Assert.Equal(500, status.StatusCode);
        Assert.True(errors.HasErrors);
        Assert.Contains("secret detail", errors.GetAggregateErrorMessage());
        var error = Assert.IsType<Microsoft.OData.ODataError>(status.Value);
        Assert.DoesNotContain("secret detail", error.Message);
    }

    [Fact]
    public async Task CancellationIsNotConvertedToAnErrorResponse()
    {
        var store = new WidgetStore();
        var controller = new WidgetsController(store, store);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => controller.Delete(1, cancellation.Token));
    }

    [Fact]
    public async Task PrepareForUpdateIsAppliedBeforePut()
    {
        var store = new WidgetStore();
        var controller = new StampingWidgetsController(store, store);

        await controller.Put(1, new Widget { Id = 1, Name = "Stamped", Price = 3m }, CancellationToken.None);

        Assert.Equal("stamped-by-host", store.Widgets.Single(widget => widget.Id == 1).Name);
    }

    private static async Task<WebApplication> StartAsync(WidgetStore store)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var model = new ODataConventionModelBuilder();
        model.EntitySet<Widget>("Widgets");
        builder.Services.AddControllers().AddApplicationPart(typeof(WidgetsController).Assembly)
            .AddOData(options => options.Select().Filter().OrderBy().SetMaxTop(1000)
                .AddRouteComponents("odata", model.GetEdmModel()));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton<IErrorService, ErrorService>();
        builder.Services.AddSingleton<IEntityReader<Widget, int>>(services => services.GetRequiredService<WidgetStore>());
        builder.Services.AddSingleton<IODataQuerySource<Widget>>(services => services.GetRequiredService<WidgetStore>());
        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }
}

public class Widget
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public decimal Price { get; set; }
}

public class WidgetsController : ODataCrudController<Widget, int>
{
    public WidgetsController(IEntityReader<Widget, int> reader, IODataQuerySource<Widget> source, IErrorService? errorService = null)
        : base(reader, source, errorService)
    {
    }
}

public class StampingWidgetsController : ODataCrudController<Widget, int>
{
    public StampingWidgetsController(IEntityReader<Widget, int> reader, IODataQuerySource<Widget> source)
        : base(reader, source)
    {
    }

    protected override void PrepareForUpdate(Widget entity) => entity.Name = "stamped-by-host";
}

public class LookupOnlyWidgetsController : ODataWriteController<Widget, int>
{
    public LookupOnlyWidgetsController(IEntityReader<Widget, int> reader, IErrorService? errorService = null)
        : base(reader, errorService)
    {
    }
}

public class WidgetStore : IEntityReader<Widget, int>, IODataQuerySource<Widget>
{
    protected readonly List<Widget> Items = [new() { Id = 1, Name = "Pen", Price = 1m }, new() { Id = 2, Name = "Saw", Price = 7m }];

    public IEnumerable<Widget> Widgets => Items;

    public virtual Task<Widget?> FindAsync(int key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Items.SingleOrDefault(widget => widget.Id == key));
    }

    public IQueryable<Widget> Query() => Items.AsQueryable();

    public Task<Widget> AddAsync(Widget entity, CancellationToken cancellationToken = default)
    {
        entity.Id = Items.Count == 0 ? 1 : Items.Max(widget => widget.Id) + 1;
        Items.Add(entity);
        return Task.FromResult(entity);
    }

    public virtual Task<bool> UpdateAsync(int key, Widget entity, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var existing = Items.SingleOrDefault(widget => widget.Id == key);
        if (existing is null)
        {
            return Task.FromResult(false);
        }

        existing.Name = entity.Name;
        existing.Price = entity.Price;
        return Task.FromResult(true);
    }

    public virtual Task<bool> DeleteAsync(int key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var existing = Items.SingleOrDefault(widget => widget.Id == key);
        return Task.FromResult(existing is not null && Items.Remove(existing));
    }
}

public sealed class SoftWidgetStore : WidgetStore, ISoftDeleteRepository<Widget, int>
{
    private readonly HashSet<int> _softDeleted = [];

    public bool IsSoftDeleted(int key) => _softDeleted.Contains(key);

    public Task<bool> SoftDeleteAsync(int key, string? auditData = null, CancellationToken cancellationToken = default)
    {
        if (Widgets.All(widget => widget.Id != key) || !_softDeleted.Add(key))
        {
            return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }

    public Task<bool> RestoreAsync(int key, string? auditData = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(_softDeleted.Remove(key));

    public Task<Widget?> FindIncludingDeletedAsync(int key, CancellationToken cancellationToken = default) =>
        Task.FromResult(Widgets.SingleOrDefault(widget => widget.Id == key));

    public IQueryable<Widget> QueryIncludingDeleted() => Widgets.AsQueryable();
}

public sealed class FailingWidgetStore : WidgetStore
{
    public bool FailUpdate { get; init; }

    public bool FailDelete { get; init; }

    public bool ThrowOnUpdate { get; init; }

    public override Task<bool> UpdateAsync(int key, Widget entity, CancellationToken cancellationToken = default)
    {
        if (ThrowOnUpdate)
        {
            throw new InvalidOperationException("secret detail from provider");
        }

        return FailUpdate ? Task.FromResult(false) : base.UpdateAsync(key, entity, cancellationToken);
    }

    public override Task<bool> DeleteAsync(int key, CancellationToken cancellationToken = default) =>
        FailDelete ? Task.FromResult(false) : base.DeleteAsync(key, cancellationToken);
}

public sealed class LookupOnlyStore : IEntityReader<Widget, int>, IODataQuerySource<Widget>
{
    public Task<Widget?> FindAsync(int key, CancellationToken cancellationToken = default) =>
        Task.FromResult<Widget?>(null);

    public IQueryable<Widget> Query() => Array.Empty<Widget>().AsQueryable();
}
