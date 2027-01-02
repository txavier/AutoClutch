# AutoClutch.AutoRule

AutoClutch.AutoRule is a small rule engine foundation for systems an AI or a developer builds from
requirements. Every condition is a named rule object instead of an `if` buried in a query builder or
service method, so a requirement maps to exactly one type and a decision can be traced back to the
rule behind it.

## Core contract

Every rule carries a stable `RuleId` and a plain-language `Description` (`IRule`), and every rule
answers two questions:

- `IsApplies(context)` — does this rule take part for this request?
- `RunRule(context)` — what does it contribute? Called only when `IsApplies` returned `true`.

| Interface | Use it for |
|---|---|
| `IRule<TContext, TResult>` | A rule that reads its context and returns a result: predicate fragment, validation messages, authorization verdict. |
| `IRule<TContext, TSubject, TResult>` | A rule that judges or transforms a subject under a context, such as a calculation modifier. |
| `IPredicateRule<TContext, TEntity>` | A query rule contributing a SQL-translatable `Expression<Func<TEntity, bool>>`; carries `Scopes` so the engine can refuse a rule set that filters nothing. |
| `IValidationRule<TContext>` | A rule raising `RuleMessage` values when its violation condition is present. |
| `ICalculationRule<TContext, TValue>` | A rule that transforms the running value of a calculation. |
| `IErrorService` / `ErrorService` | From the referenced `AutoClutch.AutoError` package. Collects configuration and evaluation errors so callers inspect a list instead of catching exceptions. Same shape as Fingerprint's error service (`AddError`, `AddErrors`, `GetErrorList`, `GetAggregateErrorMessage`), plus `HasErrors` and `Clear`. |

`RuleBase<TContext, TResult>` and `RuleBase<TContext, TSubject, TResult>` supply validated metadata;
`PredicateRule`, `ValidationRule`, and `CalculationRule` are the family base classes. Use
`NoRuleContext` when a rule needs no context.

## Engines

| Engine | Semantics |
|---|---|
| `RuleEngine<TContext, TResult>` | General engine: `Evaluate` returns every applied rule with its result; `EvaluateCombined` folds results with a supplied combiner. |
| `PredicateRuleEngine<TContext, TEntity>` | Combines matching predicates with AND (default) or OR into one EF Core-translatable expression. |
| `ValidationRuleEngine<TContext>` | Aggregates the messages raised by matching rules into a `ValidationResult`. |
| `CalculationRuleEngine<TContext, TValue>` | Threads a value through each matching rule in registration order. |
| `StrategyRuleEngine<TContext, TResult>` | First matching rule wins, for authorization and status strategies, with an optional fallback rule. |

## Errors

Engines do not throw for wiring or rule-evaluation problems. `IErrorService` lives in the
[AutoClutch.AutoError](../Auto.Error/README.md) package, which this package references.
Each engine takes an optional `IErrorService` (creating its own `ErrorService` when omitted, exposed
as `engine.ErrorService`) and records the problem there:

- A null rule collection or null rule entry is recorded and skipped.
- A predicate engine with no rules, a `requireMatch` context no rule applies to, a
  `requireScopingRule` context with no matching scoping rule, or a rule returning a null predicate
  records an error and fails closed with `x => false` (matches no rows).
- A validation rule returning a null message list is recorded and skipped; other rules still run.
- A strategy engine with no matching rule and no fallback records an error and returns `default`;
  `TryEvaluate` returns `false` without recording anything.
- `RuleEngine.EvaluateCombined` without a combiner records an error and returns `default`.

Check `engine.ErrorService.HasErrors` (or `GetErrorList()` / `GetAggregateErrorMessage()`) after
the call. When an engine is a singleton, inject a request-scoped `IErrorService` so concurrent
requests do not share its error list. Direct argument-null guards on `PredicateComposer` and rule
metadata validation in `RuleBase` still throw, because those are programmer contract violations
rather than rule outcomes.

`PredicateComposer.And/Or/Not` rebase expression parameters so composed predicates stay
translatable to SQL.

## Examples

Query fragment (AND-ed, SQL-translatable):

```csharp
public sealed class UpcomingVisitRule : PredicateRule<QueueContext, Visit>
{
    public UpcomingVisitRule() : base("Q-1", "Only visits on or after the target date.") { }

    public override bool IsApplies(QueueContext context) => !context.OnHold;

    public override Expression<Func<Visit, bool>> RunRule(QueueContext context) =>
        visit => visit.VisitDate >= context.TargetDate;
}

var engine = new PredicateRuleEngine<QueueContext, Visit>(
    [new UpcomingVisitRule(), new HoldTabIsolationRule()],
    requireScopingRule: true);

var predicate = engine.BuildPredicate(context);
var rows = db.Visits.Where(predicate).ToList();
```

Validation message:

```csharp
public sealed class RetainageReleaseRule : ValidationRule<ContractContext>
{
    public RetainageReleaseRule()
        : base("V-1", "A closing contract needs a final payment with its payment-out date.") { }

    public override bool IsApplies(ContractContext context) => context.StatusId == 6;

    public override IReadOnlyList<RuleMessage> RunRule(ContractContext context) =>
        [Message("The contract has no final payment with a payment-out date.", "payments")];
}

ValidationResult result = new ValidationRuleEngine<ContractContext>([new RetainageReleaseRule()])
    .Validate(context);
```

Calculation modifier:

```csharp
var total = new CalculationRuleEngine<OrderContext, decimal>([new WholesaleDiscountRule()])
    .Apply(context, 100m);
```

Strategy (first match wins):

```csharp
var engine = new StrategyRuleEngine<AuthorizationContext, string>(
    [new AdminRule(), new SectionChiefRule()],
    fallback: new DenyRule());

var verdict = engine.Evaluate(context);

if (engine.ErrorService.HasErrors)
{
    // No rule matched and no fallback was configured; verdict is default.
}
```

## Boundaries

Rule engines are stateless and single-pass: they do not persist, cache, retry, or log on their own.
State a rule needs (services, settings) is injected into the rule at construction, and a rule should
not mutate its context. Errors are reported through `IErrorService`, not exceptions.
`AutoClutch.AutoRule` targets .NET 10 only.
