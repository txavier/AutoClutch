using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Channels;
using AutoClutch.CQRS.Controllers;
using AutoClutch.CQRS.Core;
using AutoClutch.CQRS.Infrastructure;
using JasperFx;
using JasperFx.Events.Projections;
using Marten;
using Marten.Events.Projections;
using Mediator;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AutoClutch.CQRS.Tests.Integration;

public sealed class CqrsFlowTests
{
    [PostgresFact]
    public async Task Controller_dispatches_commands_and_queries_with_atomic_commit_and_private_notifications()
    {
        var connectionString = Environment.GetEnvironmentVariable("AUTOCLUTCH_CQRS_TEST_POSTGRES")!;
        var schema = $"cqrs_test_{Guid.NewGuid():N}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var setup = dataSource.CreateCommand($"create schema {schema}; create table {schema}.notes (id uuid primary key, text text not null unique deferrable initially deferred)");
        await setup.ExecuteNonQueryAsync(token);
        try
        {
            var builder = WebApplication.CreateBuilder();
            using var logs = new SaveLogCapture();
            builder.Logging.AddProvider(logs);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("test", _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddControllers().AddApplicationPart(typeof(NotesController).Assembly);
            builder.Services.AddSingleton(new NoteSchema(schema));
            builder.Services.AddMediator(options => options.ServiceLifetime = ServiceLifetime.Scoped);
            builder.Services.AddAutoClutchCqrs(connectionString, options =>
            {
                options.AutoCreateSchemaObjects = AutoCreate.CreateOrUpdate;
                options.DatabaseSchemaName = schema;
                options.Events.DatabaseSchemaName = schema;
                options.Projections.Add<NoteProjection>(ProjectionLifecycle.Async);
            });
            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            app.MapSaveOutcomesHub("/outcomes");
            await app.StartAsync(token);

            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var unauthorized = await client.PostAsJsonAsync("/notes", new NoteDTO(Guid.NewGuid(), Guid.NewGuid(), "test", false), token);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
            client.DefaultRequestHeaders.Add("Fixture-User", "writer");
            var outcomes = Channel.CreateUnbounded<SaveOutcomeDisplayView>();
            var otherOutcomes = Channel.CreateUnbounded<SaveOutcomeDisplayView>();
            await using var hub = Connect(client.BaseAddress, "writer", outcomes);
            await using var otherHub = Connect(client.BaseAddress, "other", otherOutcomes);
            await hub.StartAsync(token);
            await otherHub.StartAsync(token);

            var good = new NoteDTO(Guid.NewGuid(), Guid.NewGuid(), "saved", false);
            using var saved = await client.PostAsJsonAsync("/notes", good, token);
            saved.EnsureSuccessStatusCode();
            Assert.Equal(good.OperationId, (await saved.Content.ReadFromJsonAsync<SaveReceiptDisplayView>(token))!.OperationId);
            Assert.Equal(new SaveOutcomeDisplayView(good.OperationId, SaveOutcome.Saved), await outcomes.Reader.ReadAsync(token));
            Assert.Equal("saved", await ReadSqlAsync(dataSource, schema, good.Id, token));
            while (true)
            {
                using var read = await client.GetAsync($"/notes/{good.Id}", token);
                if (read.IsSuccessStatusCode)
                {
                    Assert.Equal(new NoteDisplayView(good.Id, "saved"), await read.Content.ReadFromJsonAsync<NoteDisplayView>(token));
                    break;
                }
                Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
                await Task.Delay(100, token);
            }

            var bad = new NoteDTO(Guid.NewGuid(), Guid.NewGuid(), "rollback", true);
            using var failed = await client.PostAsJsonAsync("/notes", bad, token);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.DoesNotContain("private failure detail", await failed.Content.ReadAsStringAsync(token));
            Assert.Equal(new SaveOutcomeDisplayView(bad.OperationId, SaveOutcome.NotSaved), await outcomes.Reader.ReadAsync(token));
            Assert.Null(await ReadSqlAsync(dataSource, schema, bad.Id, token));
            await using var query = app.Services.GetRequiredService<IDocumentStore>().QuerySession();
            Assert.Empty(await query.Events.FetchStreamAsync(bad.Id, token: token));

            // The deferred constraint rejects COMMIT after both SQL and Marten have staged their writes.
            var duplicate = new NoteDTO(Guid.NewGuid(), Guid.NewGuid(), good.Text, false);
            using var rejectedAtCommit = await client.PostAsJsonAsync("/notes", duplicate, token);
            Assert.Equal(HttpStatusCode.InternalServerError, rejectedAtCommit.StatusCode);
            Assert.Equal(new SaveOutcomeDisplayView(duplicate.OperationId, SaveOutcome.NotSaved), await outcomes.Reader.ReadAsync(token));
            Assert.Null(await ReadSqlAsync(dataSource, schema, duplicate.Id, token));
            Assert.Empty(await query.Events.FetchStreamAsync(duplicate.Id, token: token));
            Assert.Null(await query.LoadAsync<NoteDisplayView>(duplicate.Id, token));
            Assert.False(otherOutcomes.Reader.TryRead(out _));
            Assert.Contains((LogLevel.Information, $"CQRS save {good.OperationId} committed"), logs.Entries);
            Assert.Contains((LogLevel.Error, $"CQRS save {bad.OperationId} ended with NotSaved: InvalidOperationException"), logs.Entries);
            Assert.Contains((LogLevel.Error, $"CQRS save {duplicate.OperationId} ended with NotSaved: PostgresException"), logs.Entries);
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand($"drop schema {schema} cascade");
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private sealed class SaveLogCapture : ILoggerProvider
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CaptureLogger(Entries,
            categoryName.StartsWith("AutoClutch.CQRS.Infrastructure.", StringComparison.Ordinal));

        public void Dispose() { }

        private sealed class CaptureLogger(ConcurrentQueue<(LogLevel, string)> entries, bool capture) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => capture;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (capture)
                {
                    entries.Enqueue((logLevel, formatter(state, exception)));
                }
            }
        }
    }

    private static HubConnection Connect(Uri url, string user, Channel<SaveOutcomeDisplayView> outcomes)
    {
        var hub = new HubConnectionBuilder().WithUrl(new Uri(url, "/outcomes"), options => options.Headers.Add("Fixture-User", user)).Build();
        hub.On<SaveOutcomeDisplayView>("SaveCompleted", outcome => outcomes.Writer.WriteAsync(outcome).AsTask());
        return hub;
    }

    private static async Task<string?> ReadSqlAsync(NpgsqlDataSource source, string schema, Guid id, CancellationToken token)
    {
        await using var sql = source.CreateCommand($"select text from {schema}.notes where id = $1");
        sql.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        return (string?)await sql.ExecuteScalarAsync(token);
    }
}

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AUTOCLUTCH_CQRS_TEST_POSTGRES")))
        {
            Skip = "Set AUTOCLUTCH_CQRS_TEST_POSTGRES to an isolated PostgreSQL test database.";
        }
    }
}

public sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("Fixture-User", out var user))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }
}

public sealed record NoteSchema(string Name);
public sealed record NoteDTO(Guid OperationId, Guid Id, string Text, bool Fail);
public sealed record NoteDisplayView(Guid Id, string Text);
public sealed record NoteSaved(Guid Id, string Text);
public sealed record SaveNote(NoteDTO Note) : ICommand<SaveReceiptDisplayView>;
public sealed record GetNote(Guid Id) : IQuery<NoteDisplayView?>;

public sealed partial class NoteProjection : EventProjection
{
    public NoteDisplayView Create(NoteSaved change) => new(change.Id, change.Text);
}

public sealed class SaveNoteHandler(PostgresSaveWriter writer, NoteSchema schema) : ICommandHandler<SaveNote, SaveReceiptDisplayView>
{
    public async ValueTask<SaveReceiptDisplayView> Handle(SaveNote command, CancellationToken cancellationToken)
    {
        var note = command.Note;
        return await writer.SaveAsync(note.OperationId, note.Id, async (transaction, token) =>
        {
            await using var sql = new NpgsqlCommand($"insert into {schema.Name}.notes values ($1, $2)", transaction.Connection, transaction);
            sql.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = note.Id });
            sql.Parameters.Add(new NpgsqlParameter<string> { TypedValue = note.Text });
            await sql.ExecuteNonQueryAsync(token);
            if (note.Fail)
            {
                throw new InvalidOperationException("private failure detail");
            }

            return new NoteSaved(note.Id, note.Text);
        }, cancellationToken);
    }
}

public sealed class GetNoteHandler(IQuerySession session) : IQueryHandler<GetNote, NoteDisplayView?>
{
    public async ValueTask<NoteDisplayView?> Handle(GetNote query, CancellationToken cancellationToken) =>
        await session.LoadAsync<NoteDisplayView>(query.Id, cancellationToken);
}

[ApiController]
[Route("notes")]
public sealed class NotesController(ISender sender) : CqrsController(sender)
{
    [HttpPost]
    public Task<ActionResult<SaveReceiptDisplayView>> Post(NoteDTO note, CancellationToken cancellationToken) =>
        DispatchSaveAsync(new SaveNote(note), cancellationToken);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<NoteDisplayView>> Get(Guid id, CancellationToken cancellationToken)
    {
        var note = await DispatchAsync(new GetNote(id), cancellationToken);
        return note is null ? NotFound() : note;
    }
}
