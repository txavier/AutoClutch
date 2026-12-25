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

Install the packages your application needs. Supply an `IRepository<TEntity, TKey>` adapter to `RepositoryService<TEntity, TKey>`. The common contract does not require an ORM, `IQueryable`, or a transaction API. These packages are not drop-in replacements for the .NET Framework packages; EF6 tracking, OData writes, and persisted audit history have not been ported.

## Database providers

| Package ID | Setup |
|---|---|
| `AutoClutch.AutoRepo.Core.EntityFrameworkCore` | Construct `EfCoreRepository<TEntity, TKey>` with a scoped EF Core `DbContext`. For composite keys, provide a delegate that returns key values in the model's `HasKey` order. |
| `AutoClutch.AutoRepo.Core.PostgreSql` | Configure the EF Core context with `UseAutoClutchPostgreSql(connectionString)` and use `EfCoreRepository<TEntity, TKey>`. This package includes the Npgsql EF Core provider. |
| `AutoClutch.AutoRepo.Core.MongoDB` | Configure the EF Core context with `UseAutoClutchMongoDb(connectionString, databaseName)` and use `EfCoreRepository<TEntity, TKey>`. Map entities to collections using MongoDB's EF Core provider. |
| `AutoClutch.AutoRepo.Core.CosmosDb` | Configure the EF Core context with `UseAutoClutchCosmosDb(connectionString, databaseName)` and use `EfCoreRepository<TEntity, TKey>`. Map the entity's ID and partition key with the Cosmos provider. For hierarchical partition keys, pass the ID and all partition components to the repository in EF primary-key order. |

All adapters support async add, find, update, and delete through the EF Core repository. Update does not insert a missing row or document. The application owns credentials, database and container provisioning, and any required tenant scoping. The EF Core adapter saves immediately on the supplied context, including any other pending changes on that context. Updates copy writable mapped scalar properties, not keys or navigation graphs. Provider-specific functionality outside EF Core's support is not part of the shared repository contract.

- MongoDB: the provider may start a transaction when a save affects multiple root documents; that requires a replica set or sharded deployment. The setup helper does not disable transactions.
- Cosmos DB for NoSQL: configure the document ID and partition key in the EF model. If you supply a composite-key mapper to `EfCoreRepository`, use the model's primary-key order, not a presumed order.

## OData

Configure `AddOData` with an EDM entity set and map controllers. Name the concrete controller after the entity set (for example, `ProductsController` for `Products`) to use the OData routing conventions. Derive from `ODataApiController<TEntity, TKey>` for keyed reads with `$select`. For collection reads, derive from `ODataCollectionController<TEntity, TKey>` and supply `IODataQuerySource<TEntity>`; the repository interface itself does not require `IQueryable`. Enable the desired query options in the host. The collection controller allows `$select`, `$filter`, `$orderby`, `$skip`, and `$top`, with a page size and `$top` limit of 100. The host is responsible for authorization and must restrict repository lookups and query sources to data the caller may read.

## Build and test

From the repository root:

```sh
dotnet test Core/AutoClutch.Core.slnx -c Release
dotnet pack Core/AutoClutch.Core.slnx -c Release -o <package-directory>
```

The xUnit suite includes service, controller, and logging unit tests, in-process OData HTTP tests, and provider tests. EF Core CRUD runs against temporary SQLite files. PostgreSQL tests check Npgsql configuration and SQL translation; MongoDB and Cosmos DB tests exercise the real EF provider models and tracked-key lookups. No live PostgreSQL, MongoDB, or Cosmos DB server is required. To test the packed binaries, create a temporary `NuGet.Config` with the package output directory and NuGet.org as sources, then run:

```sh
dotnet restore Core/Tests -p:UseLocalPackages=true --configfile <path-to-temporary-NuGet.Config>
dotnet test Core/Tests -c Release -p:UseLocalPackages=true --no-restore
```
