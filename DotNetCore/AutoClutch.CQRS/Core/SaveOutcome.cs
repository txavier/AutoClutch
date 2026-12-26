namespace AutoClutch.CQRS.Core;

public enum SaveOutcome
{
    Saved,
    NotSaved,
    Unknown
}

public sealed record SaveReceiptDisplayView(Guid OperationId);

public sealed record SaveOutcomeDisplayView(Guid OperationId, SaveOutcome Outcome);

public sealed class CqrsSaveException : Exception
{
    internal CqrsSaveException(Guid operationId, SaveOutcome outcome) : base(
        outcome == SaveOutcome.Unknown ? "The save outcome could not be confirmed." : "The data was not saved.")
    {
        OperationId = operationId;
        Outcome = outcome;
    }

    public Guid OperationId { get; }
    public SaveOutcome Outcome { get; }
}
