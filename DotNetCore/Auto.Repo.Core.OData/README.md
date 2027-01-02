# AutoClutch.AutoRepo.Core.OData

OData v4 client repository for consuming remote OData endpoints through the AutoClutch repository
contract. `ODataRepository<TEntity, TKey>` implements `IRepository<TEntity, TKey>`: CRUD calls the
endpoint with your `HttpClient`, and `Query()` exposes an `IQueryable<TEntity>` whose LINQ
expressions are translated to OData query options instead of being evaluated in memory.

## Setup

```csharp
services.AddHttpClient("odata", client =>
{
    client.BaseAddress = new Uri("https://api.example.com/");
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
});

services.AddScoped<IRepository<Product, int>>(services => new ODataRepository<Product, int>(
    serviceRoot: "https://api.example.com/odata/",
    entitySetName: "Products",
    httpClient: services.GetRequiredService<IHttpClientFactory>().CreateClient("odata"),
    keySelector: product => product.Id));
```

The host owns authentication, base address, and client lifetime; the repository never creates or
disposes the `HttpClient`. No OData client attributes are required on entity types.

## Queries

```csharp
var query = repository.Query()
    .Where(product => product.Name.StartsWith("P") && product.Price > 10m)
    .OrderBy(product => product.Name)
    .Skip(20)
    .Take(10);

var page = query.ToList();               // synchronous HTTP GET
var count = repository.Query().Count();  // $count=true
var all = await repository.ListAsync();  // asynchronous GET of the entity set
```

Supported LINQ operators: `Where`, `OrderBy`/`OrderByDescending`/`ThenBy`/`ThenByDescending`,
`Take`, `Skip`, `Count`/`LongCount`. Supported filter expressions: comparisons (`==`, `!=`, `>`,
`>=`, `<`, `<=`), `&&`, `||`, `!`, null comparisons, member paths, string
`Contains`/`StartsWith`/`EndsWith`/`ToLower`/`ToUpper`, and local-collection `Contains` (OData
`in`). Anything else, including projections (`Select`) and joins, throws `NotSupportedException`
rather than running client-side. Enumerating `Query()` is synchronous; use `ListAsync` or the
async CRUD methods where async is required. Hosts must allow the query options used (`$filter`,
`$orderby`, `$top`, `$skip`, `$count`) on the server.

## CRUD

| Method | Request |
|---|---|
| `FindAsync(key)` | `GET {entitySet}({key})`; returns `null` on 404 |
| `ListAsync()` | `GET {entitySet}` |
| `AddAsync(entity)` | `POST {entitySet}`; returns the response entity, or the input entity |
| `AddWithKeyAsync(entity)` | `POST {entitySet}`; key from the `keySelector` result, else parsed from the `Location` header |
| `UpdateAsync(key, entity)` | `PATCH {entitySet}({key})`; `false` on 404 |
| `DeleteAsync(key)` | `DELETE {entitySet}({key})`; `false` on 404 |

Keys are formatted per OData v4 (`Products(1)`, `Products('O''Brien')`, GUIDs, dates, numbers).
String keys are OData-quoted and percent-encoded (`Products('a%20b%2Fc')`) so key values cannot
inject path, query, or fragment segments, and escaped `Location` header keys are decoded the same
way. The service root must be `http` or `https`; the entity set name must be a relative path with
no query, fragment, escape, traversal, or whitespace characters. Composite keys are not supported.
Parent-scoped lookups/queries, audit payloads, and transactions are not supported and keep the
repository contract's `NotSupportedException` defaults.

## Errors

Failures other than a 404 are recorded on `ErrorService` (pass an `IErrorService` or read
`repository.ErrorService`); the call returns `null`/`false`/empty/input as documented above rather
than throwing. Check `repository.ErrorService.HasErrors` to distinguish a real empty result from a
failed request. Unsupported LINQ still throws `NotSupportedException`, matching LINQ provider
conventions.

## Notes

The package has no dependency on `Microsoft.OData.Client`; the translator lives in
`ODataQueryExpression` and uses `System.Text.Json` and the supplied `HttpClient`. It targets .NET 10.
