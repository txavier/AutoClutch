# AutoClutch for modern .NET

Open `AutoClutch.Core.slnx` in this directory. These .NET 10 projects are separate from the existing .NET Framework solution and its NuGet IDs. The initial package version is `1.0.0-preview.1`.

| Package ID | Initial scope |
|---|---|
| `AutoClutch.AutoCore.Core` | Shared entity lookup contract |
| `AutoClutch.AutoRepo.Core` | Provider-neutral async repository contract |
| `AutoClutch.AutoService.Core` | Service wrapper over the repository contract |
| `AutoClutch.AutoLog.Core` | Structured audit events using `ILogger`; storage and retention are up to the configured provider |
| `AutoClutch.AutoController.Core` | ASP.NET Core lookup helper; consumers define routes and authorization |
| `AutoClutch.ODataApiController.Core` | Read-only ASP.NET Core OData endpoints for keyed lookup and optional collection queries |

Install the packages your application needs. Implement `IRepository<TEntity, TKey>` for the chosen data store and supply it to `RepositoryService<TEntity, TKey>`. Use a key type that can carry all parts of a database key, including a partition key when required. The common contract does not require an ORM, `IQueryable`, or a transaction API.

There are no production database adapters in this preview. These packages are not drop-in replacements for the .NET Framework packages; EF6 tracking, OData writes, and persisted audit history have not been ported.

## OData

Configure `AddOData` with an EDM entity set and map controllers. Name the concrete controller after the entity set (for example, `ProductsController` for `Products`) to use the OData routing conventions. Derive from `ODataApiController<TEntity, TKey>` for keyed reads with `$select`. For collection reads, derive from `ODataCollectionController<TEntity, TKey>` and supply `IODataQuerySource<TEntity>`; the repository interface itself does not require `IQueryable`. Enable the desired query options in the host. The collection controller allows `$select`, `$filter`, `$orderby`, `$skip`, and `$top`, with a page size and `$top` limit of 100. The host is responsible for authorization and must restrict repository lookups and query sources to data the caller may read.

## Build and test

From the repository root:

```sh
dotnet test Core/AutoClutch.Core.slnx -c Release
dotnet pack Core/AutoClutch.Core.slnx -c Release -o <package-directory>
```

The xUnit suite includes service, controller, and logging unit tests and in-process HTTP tests for OData routing and query options. It needs no database. To test the packed binaries, create a temporary `NuGet.Config` with the package output directory and NuGet.org as sources, then run:

```sh
dotnet restore Core/Tests -p:UseLocalPackages=true --configfile <path-to-temporary-NuGet.Config>
dotnet test Core/Tests -c Release -p:UseLocalPackages=true --no-restore
```
