namespace AutoClutch.AutoRule;

/// <summary>One rule that applied and the result it produced.</summary>
/// <typeparam name="TContext">The context the rule was evaluated against.</typeparam>
/// <typeparam name="TResult">What the rule contributed.</typeparam>
public sealed record RuleRun<TContext, TResult>(
    IRule<TContext, TResult> Rule,
    TContext Context,
    TResult Result);

/// <summary>
/// What an evaluation pass observed: the rules that applied, in registration order, with the
/// results they produced.
/// </summary>
public sealed class RuleEvaluation<TContext, TResult>
{
    internal RuleEvaluation(TContext context, IReadOnlyList<RuleRun<TContext, TResult>> runs)
    {
        Context = context;
        Runs = runs;
    }

    /// <summary>The context that was evaluated.</summary>
    public TContext Context { get; }

    /// <summary>Every rule whose <see cref="IRule{TContext, TResult}.IsApplies"/> returned <c>true</c>, in registration order.</summary>
    public IReadOnlyList<RuleRun<TContext, TResult>> Runs { get; }

    /// <summary>Whether at least one rule applied.</summary>
    public bool HasMatch => Runs.Count > 0;

    /// <summary>The first applied rule's result, or <c>default</c> when no rule applied.</summary>
    public TResult? FirstResult => Runs.Count > 0 ? Runs[0].Result : default;
}

/// <summary>
/// Evaluates a registered rule set against a context: selects the rules whose
/// <see cref="IRule{TContext, TResult}.IsApplies"/> returns <c>true</c>, runs them in registration
/// order, and optionally folds their results into one value with a caller-supplied combiner.
/// </summary>
/// <remarks>
/// <para>
/// Rules are immutable once registered: the list is copied at construction, so a caller cannot
/// change engine behaviour after wiring. Invalid input (a null rule collection or null rule entry)
/// is recorded on <see cref="ErrorService"/> and ignored rather than thrown.
/// </para>
/// <para>
/// This is the general engine. <see cref="PredicateRuleEngine{TContext, TEntity}"/>,
/// <see cref="ValidationRuleEngine{TContext}"/>, <see cref="CalculationRuleEngine{TContext, TValue}"/>,
/// and <see cref="StrategyRuleEngine{TContext, TResult}"/> express the common composition semantics
/// on top of it.
/// </para>
/// </remarks>
public class RuleEngine<TContext, TResult>
{
    private readonly IReadOnlyList<IRule<TContext, TResult>> _rules;
    private readonly Func<IReadOnlyList<RuleRun<TContext, TResult>>, TResult>? _combine;
    private readonly IErrorService _errorService;

    /// <param name="rules">The rules, in the order they should be evaluated.</param>
    /// <param name="combine">
    /// Optional fold from the applied rules' results to one result, used by
    /// <see cref="EvaluateCombined"/>. May be omitted when only <see cref="Evaluate"/> is called.
    /// </param>
    /// <param name="errorService">
    /// Where configuration and evaluation errors are recorded. When omitted the engine creates its
    /// own <see cref="ErrorService"/>, readable through <see cref="ErrorService"/>.
    /// </param>
    public RuleEngine(
        IEnumerable<IRule<TContext, TResult>> rules,
        Func<IReadOnlyList<RuleRun<TContext, TResult>>, TResult>? combine = null,
        IErrorService? errorService = null)
    {
        _errorService = errorService ?? new ErrorService();
        _combine = combine;
        _rules = RuleCollection.Accept(rules, _errorService, nameof(RuleEngine<TContext, TResult>));
    }

    /// <summary>Every registered rule, matching or not, in registration order.</summary>
    public IReadOnlyList<IRule<TContext, TResult>> Rules => _rules;

    /// <summary>Where this engine records configuration and evaluation errors.</summary>
    public IErrorService ErrorService => _errorService;

    /// <summary>Whether any registered rule applies to <paramref name="context"/>.</summary>
    public bool HasMatchingRule(TContext context)
    {
        foreach (var rule in _rules)
        {
            if (rule.IsApplies(context))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Runs every rule whose <see cref="IRule{TContext, TResult}.IsApplies"/> returns <c>true</c>,
    /// in registration order. A rule whose <c>IsApplies</c> returns <c>false</c> is not run.
    /// </summary>
    public IReadOnlyList<RuleRun<TContext, TResult>> RunMatching(TContext context)
    {
        var runs = new List<RuleRun<TContext, TResult>>();
        foreach (var rule in _rules)
        {
            if (!rule.IsApplies(context))
            {
                continue;
            }

            runs.Add(new RuleRun<TContext, TResult>(rule, context, rule.RunRule(context)));
        }

        return runs;
    }

    /// <summary>Runs the matching rules and reports each rule's result alongside the context.</summary>
    public RuleEvaluation<TContext, TResult> Evaluate(TContext context) =>
        new(context, RunMatching(context));

    /// <summary>
    /// Runs the matching rules and folds their results with the combiner supplied at construction.
    /// Without a combiner the failure is recorded on <see cref="ErrorService"/> and
    /// <c>default</c> is returned.
    /// </summary>
    public TResult EvaluateCombined(TContext context)
    {
        if (_combine is null)
        {
            _errorService.AddError(
                "RuleEngine has no combiner delegate, so EvaluateCombined cannot combine results. Construct the engine with a combiner or call Evaluate instead.");
            return default!;
        }

        return _combine(RunMatching(context));
    }
}
