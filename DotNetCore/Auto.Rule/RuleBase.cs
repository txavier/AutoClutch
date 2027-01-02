namespace AutoClutch.AutoRule;

/// <summary>
/// Base class for a context-evaluated rule. Supplies validated <see cref="RuleId"/> and
/// <see cref="Description"/> metadata so every rule has a traceable identity.
/// </summary>
public abstract class RuleBase<TContext, TResult> : IRule<TContext, TResult>
{
    protected RuleBase(string ruleId, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        RuleId = ruleId;
        Description = description;
    }

    public string RuleId { get; }

    public string Description { get; }

    public abstract bool IsApplies(TContext context);

    public abstract TResult RunRule(TContext context);
}

/// <summary>Base class for a rule that judges or transforms a subject under a context.</summary>
public abstract class RuleBase<TContext, TSubject, TResult> : IRule<TContext, TSubject, TResult>
{
    protected RuleBase(string ruleId, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        RuleId = ruleId;
        Description = description;
    }

    public string RuleId { get; }

    public string Description { get; }

    public abstract bool IsApplies(TContext context);

    public abstract TResult RunRule(TSubject subject, TContext context);
}
