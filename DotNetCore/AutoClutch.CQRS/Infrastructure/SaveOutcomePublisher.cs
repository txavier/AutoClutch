using AutoClutch.CQRS.Controllers;
using AutoClutch.CQRS.Core;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace AutoClutch.CQRS.Infrastructure;

internal sealed partial class SaveOutcomePublisher(IHubContext<SaveOutcomesHub, ISaveOutcomeClient> hub, ILogger<SaveOutcomePublisher> logger)
{
    internal async Task PublishAsync(string recipient, SaveOutcomeDisplayView outcome, CancellationToken cancellationToken = default)
    {
        if (outcome.Outcome == SaveOutcome.Saved)
        {
            SaveCommitted(outcome.OperationId);
        }

        try
        {
            await hub.Clients.Group(SaveRecipient.Group(recipient)).SaveCompleted(outcome)
                .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            NotificationFailed(outcome.OperationId, outcome.Outcome, error.GetType().Name);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "CQRS save {OperationId} committed")]
    private partial void SaveCommitted(Guid operationId);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Could not deliver CQRS save {OperationId} outcome {Outcome}: {ErrorType}")]
    private partial void NotificationFailed(Guid operationId, SaveOutcome outcome, string errorType);
}
