using System.Net;
using System.Text.Json;
using AutoClutch.Core;
using AutoClutch.ODataApiController.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.OData;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OData.ModelBuilder;

namespace AutoClutch.Tests;

public class ODataTests
{
    [Fact]
    public async Task KeyLookupAppliesSelectAndWritesODataPayload()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/odata/Products(1)?$select=Name");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.TryGetProperty("@odata.context", out _));
        Assert.Equal("Pen", json.RootElement.GetProperty("Name").GetString());
        Assert.False(json.RootElement.TryGetProperty("Id", out _));
    }

    [Fact]
    public async Task MissingKeyReturnsNotFound()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/odata/Products(99)");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CollectionAppliesFilterAndTop()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/odata/Products?$filter=Id%20gt%201&$orderby=Id&$top=1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var item = Assert.Single(json.RootElement.GetProperty("value").EnumerateArray());
        Assert.Equal("Pencil", item.GetProperty("Name").GetString());
    }

    [Fact]
    public async Task CollectionRejectsTopAboveLimit()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/odata/Products?$top=101");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task KeyLookupForwardsCancellationToReader()
    {
        var store = new ProductStore();
        var controller = new ProductsController(store, store);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.Get(1, cancellation.Token));
    }

    private static async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var model = new ODataConventionModelBuilder();
        model.EntitySet<Product>("Products");
        builder.Services.AddControllers().AddApplicationPart(typeof(ProductsController).Assembly)
            .AddOData(options => options.Select().Filter().OrderBy().SetMaxTop(1000)
                .AddRouteComponents("odata", model.GetEdmModel()));
        builder.Services.AddSingleton<ProductStore>();
        builder.Services.AddSingleton<IEntityReader<Product, int>>(services => services.GetRequiredService<ProductStore>());
        builder.Services.AddSingleton<IODataQuerySource<Product>>(services => services.GetRequiredService<ProductStore>());
        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }
}

public sealed record Product(int Id, string Name);

public sealed class ProductsController(IEntityReader<Product, int> reader, IODataQuerySource<Product> source)
    : ODataCollectionController<Product, int>(reader, source);

internal sealed class ProductStore : IEntityReader<Product, int>, IODataQuerySource<Product>
{
    private readonly Product[] _products = [new(1, "Pen"), new(2, "Pencil"), new(3, "Notebook")];

    public Task<Product?> FindAsync(int key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_products.SingleOrDefault(product => product.Id == key));
    }

    public IQueryable<Product> Query() => _products.AsQueryable();
}
