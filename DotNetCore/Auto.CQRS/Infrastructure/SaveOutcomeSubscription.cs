using AutoClutch.CQRS.Core;
using JasperFx.Events.Daemon;
using JasperFx.Events.Projections;
using Marten;
using Marten.Subscriptions;

namespace AutoClutch.CQRS.Infrastructure;

internal sealed record SaveCommittedEvent(Guid OperationId, string Recipient);

internal sealed class SaveOutcomeSubscription : SubscriptionBase
{
    private readonly SaveOutcomePublisher _publisher;

    public SaveOutcomeSubscription(SaveOutcomePublisher publisher)
    {
        _publisher = publisher;
        Name = "AutoClutch.CQRS.SaveOutcomes";
        IncludeType<SaveCommittedEvent>();
    }

    public override async Task<IChangeListener> ProcessEventsAsync(EventRange page, ISubscriptionController controller,
        IDocumentOperations operations, CancellationToken cancellationToken)
    {
        foreach (var change in page.Events)
        {
            if (change.Data is SaveCommittedEvent save)
            {
                await _publisher.PublishAsync(save.Recipient, new SaveOutcomeDisplayView(save.OperationId, SaveOutcome.Saved), cancellationToken);
            }
        }

        return NullChangeListener.Instance;
    }
}
