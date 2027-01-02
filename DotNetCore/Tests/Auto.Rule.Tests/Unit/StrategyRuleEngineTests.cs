using AutoClutch.AutoRule;

namespace AutoClutch.AutoRule.Tests.Unit;

public class StrategyRuleEngineTests
{
    private sealed record AuthorizationContext(string UserName, string? Section);

    private sealed class RoleRule(string ruleId, Func<AuthorizationContext, bool> applies, string verdict)
        : RuleBase<AuthorizationContext, string>(ruleId, $"Role rule {ruleId}")
    {
        public int Runs { get; private set; }

        public override bool IsApplies(AuthorizationContext context) => applies(context);

        public override string RunRule(AuthorizationContext context)
        {
            Runs++;
            return verdict;
        }
    }

    private static RoleRule AdminRule() => new("A-1", context => context.UserName == "admin", "authorized");

    [Fact]
    public void Evaluate_FirstMatchingRuleWins_LaterRulesNotRun()
    {
        var first = AdminRule();
        var second = new RoleRule("A-2", _ => true, "fallback");
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([first, second]);

        var result = engine.Evaluate(new AuthorizationContext("admin", "north"));

        Assert.Equal("authorized", result);
        Assert.Equal(1, first.Runs);
        Assert.Equal(0, second.Runs);
    }

    [Fact]
    public void Evaluate_SecondRuleWinsWhenFirstDoesNotApply()
    {
        var first = AdminRule();
        var second = new RoleRule("A-2", context => context.Section == "north", "sectionChief");
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([first, second]);

        Assert.Equal("sectionChief", engine.Evaluate(new AuthorizationContext("bob", "north")));
    }

    [Fact]
    public void Evaluate_NoRuleMatchesWithoutFallback_RecordsErrorAndReturnsDefault()
    {
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([AdminRule()]);

        var result = engine.Evaluate(new AuthorizationContext("bob", "north"));

        Assert.Null(result);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("No strategy rule matched"));
    }

    [Fact]
    public void StrategyRuleEngine_HasNoExceptionType()
    {
        Assert.Null(typeof(StrategyRuleEngine<AuthorizationContext, string>).Assembly.GetType("AutoClutch.AutoRule.NoMatchingRuleException"));
    }

    [Fact]
    public void Evaluate_NoRuleMatchesWithFallback_ReturnsFallbackResult()
    {
        var fallback = new RoleRule("F-1", _ => false, "denied");
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([AdminRule()], fallback);

        var result = engine.Evaluate(new AuthorizationContext("bob", "north"));

        Assert.Equal("denied", result);
        Assert.Equal(1, fallback.Runs);
    }

    [Fact]
    public void Constructor_EmptyRulesWithFallback_IsAllowed()
    {
        var fallback = new RoleRule("F-1", _ => false, "denied");
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([], fallback);

        Assert.Empty(engine.Rules);
        Assert.Same(fallback, engine.FallbackRule);
        Assert.Equal("denied", engine.Evaluate(new AuthorizationContext("bob", null)));
    }

    [Fact]
    public void Constructor_EmptyRulesWithoutFallback_RecordsErrorAndEvaluateReturnsDefault()
    {
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([]);

        Assert.Empty(engine.Rules);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("no rules and no fallback"));

        var result = engine.Evaluate(new AuthorizationContext("bob", null));

        Assert.Null(result);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("No strategy rule matched"));
    }

    [Fact]
    public void Constructor_NullRules_RecordsErrorAndLeavesRuleSetEmpty()
    {
        var engine = new StrategyRuleEngine<AuthorizationContext, string>(null!);

        Assert.Empty(engine.Rules);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("null rule collection"));
    }

    [Fact]
    public void Constructor_NullRuleEntry_RecordsErrorAndSkipsEntry()
    {
        var kept = AdminRule();
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([null!, kept]);

        Assert.Equal(new IRule<AuthorizationContext, string>[] { kept }, engine.Rules);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("ignored a null rule entry"));
    }

    [Fact]
    public void ErrorService_CanBeInjected()
    {
        var errors = new ErrorService();
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([AdminRule()], errorService: errors);

        Assert.Same(errors, engine.ErrorService);
        Assert.False(errors.HasErrors);
    }

    [Fact]
    public void Rules_ExposesRegisteredRules()
    {
        var rule = AdminRule();
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([rule]);

        Assert.Equal(new IRule<AuthorizationContext, string>[] { rule }, engine.Rules);
        Assert.Null(engine.FallbackRule);
    }

    [Fact]
    public void TryEvaluate_Matches_ReturnsTrueAndResult()
    {
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([AdminRule()]);

        Assert.True(engine.TryEvaluate(new AuthorizationContext("admin", null), out var result));
        Assert.Equal("authorized", result);
    }

    [Fact]
    public void TryEvaluate_WithFallback_ReturnsTrueAndFallbackResult()
    {
        var engine = new StrategyRuleEngine<AuthorizationContext, string>(
            [AdminRule()],
            new RoleRule("F-1", _ => false, "denied"));

        Assert.True(engine.TryEvaluate(new AuthorizationContext("bob", null), out var result));
        Assert.Equal("denied", result);
    }

    [Fact]
    public void TryEvaluate_NoMatchWithoutFallback_ReturnsFalseAndDefault()
    {
        var engine = new StrategyRuleEngine<AuthorizationContext, string>([AdminRule()]);

        Assert.False(engine.TryEvaluate(new AuthorizationContext("bob", null), out var result));
        Assert.Null(result);
    }
}
