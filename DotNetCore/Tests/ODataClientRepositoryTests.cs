using System.Text.Json;
using AutoClutch.AutoError;
using AutoClutch.Core;
using AutoClutch.ODataApiController.Core;
using AutoClutch.Repo.Core;
using AutoClutch.Repo.Core.OData;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.OData;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OData.ModelBuilder;

namespace AutoClutch.Tests;

public class ODataClientRepositoryTests
{
    [Fact]
    public async Task FindAsyncReturnsEntityOrNullForMissingKey()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var found = await repository.FindAsync(1);
        var missing = await repository.FindAsync(99);

        Assert.NotNull(found);
        Assert.Equal("Pen", found.Name);
        Assert.Null(missing);
        Assert.False(repository.ErrorService.HasErrors);
    }

    [Fact]
    public async Task ListAsyncReturnsEveryEntity()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var items = await repository.ListAsync();

        Assert.Equal(new[] { "Pen", "Saw" }, items.Select(item => item.Name).ToArray());
    }

    [Fact]
    public async Task QueryTranslatesLinqToODataOptionsAndMaterializesEntities()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var items = repository.Query()
            .Where(widget => widget.Price > 1m)
            .OrderByDescending(widget => widget.Name)
            .ToList();

        Assert.True(items.Count == 1, repository.ErrorService.GetAggregateErrorMessage());
        var item = Assert.Single(items);
        Assert.Equal("Saw", item.Name);
    }

    [Fact]
    public async Task QuerySupportsLocalCollectionContainsAsODataIn()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);
        var names = new List<string> { "Pen", "Saw" };

        var items = repository.Query().Where(widget => names.Contains(widget.Name)).ToList();

        Assert.Equal(2, items.Count);
        Assert.False(repository.ErrorService.HasErrors);
    }

    [Fact]
    public void QueryBuildsExpectedODataQueryString()
    {
        var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        var repository = CreateRepository(client);
        var names = new List<string> { "Pen", "Saw" };

        repository.Query()
            .Where(widget => names.Contains(widget.Name) && widget.Price >= 2m)
            .OrderBy(widget => widget.Name)
            .Skip(1)
            .Take(5)
            .ToList();

        var uri = handler.Requests.Single();
        Assert.Contains("Name in ('Pen','Saw')", Uri.UnescapeDataString(uri.Query));
        Assert.Contains("Price ge 2", Uri.UnescapeDataString(uri.Query));
        Assert.Contains("$orderby=Name asc", Uri.UnescapeDataString(uri.Query));
        Assert.Contains("$top=5", uri.Query);
        Assert.Contains("$skip=1", uri.Query);
    }

    [Fact]
    public async Task QuerySupportsContainsStartsWithAndBooleanOperators()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var contains = repository.Query().Where(widget => widget.Name.Contains("a")).ToList();
        var either = repository.Query().Where(widget => widget.Name.StartsWith("P") || widget.Price >= 7m).ToList();
        var negated = repository.Query().Where(widget => !(widget.Price > 1m)).ToList();

        Assert.Equal(new[] { "Saw" }, contains.Select(widget => widget.Name).ToArray());
        Assert.Equal(2, either.Count);
        Assert.Equal(new[] { "Pen" }, negated.Select(widget => widget.Name).ToArray());
    }

    [Fact]
    public async Task QuerySupportsSkipTakeAndThenBy()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var items = repository.Query()
            .OrderBy(widget => widget.Price)
            .ThenByDescending(widget => widget.Name)
            .Skip(1)
            .Take(1)
            .ToList();

        Assert.Equal("Saw", Assert.Single(items).Name);
    }

    [Fact]
    public async Task QuerySupportsCount()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var count = repository.Query().Where(widget => widget.Price > 0m).Count();

        Assert.Equal(2, count);
    }

    [Fact]
    public async Task QueryRejectsUnsupportedOperators()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        Assert.Throws<NotSupportedException>(() => repository.Query().Select(widget => widget.Name).ToList());
        Assert.Throws<NotSupportedException>(() => repository.Query().Select(widget => widget).ToList());
    }

    [Fact]
    public async Task FailedQueryRecordsErrorAndReturnsEmpty()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = new ODataRepository<ODataWidget, int>("http://localhost/odata/", "Missing", client);

        var items = repository.Query().ToList();

        Assert.Empty(items);
        Assert.True(repository.ErrorService.HasErrors);
    }

    [Fact]
    public async Task QuerySupportsStringAndTakeOperators()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var items = repository.Query()
            .Where(widget => widget.Name.StartsWith("P"))
            .Take(1)
            .ToList();

        Assert.Equal("Pen", Assert.Single(items).Name);
    }

    [Fact]
    public async Task AddAsyncReturnsStoredEntityWithGeneratedKey()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var added = await repository.AddAsync(new ODataWidget { Name = "Drill", Price = 12m });

        Assert.True(added.Id > 0);
        Assert.Equal("Drill", added.Name);
        Assert.Contains(store.Widgets, widget => widget.Name == "Drill");
    }

    [Fact]
    public async Task AddWithKeyAsyncUsesKeySelector()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client, widget => widget.Id);

        var key = await repository.AddWithKeyAsync(new ODataWidget { Name = "Drill", Price = 12m });

        Assert.True(key > 0);
    }

    [Fact]
    public async Task AddWithKeyAsyncParsesLocationHeaderWhenNoKeySelector()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var key = await repository.AddWithKeyAsync(new ODataWidget { Name = "Drill", Price = 12m });

        Assert.True(key > 0);
        Assert.False(repository.ErrorService.HasErrors);
    }

    [Fact]
    public async Task UpdateAsyncReturnsFalseForMissingKeyAndUpdatesExisting()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var updated = await repository.UpdateAsync(1, new ODataWidget { Id = 1, Name = "PenMax", Price = 2m });
        var missing = await repository.UpdateAsync(99, new ODataWidget { Id = 99, Name = "Ghost", Price = 0m });

        Assert.True(updated);
        Assert.False(missing);
        Assert.Equal("PenMax", store.Widgets.Single(widget => widget.Id == 1).Name);
    }

    [Fact]
    public async Task DeleteAsyncReturnsTrueForExistingAndFalseForMissing()
    {
        var store = new ODataWidgetStore();
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);

        var deleted = await repository.DeleteAsync(2);
        var missing = await repository.DeleteAsync(99);

        Assert.True(deleted);
        Assert.False(missing);
        Assert.DoesNotContain(store.Widgets, widget => widget.Id == 2);
    }

    [Fact]
    public async Task FailedWriteRecordsErrorAndReturnsInput()
    {
        var store = new ODataWidgetStore { ThrowOnAdd = true };
        await using var app = await StartAsync(store);
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);
        var entity = new ODataWidget { Name = "Broken", Price = 1m };

        var result = await repository.AddAsync(entity);

        Assert.Same(entity, result);
        Assert.True(repository.ErrorService.HasErrors);
        Assert.Contains("500", repository.ErrorService.GetAggregateErrorMessage());
    }

    [Fact]
    public async Task NonMutableParentOperationsRemainNotSupported()
    {
        await using var app = await StartAsync(new ODataWidgetStore());
        using var client = app.GetTestClient();
        IRepository<ODataWidget, int> repository = CreateRepository(client);

        Assert.Throws<NotSupportedException>(() => repository.Query(1));
        await Assert.ThrowsAsync<NotSupportedException>(() => repository.FindInParentAsync(1, 2));
        await Assert.ThrowsAsync<NotSupportedException>(() => repository.ExecuteInTransactionAsync(_ => Task.FromResult(1)));
    }

    [Fact]
    public async Task CancelledFindThrowsOperationCancelled()
    {
        await using var app = await StartAsync(new ODataWidgetStore());
        using var client = app.GetTestClient();
        var repository = CreateRepository(client);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.FindAsync(1, cancellation.Token));
    }

    [Fact]
    public void DefaultErrorServiceIsExposed()
    {
        using var client = new HttpClient();
        var repository = new ODataRepository<ODataWidget, int>(
            "http://localhost/odata", "ODataWidgets", client);

        Assert.False(repository.ErrorService.HasErrors);
        Assert.Equal("http://localhost/odata/", repository.ServiceRoot.AbsoluteUri);
        Assert.Equal("ODataWidgets", repository.EntitySetName);
        Assert.Equal(new Uri("http://localhost/odata/"), repository.ServiceRoot);
    }

    [Fact]
    public async Task InjectedErrorServiceReceivesFailure()
    {
        var errors = new ErrorService();
        using var client = new HttpClient(new FailingHandler());
        var repository = new ODataRepository<ODataWidget, int>(
            new Uri("http://localhost/odata/"), "ODataWidgets", client, errorService: errors);

        var result = await repository.FindAsync(1);

        Assert.Null(result);
        Assert.Same(errors, repository.ErrorService);
        Assert.True(errors.HasErrors);
    }

    [Fact]
    public void KeyFormatterFormatsODataLiterals()
    {
        Assert.Equal("42", ODataKeyFormatter.Format(42));
        Assert.Equal("'O''Brien'", ODataKeyFormatter.Format("O'Brien"));
        Assert.Equal("'a'", ODataKeyFormatter.Format('a'));
        Assert.Equal("true", ODataKeyFormatter.Format(true));
        Assert.Equal("false", ODataKeyFormatter.Format(false));
        var guid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        Assert.Equal("11111111-2222-3333-4444-555555555555", ODataKeyFormatter.Format(guid));
        Assert.Equal("1.5", ODataKeyFormatter.Format(1.5m));
        Assert.Equal("2027-01-02T03:04:05.0000000Z", ODataKeyFormatter.Format(new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
        Assert.Equal("2027-01-02T03:04:05.0000000Z", ODataKeyFormatter.Format(new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero)));
        Assert.Equal("2", ODataKeyFormatter.Format(TestKind.Second));
        Assert.Equal("'fallback'", ODataKeyFormatter.Format(new Unformattable()));
        Assert.Equal("''''", ODataKeyFormatter.Format('\''));
        Assert.Equal("'a%20b%2Fc%3Fd%23e%25f'", ODataKeyFormatter.Format("a b/c?d#e%f"));
        Assert.Throws<ArgumentNullException>(() => ODataKeyFormatter.Format(null!));
    }

    [Theory]
    [InlineData("/")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a//b")]
    [InlineData("../Admin")]
    [InlineData("Products?x=1")]
    [InlineData("Products#fragment")]
    [InlineData("Products\\Admin")]
    [InlineData("Products/%2e%2e")]
    [InlineData("http://evil.example/Products")]
    [InlineData("Products space")]
    [InlineData("Products\tAdmin")]
    public void ConstructorRejectsUnsafeEntitySetNames(string entitySetName)
    {
        using var client = new HttpClient();

        Assert.Throws<ArgumentException>(() =>
            new ODataRepository<ODataWidget, int>("http://localhost/odata/", entitySetName, client));
    }

    [Theory]
    [InlineData("file:///tmp/data")]
    [InlineData("ftp://localhost/odata/")]
    public void ConstructorRejectsNonHttpServiceRoots(string serviceRoot)
    {
        using var client = new HttpClient();

        Assert.Throws<ArgumentException>(() =>
            new ODataRepository<ODataWidget, int>(new Uri(serviceRoot), "ODataWidgets", client));
    }

    [Fact]
    public async Task StringKeysArePercentEncodedInRequestPath()
    {
        var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        var repository = new ODataRepository<ODataWidget, string>(
            "http://localhost/odata/", "ODataWidgets", client);

        await repository.UpdateAsync("a b/c?d#e", new ODataWidget { Name = "Updated" });

        var uri = handler.Requests.Single();
        Assert.Empty(uri.Query);
        Assert.Empty(uri.Fragment);
        Assert.Equal(
            "http://localhost/odata/ODataWidgets('a b/c?d#e')",
            Uri.UnescapeDataString(uri.AbsoluteUri));
    }

    [Fact]
    public async Task AddWithKeyAsyncParsesEscapedLocationHeaderKey()
    {
        using var client = new HttpClient(new LocationHandler(
            "http://localhost/odata/ODataWidgets('O%27%27Brien')"));
        var repository = new ODataRepository<ODataWidget, string>(
            "http://localhost/odata/", "ODataWidgets", client);

        var key = await repository.AddWithKeyAsync(new ODataWidget { Name = "Drill" });

        Assert.Equal("O'Brien", key);
        Assert.False(repository.ErrorService.HasErrors);
    }

    private enum TestKind
    {
        First = 1,
        Second = 2,
    }

    private sealed class Unformattable
    {
        public override string ToString() => "fallback";
    }

    private static ODataRepository<ODataWidget, int> CreateRepository(HttpClient client, Func<ODataWidget, int>? keySelector = null) =>
        new("http://localhost/odata/", "ODataWidgets", client, keySelector);

    private static async Task<WebApplication> StartAsync(ODataWidgetStore store)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var model = new ODataConventionModelBuilder();
        model.EntitySet<ODataWidget>("ODataWidgets");
        builder.Services.AddControllers().AddApplicationPart(typeof(ODataWidgetsController).Assembly)
            .AddOData(options => options.Select().Filter().OrderBy().Count().SetMaxTop(1000)
                .AddRouteComponents("odata", model.GetEdmModel()));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton<IErrorService, ErrorService>();
        builder.Services.AddSingleton<IEntityReader<ODataWidget, int>>(services => services.GetRequiredService<ODataWidgetStore>());
        builder.Services.AddSingleton<IODataQuerySource<ODataWidget>>(services => services.GetRequiredService<ODataWidgetStore>());
        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("{\"error\":\"boom\"}"),
            });
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{\"value\":[]}"),
            });
        }
    }

    private sealed class LocationHandler(string location) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.Created)
            {
                Content = new StringContent("{\"value\":[]}"),
            };
            response.Headers.Location = new Uri(location);
            return Task.FromResult(response);
        }
    }
}

public class ODataWidget
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public decimal Price { get; set; }
}

public class ODataWidgetsController : ODataCrudController<ODataWidget, int>
{
    public ODataWidgetsController(
        IEntityReader<ODataWidget, int> reader,
        IODataQuerySource<ODataWidget> source,
        IErrorService? errorService = null)
        : base(reader, source, errorService)
    {
    }
}

public class ODataWidgetStore : IRepository<ODataWidget, int>, IODataQuerySource<ODataWidget>
{
    private readonly List<ODataWidget> _widgets = [new() { Id = 1, Name = "Pen", Price = 1m }, new() { Id = 2, Name = "Saw", Price = 7m }];

    public bool ThrowOnAdd { get; init; }

    public IEnumerable<ODataWidget> Widgets => _widgets;

    public Task<ODataWidget?> FindAsync(int key, CancellationToken cancellationToken = default) =>
        Task.FromResult(_widgets.SingleOrDefault(widget => widget.Id == key));

    public IQueryable<ODataWidget> Query() => _widgets.AsQueryable();

    public Task<IReadOnlyList<ODataWidget>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ODataWidget>>(_widgets.ToList());

    public Task<ODataWidget> AddAsync(ODataWidget entity, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAdd)
        {
            throw new InvalidOperationException("add failed");
        }

        entity.Id = _widgets.Count == 0 ? 1 : _widgets.Max(widget => widget.Id) + 1;
        _widgets.Add(entity);
        return Task.FromResult(entity);
    }

    public Task<bool> UpdateAsync(int key, ODataWidget entity, CancellationToken cancellationToken = default)
    {
        var existing = _widgets.SingleOrDefault(widget => widget.Id == key);
        if (existing is null)
        {
            return Task.FromResult(false);
        }

        existing.Name = entity.Name;
        existing.Price = entity.Price;
        return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(int key, CancellationToken cancellationToken = default)
    {
        var existing = _widgets.SingleOrDefault(widget => widget.Id == key);
        return Task.FromResult(existing is not null && _widgets.Remove(existing));
    }
}
