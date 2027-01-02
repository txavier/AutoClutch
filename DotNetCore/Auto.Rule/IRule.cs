namespace AutoClutch.AutoRule;

/// <summary>
/// Identity metadata every rule carries, so a requirement maps to exactly one type and a decision
/// in a log line can be traced back to the rule behind it.
/// </summary>
/// <remarks>
/// Layered rather than one interface because rule families differ in what they run against: some
/// evaluate a context alone (<see cref="IRule{TContext, TResult}"/>), some judge or transform a
/// subject under a context (<see cref="IRule{TContext, TSubject, TResult}"/>). Whatever the family,
/// every rule exposes <c>IsApplies</c> (does this rule take part?) and <c>RunRule</c> (what does it
/// contribute?). A rule that needs no context uses <see cref="NoRuleContext"/>.
/// </remarks>
public interface IRule
{
    /// <summary>Stable identifier (for example "PS-Q1"). Never reuse an id for a different rule.</summary>
    string RuleId { get; }

    /// <summary>
    /// The requirement in plain words, so the intent survives independently of the code that
    /// implements it.
    /// </summary>
    string Description { get; }
}

/// <summary>
/// A rule that reads only its context and produces a result, such as a SQL-translatable predicate
/// fragment, a validation message, or an authorization verdict.
/// </summary>
/// <typeparam name="TContext">
/// What the caller is asking for. Use <see cref="NoRuleContext"/> when nothing is needed.
/// </typeparam>
/// <typeparam name="TResult">What the rule contributes.</typeparam>
public interface IRule<in TContext, out TResult> : IRule
{
    /// <summary>
    /// Whether this rule takes part for <paramref name="context"/>. A rule that is registered but
    /// cannot be evaluated yet returns <c>false</c>, so the gap stays visible rather than the rule
    /// being absent from the codebase.
    /// </summary>
    bool IsApplies(TContext context);

    /// <summary>
    /// This rule's contribution. The engines in this library call it only when
    /// <see cref="IsApplies"/> returned <c>true</c>.
    /// </summary>
    TResult RunRule(TContext context);
}

/// <summary>
/// A rule that judges or transforms a subject under a context, such as recalculating a value
/// because a rule modifies the calculation.
/// </summary>
/// <typeparam name="TContext">The ambient inputs shared by every subject in a pass.</typeparam>
/// <typeparam name="TSubject">What the rule judges or transforms.</typeparam>
/// <typeparam name="TResult">The rule's verdict or transformed value.</typeparam>
public interface IRule<in TContext, in TSubject, out TResult> : IRule
{
    /// <summary>
    /// Whether this rule takes part for <paramref name="context"/>. A rule that is registered but
    /// cannot be evaluated yet returns <c>false</c>, so the gap stays visible rather than the rule
    /// being absent from the codebase.
    /// </summary>
    bool IsApplies(TContext context);

    /// <summary>
    /// Judges or transforms <paramref name="subject"/>. The engines in this library call it only
    /// when <see cref="IsApplies"/> returned <c>true</c>.
    /// </summary>
    TResult RunRule(TSubject subject, TContext context);
}

/// <summary>
/// Context for a rule that needs none, such as a source-eligibility rule that depends only on the
/// subject. A marker rather than <c>object</c> so a call site cannot pass an unrelated value.
/// </summary>
public readonly record struct NoRuleContext;
