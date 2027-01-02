using System.Diagnostics.CodeAnalysis;

namespace AutoClutch.AutoRule;

/// <summary>
/// First-match-wins rule evaluation, for strategy rules such as authorization roles and status
/// transitions: rules are tested in registration order and the first one whose <c>IsApplies</c>
/// returns <c>true</c> decides the result; later rules are not run.
/// </summary>
/// <remarks>
/// Invalid wiring and a context no rule matches are recorded on <see cref="ErrorService"/> rather
/// than thrown. <see cref="Evaluate"/> then returns <c>default</c>; callers check
/// <see cref="IErrorService.HasErrors"/> to tell a real result from a failure.
/// </remarks>
public sealed class StrategyRuleEngine<TContext, TResult>
{
    private readonly IReadOnlyList<IRule<TContext, TResult>> _rules;
    private readonly IRule<TContext, TResult>? _fallback;
    private readonly IErrorService _errorService;

    /// <param name="rules">The rules, in priority order.</param>
    /// <param name="fallback">An optional rule run when no registered rule applies.</param>
    /// <param name="errorService">
    /// Where configuration and evaluation errors are recorded. When omitted the engine creates its
    /// own <see cref="ErrorService"/>, readable through <see cref="ErrorService"/>.
    /// </param>
    public StrategyRuleEngine(
        IEnumerable<IRule<TContext, TResult>> rules,
        IRule<TContext, TResult>? fallback = null,
        IErrorService? errorService = null)
    {
        _errorService = errorService ?? new ErrorService();
        _rules = RuleCollection.Accept(rules, _errorService, nameof(StrategyRuleEngine<TContext, TResult>));
        _fallback = fallback;

        if (_rules.Count == 0 && _fallback is null)
        {
            _errorService.AddError(
                "StrategyRuleEngine has no rules and no fallback rule, so it cannot produce a result.");
        }
    }

    /// <summary>Every registered rule, in priority order.</summary>
    public IReadOnlyList<IRule<TContext, TResult>> Rules => _rules;

    /// <summary>The fallback rule run when no registered rule applies, if supplied.</summary>
    public IRule<TContext, TResult>? FallbackRule => _fallback;

    /// <summary>Where this engine records configuration and evaluation errors.</summary>
    public IErrorService ErrorService => _errorService;

    /// <summary>
    /// Returns the first matching rule's result, or the fallback rule's result when no registered
    /// rule applies. When neither exists the failure is recorded on <see cref="ErrorService"/> and
    /// <c>default</c> is returned.
    /// </summary>
    public TResult Evaluate(TContext context)
    {
        foreach (var rule in _rules)
        {
            if (rule.IsApplies(context))
            {
                return rule.RunRule(context);
            }
        }

        if (_fallback is not null)
        {
            return _fallback.RunRule(context);
        }

        _errorService.AddError("No strategy rule matched and no fallback rule is configured.");
        return default!;
    }

    /// <summary>
    /// Attempts first-match evaluation. Returns <c>false</c> when no rule applies and no fallback
    /// was supplied; <paramref name="result"/> is then <c>default</c>. This probe records no error.
    /// </summary>
    public bool TryEvaluate(TContext context, [MaybeNullWhen(false)] out TResult result)
    {
        foreach (var rule in _rules)
        {
            if (rule.IsApplies(context))
            {
                result = rule.RunRule(context);
                return true;
            }
        }

        if (_fallback is not null)
        {
            result = _fallback.RunRule(context);
            return true;
        }

        result = default;
        return false;
    }
}
