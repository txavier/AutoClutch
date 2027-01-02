using System.Linq.Expressions;

namespace AutoClutch.AutoRule;

/// <summary>How a <see cref="PredicateRuleEngine{TContext, TEntity}"/> combines matching predicates.</summary>
public enum PredicateCombinator
{
    /// <summary>Every matching rule must hold (logical AND).</summary>
    And,

    /// <summary>At least one matching rule must hold (logical OR).</summary>
    Or,
}

/// <summary>
/// A rule that contributes one condition narrowing a query, stated as a SQL-translatable predicate
/// because paged lists are filtered in the database — a rule evaluated in memory would force the
/// whole table to be materialised.
/// </summary>
/// <remarks>
/// <see cref="IRule{TContext, TResult}.IsApplies"/> is where a conditional rule's conditionality
/// lives rather than in an <c>if</c> inside the query builder: a search filter only applies when a
/// search was supplied, a tab split only when a tab asked for it.
/// <see cref="IRule{TContext, TResult}.RunRule"/> is only called when <c>IsApplies</c> returned
/// <c>true</c>.
/// </remarks>
public interface IPredicateRule<TContext, TEntity> : IRule<TContext, Expression<Func<TEntity, bool>>>
{
    /// <summary>
    /// Whether this rule bounds which rows a request asks for, as opposed to a visibility rule that
    /// applies to every request regardless. When the engine is configured to require a scoping rule,
    /// it refuses to compose a predicate unless at least one matching rule reports <c>true</c>, so a
    /// rule set that scopes nothing cannot silently return the whole table.
    /// </summary>
    bool Scopes { get; }
}

/// <summary>Base class for a rule that contributes a query predicate.</summary>
public abstract class PredicateRule<TContext, TEntity>
    : RuleBase<TContext, Expression<Func<TEntity, bool>>>, IPredicateRule<TContext, TEntity>
{
    protected PredicateRule(string ruleId, string description)
        : base(ruleId, description)
    {
    }

    /// <inheritdoc />
    public virtual bool Scopes => true;
}

/// <summary>
/// Composes the matching <see cref="IPredicateRule{TContext, TEntity}"/> instances into one
/// SQL-translatable predicate.
/// </summary>
/// <remarks>
/// <para>
/// Wiring and evaluation errors are recorded on <see cref="ErrorService"/> rather than thrown. When
/// the engine cannot safely compose a predicate — no rules registered, no matching rule when
/// <c>requireMatch</c> is set, no matching scoping rule when <c>requireScopingRule</c> is set, or a
/// rule returning a null predicate — it fails closed by returning <c>x =&gt; false</c>, which
/// matches no rows, instead of leaving the query unfiltered.
/// </para>
/// <para>
/// When <c>requireMatch</c> is unset, a context no rule applies to returns <c>x =&gt; true</c> and
/// records no error, because "no filter asked for" is a normal request.
/// </para>
/// </remarks>
public sealed class PredicateRuleEngine<TContext, TEntity>
{
    private readonly IReadOnlyList<IPredicateRule<TContext, TEntity>> _rules;
    private readonly PredicateCombinator _combinator;
    private readonly bool _requireMatch;
    private readonly bool _requireScopingRule;
    private readonly IErrorService _errorService;

    /// <param name="rules">The rules, in registration order.</param>
    /// <param name="combinator">How matching predicates are combined. Defaults to AND.</param>
    /// <param name="requireMatch">
    /// When <c>true</c>, a context no rule applies to records an error and matches no rows instead
    /// of returning the admit-everything predicate <c>x =&gt; true</c>. Use it when the rule set
    /// defines a required scope; leave it <c>false</c> when "no filter asked for" is a normal
    /// request.
    /// </param>
    /// <param name="requireScopingRule">
    /// When <c>true</c>, a context whose matching rules all report
    /// <see cref="IPredicateRule{TContext, TEntity}.Scopes"/> as <c>false</c> records an error and
    /// matches no rows, so a rule set that scopes nothing cannot silently return the whole table.
    /// </param>
    /// <param name="errorService">
    /// Where configuration and evaluation errors are recorded. When omitted the engine creates its
    /// own <see cref="ErrorService"/>, readable through <see cref="ErrorService"/>.
    /// </param>
    public PredicateRuleEngine(
        IEnumerable<IPredicateRule<TContext, TEntity>> rules,
        PredicateCombinator combinator = PredicateCombinator.And,
        bool requireMatch = false,
        bool requireScopingRule = false,
        IErrorService? errorService = null)
    {
        _errorService = errorService ?? new ErrorService();
        _rules = RuleCollection.Accept(rules, _errorService, nameof(PredicateRuleEngine<TContext, TEntity>));
        _combinator = combinator;
        _requireMatch = requireMatch;
        _requireScopingRule = requireScopingRule;

        if (_rules.Count == 0)
        {
            _errorService.AddError(
                "PredicateRuleEngine has no registered rules, so BuildPredicate will match no rows rather than leave the query unfiltered.");
        }
    }

    /// <summary>Every registered rule, matching or not, in registration order.</summary>
    public IReadOnlyList<IPredicateRule<TContext, TEntity>> Rules => _rules;

    /// <summary>Where this engine records configuration and evaluation errors.</summary>
    public IErrorService ErrorService => _errorService;

    /// <summary>The rules whose <see cref="IRule{TContext, TResult}.IsApplies"/> returns <c>true</c>, in registration order.</summary>
    public IReadOnlyList<IPredicateRule<TContext, TEntity>> MatchingRules(TContext context)
    {
        var matched = new List<IPredicateRule<TContext, TEntity>>();
        foreach (var rule in _rules)
        {
            if (rule.IsApplies(context))
            {
                matched.Add(rule);
            }
        }

        return matched;
    }

    /// <summary>Whether any registered rule applies to <paramref name="context"/>.</summary>
    public bool HasMatchingRule(TContext context) => MatchingRules(context).Count > 0;

    /// <summary>
    /// Runs the matching rules and combines their predicates into one expression that EF Core can
    /// translate to SQL. Any condition the engine cannot safely compose records an error on
    /// <see cref="ErrorService"/> and returns the fail-closed predicate <c>x =&gt; false</c>.
    /// </summary>
    public Expression<Func<TEntity, bool>> BuildPredicate(TContext context)
    {
        Expression<Func<TEntity, bool>> matchNothing = _ => false;

        if (_rules.Count == 0)
        {
            return matchNothing;
        }

        var matched = MatchingRules(context);
        if (matched.Count == 0)
        {
            if (_requireMatch)
            {
                _errorService.AddError(
                    "No predicate rule matched, so the query was limited to no rows instead of being left unfiltered.");
                return matchNothing;
            }

            return _ => true;
        }

        if (_requireScopingRule && !matched.Any(r => r.Scopes))
        {
            _errorService.AddError(
                "No matching predicate rule scopes the query, so the query was limited to no rows instead of being left unfiltered.");
            return matchNothing;
        }

        var predicate = RunRule(matched[0], context);
        if (predicate is null)
        {
            return matchNothing;
        }

        for (var index = 1; index < matched.Count; index++)
        {
            var next = RunRule(matched[index], context);
            if (next is null)
            {
                return matchNothing;
            }

            predicate = _combinator == PredicateCombinator.And
                ? PredicateComposer.And(predicate, next)
                : PredicateComposer.Or(predicate, next);
        }

        return predicate;
    }

    private Expression<Func<TEntity, bool>>? RunRule(IPredicateRule<TContext, TEntity> rule, TContext context)
    {
        var predicate = rule.RunRule(context);
        if (predicate is null)
        {
            _errorService.AddError(
                $"Predicate rule '{rule.RuleId}' returned a null predicate, so the query was limited to no rows.");
        }

        return predicate;
    }
}
