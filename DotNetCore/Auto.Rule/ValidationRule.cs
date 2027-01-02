namespace AutoClutch.AutoRule;

/// <summary>A validation failure raised by a rule, suitable for returning to a caller.</summary>
/// <param name="RuleId">The rule that raised the message, so the requirement is traceable.</param>
/// <param name="Description">The message shown to the user.</param>
/// <param name="Property">The field or property the failure belongs to, when applicable.</param>
public sealed record RuleMessage(string RuleId, string Description, string? Property = null);

/// <summary>The outcome of validating a context against a rule set.</summary>
public sealed class ValidationResult
{
    /// <summary>The result when no rule raised a message.</summary>
    public static ValidationResult Valid { get; } = new([]);

    public ValidationResult(IReadOnlyList<RuleMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        Messages = messages;
    }

    /// <summary>Every message raised, in rule registration order.</summary>
    public IReadOnlyList<RuleMessage> Messages { get; }

    /// <summary>Whether no messages were raised.</summary>
    public bool IsValid => Messages.Count == 0;
}

/// <summary>
/// A rule that raises validation messages. <see cref="IRule{TContext, TResult}.IsApplies"/> is
/// <c>true</c> when the rule's violation condition is present for the context; the resulting
/// messages explain the violation.
/// </summary>
public interface IValidationRule<TContext> : IRule<TContext, IReadOnlyList<RuleMessage>>
{
}

/// <summary>Base class for a validation rule.</summary>
public abstract class ValidationRule<TContext>
    : RuleBase<TContext, IReadOnlyList<RuleMessage>>, IValidationRule<TContext>
{
    protected ValidationRule(string ruleId, string description)
        : base(ruleId, description)
    {
    }

    /// <summary>Builds a message stamped with this rule's <see cref="IRule.RuleId"/>.</summary>
    protected RuleMessage Message(string description, string? property = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        return new RuleMessage(RuleId, description, property);
    }
}

/// <summary>
/// Runs the registered validation rules whose <c>IsApplies</c> returns <c>true</c> and aggregates
/// every message they raise. A context no rule applies to is valid.
/// </summary>
/// <remarks>
/// Invalid wiring (a null rule collection or entry) and a rule returning a null message list are
/// recorded on <see cref="ErrorService"/>; the offending rule is skipped rather than throwing.
/// </remarks>
public sealed class ValidationRuleEngine<TContext>
{
    private readonly IReadOnlyList<IValidationRule<TContext>> _rules;
    private readonly RuleEngine<TContext, IReadOnlyList<RuleMessage>> _engine;
    private readonly IErrorService _errorService;

    /// <param name="rules">The rules, in registration order.</param>
    /// <param name="errorService">
    /// Where configuration and evaluation errors are recorded. When omitted the engine creates its
    /// own <see cref="ErrorService"/>, readable through <see cref="ErrorService"/>.
    /// </param>
    public ValidationRuleEngine(
        IEnumerable<IValidationRule<TContext>> rules,
        IErrorService? errorService = null)
    {
        _errorService = errorService ?? new ErrorService();
        _rules = RuleCollection.Accept(rules, _errorService, nameof(ValidationRuleEngine<TContext>));
        _engine = new RuleEngine<TContext, IReadOnlyList<RuleMessage>>(_rules, errorService: _errorService);
    }

    /// <summary>Every registered rule, matching or not, in registration order.</summary>
    public IReadOnlyList<IValidationRule<TContext>> Rules => _rules;

    /// <summary>Where this engine records configuration and evaluation errors.</summary>
    public IErrorService ErrorService => _errorService;

    /// <summary>Whether any registered rule applies to <paramref name="context"/>.</summary>
    public bool HasMatchingRule(TContext context) => _engine.HasMatchingRule(context);

    /// <summary>Validates <paramref name="context"/> and returns the aggregated result.</summary>
    public ValidationResult Validate(TContext context)
    {
        var runs = _engine.RunMatching(context);
        if (runs.Count == 0)
        {
            return ValidationResult.Valid;
        }

        var messages = new List<RuleMessage>();
        foreach (var run in runs)
        {
            if (run.Result is null)
            {
                _errorService.AddError(
                    $"Validation rule '{run.Rule.RuleId}' returned a null message list; its messages were skipped.");
                continue;
            }

            messages.AddRange(run.Result);
        }

        return messages.Count == 0 ? ValidationResult.Valid : new ValidationResult(messages);
    }
}
