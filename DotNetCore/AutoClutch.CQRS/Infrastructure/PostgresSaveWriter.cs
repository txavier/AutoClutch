using AutoClutch.CQRS.Core;
using Marten;
using Marten.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace AutoClutch.CQRS.Infrastructure;

public sealed partial class PostgresSaveWriter
{
    private readonly NpgsqlDataSource _source;
    private readonly IDocumentStore _store;
    private readonly IHttpContextAccessor _http;
    private readonly SaveOutcomePublisher _publisher;
    private readonly ILogger<PostgresSaveWriter> _logger;

    internal PostgresSaveWriter(NpgsqlDataSource source, IDocumentStore store, IHttpContextAccessor http,
        SaveOutcomePublisher publisher, ILogger<PostgresSaveWriter> logger)
    {
        _source = source;
        _store = store;
        _http = http;
        _publisher = publisher;
        _logger = logger;
    }

    /// <summary>Executes the application's SQL write and appends its event in one PostgreSQL transaction.</summary>
    /// <remarks>The callback must use the supplied transaction without committing or disposing it.</remarks>
    public async Task<SaveReceiptDisplayView> SaveAsync<TEvent>(Guid operationId, Guid streamId,
        Func<NpgsqlTransaction, CancellationToken, Task<TEvent>> write, CancellationToken cancellationToken = default)
        where TEvent : class
    {
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(streamId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(write);
        var recipient = SaveRecipient.From(_http.HttpContext?.User)
            ?? throw new InvalidOperationException("Saving requires an authenticated request with a unique name identifier.");
        var committing = false;
        var committed = false;
        try
        {
            await using var connection = await _source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var change = await write(transaction, cancellationToken);
            ArgumentNullException.ThrowIfNull(change);
            await using (var session = _store.LightweightSession(SessionOptions.ForTransaction(transaction)))
            {
                session.Events.Append(streamId, change, new SaveCommittedEvent(operationId, recipient));
                await session.SaveChangesAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            committing = true;
            await transaction.CommitAsync(CancellationToken.None);
            committed = true;
        }
        catch (OperationCanceledException) when (!committing && cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (committed)
        {
            CleanupFailed(_logger, operationId, error.GetType().Name);
        }
        catch (Exception error)
        {
            var outcome = committing && !WasRejectedByPostgres(error) ? SaveOutcome.Unknown : SaveOutcome.NotSaved;
            SaveFailed(_logger, operationId, outcome, error.GetType().Name);
            await _publisher.PublishAsync(recipient, new SaveOutcomeDisplayView(operationId, outcome));
            throw new CqrsSaveException(operationId, outcome);
        }

        return new SaveReceiptDisplayView(operationId);
    }

    private static bool WasRejectedByPostgres(Exception error) => error is PostgresException postgres &&
        (postgres.SqlState.StartsWith("23", StringComparison.Ordinal) || postgres.SqlState is "40001" or "40P01");

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "CQRS save {OperationId} ended with {Outcome}: {ErrorType}")]
    private static partial void SaveFailed(ILogger logger, Guid operationId, SaveOutcome outcome, string errorType);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Cleanup failed after CQRS save {OperationId} committed: {ErrorType}")]
    private static partial void CleanupFailed(ILogger logger, Guid operationId, string errorType);
}
