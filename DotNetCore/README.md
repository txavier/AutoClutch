# AutoClutch for modern .NET

Open `AutoClutch.Core.slnx` in this directory for the .NET 10 builds. The six unified packages use the long-standing AutoClutch IDs at `5.1.0-preview.2`, and the modern-only packages use `1.0.0-preview.3`. Each unified package contains a .NET 10 assembly and a separate .NET Framework assembly, with dependencies grouped by target framework. The Framework assets and dependency ranges are carried forward from the published packages unchanged: `net452` for AutoController and `net45` for the other five. They are not rebuilt from the `net48` solution.

| Package ID | .NET 10 scope |
|---|---|
| `AutoClutch.AutoCore` | Shared entity lookup contract |
| `AutoClutch.AutoRepo` | Provider-neutral async repository contract |
| `AutoClutch.AutoService` | Service wrapper over the repository contract |
| `AutoClutch.AutoLog` | Structured audit events using `ILogger`; storage and retention are up to the configured provider |
| `AutoClutch.AutoController` | ASP.NET Core lookup helper; consumers define routes and authorization |
| `AutoClutch.ODataApiController` | ASP.NET Core OData endpoints for keyed reads, collection queries, and repository-backed writes |

If you used the separate local `.Core` packages, replace those six package references with the IDs above; modern namespaces and assembly names have not changed. Provider and CQRS IDs remain unchanged.

Install the packages your application needs. Supply an `IRepository<TEntity, TKey>` adapter to `RepositoryService<TEntity, TKey>`. The common contract does not require an ORM, `IQueryable`, or a transaction API. These packages are not drop-in replacements for the .NET Framework packages; EF6 lazy-loading proxy switches and the TrackerEnabledDbContext schema are not reused, but soft delete, audit history, and bulk writes are provided by the EF Core repository (see below).

## Database providers

| Package ID | Setup |
|---|---|
| `AutoClutch.AutoRepo.Core.EntityFrameworkCore` | Construct `EfCoreRepository<TEntity, TKey>` with a scoped EF Core `DbContext`. For composite keys, provide a delegate that returns key values in the model's `HasKey` order. Supports soft delete (`ISoftDeletable`), audit history (`ModelBuilder.AddAutoClutchAuditLog()`), and bulk operations (`IBulkRepository`). |
| `AutoClutch.AutoRepo.Core.PostgreSql` | Configure the EF Core context with `UseAutoClutchPostgreSql(connectionString)` and use `EfCoreRepository<TEntity, TKey>`. This package includes the Npgsql EF Core provider. |
| `AutoClutch.AutoRepo.Core.OData` | OData v4 client repository: construct `ODataRepository<TEntity, TKey>` with the service root, entity set name, and a configured `HttpClient`. `Query()` translates LINQ to OData query options; CRUD calls the remote endpoint. See [its README](Auto.Repo.Core.OData/README.md). |
| `AutoClutch.AutoRepo.Core.MongoDB` | Configure the EF Core context with `UseAutoClutchMongoDb(connectionString, databaseName)` and use `EfCoreRepository<TEntity, TKey>`. Map entities to collections using MongoDB's EF Core provider. |
| `AutoClutch.AutoRepo.Core.CosmosDb` | Configure the EF Core context with `UseAutoClutchCosmosDb(connectionString, databaseName)` and use `EfCoreRepository<TEntity, TKey>`. Map the entity's ID and partition key with the Cosmos provider. For hierarchical partition keys, pass the ID and all partition components to the repository in EF primary-key order. |

All adapters support async add, find, update, and delete through the EF Core repository. Update does not insert a missing row or document. The application owns credentials, database and container provisioning, and any required tenant scoping. The EF Core adapter saves immediately on the supplied context, including any other pending changes on that context. Updates copy writable mapped scalar properties, not keys or navigation graphs. Provider-specific functionality outside EF Core's support is not part of the shared repository contract.

- MongoDB: the provider may start a transaction when a save affects multiple root documents; that requires a replica set or sharded deployment. The setup helper does not disable transactions.
- Cosmos DB for NoSQL: configure the document ID and partition key in the EF model. If you supply a composite-key mapper to `EfCoreRepository`, use the model's primary-key order, not a presumed order.

## Generic CRUD and existing applications

`IRepository<TEntity, TKey>` is the single repository contract. Basic repositories only need to implement CRUD; optional methods default to `NotSupportedException` when the repository cannot perform the operation. `RepositoryService<TEntity, TKey>` retains the original entity-returning `AddAsync` and Boolean `UpdateAsync`. Use `AddWithKeyAsync` and `UpdateWithCountAsync` for a generated key or EF save count. `IEntityReader<TEntity, TKey>` is the shared contract for both controllers and services. It exposes both forms under distinct names. Implementations can support lookup only; unsupported query and write methods throw `NotSupportedException`. The lookup-only controller still registers no write routes. `Detach` remains available on the concrete EF repository to recover from a failed insert; inspect any related tracked entries separately.

- Configure the parent filter explicitly for each parent-scoped repository. Missing configuration is an error, not permission to query all rows. The lookup applies the parent restriction and the full mapped key together.
- Pass a host-owned `beginAuditScope` callback if callers send custom audit data, for example through `IRepository.UpdateWithAuditCountAsync`. Its disposable must restore the previous audit context. `IEntityReader.UpdateWithCountAsync` accepts an actor, not an audit payload; `RepositoryService` can map the actor to custom data explicitly. Normal `SaveChangesAsync` interceptors remain active.
- Soft delete: entities implementing `ISoftDeletable` are excluded from `FindAsync`, `Query`, `Query(parent)`, and `ListAsync`, while `QueryIncludingDeleted` and `FindIncludingDeletedAsync` expose deleted rows. `EfCoreRepository` implements `ISoftDeleteRepository<TEntity, TKey>` (`SoftDeleteAsync`, `RestoreAsync`). `ModelBuilder.ApplySoftDeleteQueryFilter<TEntity>()` adds a global EF Core query filter for direct context queries as well.
- Audit history: call `ModelBuilder.AddAutoClutchAuditLog()` on the context to map `AutoClutchAuditLogs`. Repository writes record `Added`, `Modified`, `Deleted`, `SoftDeleted`, and `Restored` entries with property changes, `auditData`, timestamp, and the actor from the optional `actorProvider` constructor argument; `GetAuditHistoryAsync(key)` returns them oldest first. Audit rows are saved in the same relational transaction as the entity write. Audit.NET can be added alongside this with `optionsBuilder.AddAutoClutchAuditInterceptor()` after configuring an Audit.NET data provider; that interceptor produces Audit.NET events independently of the EF audit table.
- Bulk operations: `EfCoreRepository` implements `IBulkRepository<TEntity, TKey>` (`BulkInsertAsync`, `BulkUpdateAsync`, `BulkUpsertAsync`, `BulkDeleteAsync`, `BulkSoftDeleteAsync`, `BulkRestoreAsync`). These materialize one tracked batch and save once, so EF batches the commands and the normal audit and soft-delete rules apply to every entity in the batch. Batch inputs must be detached and keyed batches must contain distinct keys. For extreme throughput, provider-specific set-based commands or bulk extensions can be used as long as audit and soft-delete side effects are handled explicitly; EF's `ExecuteUpdate`/`ExecuteDelete` bypass the change tracker.
- Retrying repository transactions require a relational EF provider. Run all reads and writes inside the callback, use a clean context, and avoid non-repeatable side effects because EF can replay it. The update count is EF's saved-entry count, not a database row count for just the requested entity.
- Use `RepositoryController<TEntity, TService, TKey>` to expose the generic CRUD actions. `RepositoryController<TEntity, TKey>` remains the lookup-only base and does not expose new routes. The host retains authorization, key extraction, audit stamps, DTO mapping, and business-specific overrides. Preserve the application's authorization attributes and exception middleware. Raw provider exceptions and audit payloads are not sent to callers by the base.

`AutoClutch.AutoRepo.Core.EntityFrameworkCore` targets .NET 10 and accepts EF Core 10.0.14 or later compatible patches. Database adapter packages may have a higher minimum; keep a consumer's EF provider and EF dependencies aligned if using those packages.

## OData

Configure `AddOData` with an EDM entity set and map controllers. Name the concrete controller after the entity set (for example `ProductsController` for `Products`) to use the OData routing conventions.
- `ODataApiController<TEntity, TKey>`: keyed reads with `$select`.
- `ODataCollectionController<TEntity, TKey>`: collection reads with `$select`, `$filter`, `$orderby`, `$skip`, and `$top` (page size and `$top` limit 100), over an `IODataQuerySource<TEntity>`.
- `ODataWriteController<TEntity, TKey>`: adds `POST`, `PUT` (replace), `PATCH` (OData `Delta<TEntity>`), and `DELETE` over an `IEntityReader<TEntity, TKey>`. `ODataCrudController<TEntity, TKey>` combines these writes with the collection query (also allowing `$count`).

Writes use the repository contract directly: a reader that supports only lookups leaves the write defaults at `NotSupportedException`, which the controller answers as 405; other failures are recorded on an `IErrorService` (inject one; the controller exposes `ErrorService`) and returned as OData errors without leaking provider exception text. `DELETE {entitySet}({key})?softDelete=true` calls `ISoftDeleteRepository<TEntity, TKey>.SoftDeleteAsync` and answers 405 when the reader does not implement it. Hosts keep authorization, DTO mapping, and auditing; override `PrepareForCreate`/`PrepareForUpdate` to stamp entities. The repository interface itself does not require `IQueryable`; the collection controller's source does. The host is responsible for authorization and must restrict repository lookups and query sources to data the caller may read.

To consume remote OData v4 endpoints from a modern app, use the OData client repository in `AutoClutch.AutoRepo.Core.OData` ([README](Auto.Repo.Core.OData/README.md)).

## Error collection

[AutoClutch.AutoError](Auto.Error/README.md) provides `IErrorService` and `ErrorService`
for recording errors in a list instead of throwing, modelled on Fingerprint's error service.
[AutoClutch.AutoRule](Auto.Rule/README.md) references it and reports rule-engine errors
through it.

## Rule engine

[AutoClutch.AutoRule](Auto.Rule/README.md) provides named rule contracts (`IRule` with
`IsApplies`/`RunRule`), composable engines for SQL-translatable query predicates, validation
messages, calculation modifiers, and first-match strategies, plus the predicate composition helper
that keeps combined expressions translatable. Configuration and evaluation errors are reported
through `IErrorService` (modelled on Fingerprint's error service) instead of exceptions.

## CQRS with PostgreSQL

[AutoClutch.AutoCQRS](Auto.CQRS/README.md) adds source-generated command/query dispatch, atomic SQL and Marten event writes, asynchronous JSON read projections, and authenticated SignalR save outcomes.

## Build and test

From the repository root:

```sh
dotnet test DotNetCore/AutoClutch.Core.slnx -c Release
python -B Packaging/pack.py <package-directory>
```

Use an empty output directory. The pack command needs Python 3.9+, a .NET SDK that supports the solution, and access to nuget.org. It builds the .NET 10 assemblies, verifies the pinned published Framework archives, and packages both asset sets under the existing IDs. It does not publish anything.

The xUnit suite includes service, controller, and logging unit tests, in-process OData HTTP tests (reads, writes, and the OData client repository against an in-process OData endpoint), and provider tests. EF Core CRUD runs against temporary SQLite files. PostgreSQL tests check Npgsql configuration and SQL translation; MongoDB and Cosmos DB tests exercise the real EF provider models and tracked-key lookups. The CQRS integration test runs only when `AUTOCLUTCH_CQRS_TEST_POSTGRES` points to an isolated test database.

To test the packed binaries, use a fresh NuGet package cache and a temporary `NuGet.Config` that maps `AutoClutch.*` to the local feed and other packages to nuget.org:

```sh
dotnet restore DotNetCore/AutoClutch.Core.slnx -p:UseLocalPackages=true --configfile <path-to-temporary-NuGet.Config>
dotnet test DotNetCore/AutoClutch.Core.slnx -c Release -p:UseLocalPackages=true --no-restore
```

On Windows, also run the Framework package-only smoke test. Repeat these commands with `net452` to include `AutoClutch.AutoController`:

```sh
dotnet restore Packaging/FrameworkSmokeTest -p:TargetFramework=net45 --configfile <path-to-temporary-NuGet.Config>
dotnet run --project Packaging/FrameworkSmokeTest -c Release -p:TargetFramework=net45 --no-restore
```
