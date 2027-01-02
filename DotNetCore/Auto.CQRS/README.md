# AutoClutch.CQRS

AutoClutch.CQRS connects ASP.NET Core commands to a PostgreSQL write model and Marten JSON read models. It captures only writes made through `PostgresSaveWriter`; it does not use logical replication, watch arbitrary SQL tables, or capture writes from other applications. The write tables and Marten event store must be in the **same PostgreSQL database**.

## Host setup

Install `AutoClutch.AutoCQRS` and reference `Mediator.SourceGenerator` 3.0.2 (with `PrivateAssets="all"`) in the ASP.NET Core host. Put `Mediator.Abstractions` in any project that declares commands, queries, or handlers. For Marten convention-based projections, reference `JasperFx.Events.SourceGenerator` 3.38.1 in the project that declares the projections and make each projection class `partial`.

```csharp
using AutoClutch.CQRS.Controllers;
using AutoClutch.CQRS.Infrastructure;
using JasperFx.Events.Projections;

builder.Services.AddControllers();
// Configure your authentication scheme and authorization policies in the host.
builder.Services.AddMediator(options => options.ServiceLifetime = ServiceLifetime.Scoped);
builder.Services.AddAutoClutchCqrs(
    builder.Configuration.GetConnectionString("PostgreSql")
        ?? throw new InvalidOperationException("Missing PostgreSQL connection string."),
    options => options.Projections.Add<NoteProjection>(ProjectionLifecycle.Async));

// After builder.Build() and authentication/authorization middleware:
app.MapControllers();
app.MapSaveOutcomesHub("/hubs/save-outcomes");
```

`AddAutoClutchCqrs` configures the host's default Marten store with GUID stream IDs. Call it once instead of registering a competing default store. It does not create production schemas by default. Apply your write-table migrations and Marten's generated schema changes before serving traffic. In isolated development and tests you can set `options.AutoCreateSchemaObjects = JasperFx.AutoCreate.CreateOrUpdate`. The default daemon mode (`Solo`) assumes a single host instance. For multiple instances, configure Marten `HotCold` and a SignalR scale-out transport so the daemon can reach clients connected to another node.

## Write and read path

See the [CQRS architecture diagram](docs/architecture.md) for the write, projection, notification, and query flows.

1. A concrete `CqrsController` validates the DTO and authorizes the operation or resource, then calls `DispatchSaveAsync` with an `ICommand<SaveReceiptDisplayView>`. The source-generated mediator routes it to the command handler. The UI should use a distinct operation ID for each save intent.
2. The handler calls `PostgresSaveWriter.SaveAsync(operationId, streamId, write, cancellationToken)`. The callback belongs in the application's infrastructure layer: use parameterized SQL on the supplied transaction and return the domain event describing the change. If you use an ORM, it must enlist in that same transaction and use the same connection. Do not open another connection, commit/dispose the supplied transaction, or perform nontransactional side effects in the callback. The writer appends the domain event and save marker to the GUID stream and commits them with the relational write.
3. Register an async Marten projection for the domain event. Query handlers read the projected documents (e.g. `IQuerySession.LoadAsync<TDisplayView>`); controllers route `IQuery<T>` via `DispatchAsync`. The host must scope queries to documents the authenticated user may read. The base controller requires authentication but does not enforce per-resource authorization.

See `../Tests/Auto.CQRS.Tests/Integration/CqrsFlowTests.cs` for a working controller, generated command/query handlers, SQL write, JSON projection, and SignalR client.

## UI notifications and logging

Connect to the authenticated hub before saving and listen for `SaveCompleted`. Match each message's `operationId` to the submitted save. By default, SignalR JSON encodes `outcome` as `0` (Saved), `1` (NotSaved), or `2` (Unknown). Both the hub and writer derive the recipient from the authenticated principal, never the DTO. The host must map a globally unique, stable, non-reassigned user ID to `ClaimTypes.NameIdentifier` (qualify it by tenant or issuer if necessary). The ID is stored in the internal Marten save event, so use an opaque ID, not an email or display name.

- **Saved**: PostgreSQL committed. A Marten daemon subscription sends the notification and logs it through `ILogger`. The receipt returned by HTTP also confirms commit. The success subscription and domain projection run independently; the JSON read model may still be catching up.
- **NotSaved**: the write failed before commit or PostgreSQL explicitly rejected it. The command path logs and sends the failure; no committed event exists. The controller returns HTTP 500 with a safe message and the operation ID. Validation and authorization errors before dispatch remain normal HTTP errors.
- **Unknown**: the connection or another error prevented confirming commit. The command path logs and sends this status; the controller returns HTTP 503. A later `Saved` notification can confirm commit. Do not automatically reissue a non-idempotent command. The operation ID is for correlation, not deduplication. Pre-commit request cancellation propagates without a SignalR message.

SignalR is best-effort, not a durable inbox. A disconnected client can miss a message; retries or replay can repeat a committed outcome. Use the HTTP response and a host-owned reconciliation flow for reconnects and ambiguous commits. A delivery failure is logged separately and never reported as a failed save. Application logs receive the operation ID, outcome, and exception type for failures, not the exception text or SQL parameters.

## Verification

Set `AUTOCLUTCH_CQRS_TEST_POSTGRES` to a connection string for a disposable PostgreSQL database that permits schema creation, and run `dotnet test DotNetCore/AutoClutch.Core.slnx -c Release` from the repository root. The integration test creates and removes an isolated schema; it is skipped when the variable is unset.
