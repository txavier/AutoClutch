namespace AutoClutch.AutoRule;

/// <summary>
/// A rule that modifies a calculation: when the rule applies, it transforms the running value and
/// the next rule in registration order receives the transformed value.
/// </summary>
public interface ICalculationRule<TContext, TValue> : IRule<TContext, TValue, TValue>
{
}

/// <summary>Base class for a rule that transforms a calculated value.</summary>
public abstract class CalculationRule<TContext, TValue>
    : RuleBase<TContext, TValue, TValue>, ICalculationRule<TContext, TValue>
{
    protected CalculationRule(string ruleId, string description)
        : base(ruleId, description)
    {
    }
}

/// <summary>
/// Applies the registered <see cref="ICalculationRule{TContext, TValue}"/> instances that apply to
/// a context, in registration order, threading the value through each one.
/// </summary>
public sealed class CalculationRuleEngine<TContext, TValue>
{
    private readonly IReadOnlyList<ICalculationRule<TContext, TValue>> _rules;
    private readonly IErrorService _errorService;

    /// <param name="rules">The rules, in registration order.</param>
    /// <param name="errorService">
    /// Where configuration and evaluation errors are recorded. When omitted the engine creates its
    /// own <see cref="ErrorService"/>, readable through <see cref="ErrorService"/>.
    /// </param>
    public CalculationRuleEngine(
        IEnumerable<ICalculationRule<TContext, TValue>> rules,
        IErrorService? errorService = null)
    {
        _errorService = errorService ?? new ErrorService();
        _rules = RuleCollection.Accept(rules, _errorService, nameof(CalculationRuleEngine<TContext, TValue>));
    }

    /// <summary>Every registered rule, matching or not, in registration order.</summary>
    public IReadOnlyList<ICalculationRule<TContext, TValue>> Rules => _rules;

    /// <summary>Where this engine records configuration and evaluation errors.</summary>
    public IErrorService ErrorService => _errorService;

    /// <summary>
    /// Returns <paramref name="value"/> transformed by each rule whose <c>IsApplies</c> returns
    /// <c>true</c>, in registration order. With no applicable rule the value is returned unchanged.
    /// </summary>
    public TValue Apply(TContext context, TValue value)
    {
        var current = value;
        foreach (var rule in _rules)
        {
            if (rule.IsApplies(context))
            {
                current = rule.RunRule(current, context);
            }
        }

        return current;
    }
}
