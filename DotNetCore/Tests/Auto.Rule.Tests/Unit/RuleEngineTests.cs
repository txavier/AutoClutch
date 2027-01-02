using AutoClutch.AutoRule;

namespace AutoClutch.AutoRule.Tests.Unit;

public class RuleEngineTests
{
    private readonly record struct TestContext(string Search, bool IncludeInactive);

    private sealed class FixedRule : IRule<TestContext, string>
    {
        private readonly bool _applies;
        private readonly string _result;

        public FixedRule(string ruleId, bool applies, string result)
        {
            RuleId = ruleId;
            _applies = applies;
            _result = result;
        }

        public string RuleId { get; }

        public string Description => $"Rule {RuleId}";

        public int Runs { get; private set; }

        public bool IsApplies(TestContext context) => _applies;

        public string RunRule(TestContext context)
        {
            Runs++;
            return _result;
        }
    }

    [Fact]
    public void RunMatching_RunsOnlyMatchingRules_InRegistrationOrder()
    {
        var first = new FixedRule("R1", true, "first");
        var skipped = new FixedRule("R2", false, "skipped");
        var second = new FixedRule("R3", true, "second");
        var engine = new RuleEngine<TestContext, string>([first, skipped, second]);

        var runs = engine.RunMatching(new TestContext("a", false));

        Assert.Collection(
            runs,
            run => { Assert.Same(first, run.Rule); Assert.Equal("first", run.Result); Assert.Equal("R1", run.Rule.RuleId); },
            run => { Assert.Same(second, run.Rule); Assert.Equal("second", run.Result); });
        Assert.Equal(1, first.Runs);
        Assert.Equal(0, skipped.Runs);
        Assert.Equal(1, second.Runs);
    }

    [Fact]
    public void Evaluate_ReportsContextRunsAndMatchState()
    {
        var rule = new FixedRule("R1", true, "value");
        var engine = new RuleEngine<TestContext, string>([rule]);
        var context = new TestContext("a", false);

        var evaluation = engine.Evaluate(context);

        Assert.Equal(context, evaluation.Context);
        Assert.True(evaluation.HasMatch);
        Assert.Equal("value", evaluation.FirstResult);
        Assert.Single(evaluation.Runs);
    }

    [Fact]
    public void Evaluate_WhenNoRuleMatches_ReportsNoMatchAndDefaultFirstResult()
    {
        var engine = new RuleEngine<TestContext, string>([new FixedRule("R1", false, "value")]);

        var evaluation = engine.Evaluate(new TestContext("a", false));

        Assert.False(evaluation.HasMatch);
        Assert.Null(evaluation.FirstResult);
        Assert.Empty(evaluation.Runs);
    }

    [Fact]
    public void HasMatchingRule_ReflectsIsApplies()
    {
        var engine = new RuleEngine<TestContext, string>([new FixedRule("R1", false, "value")]);

        Assert.False(engine.HasMatchingRule(new TestContext("a", false)));
        Assert.False(engine.HasMatchingRule(new TestContext("b", true)));
    }

    [Fact]
    public void HasMatchingRule_TrueWhenARuleApplies()
    {
        var rule = new PredicateAppliesRule();
        var engine = new RuleEngine<TestContext, string>([rule]);

        Assert.True(engine.HasMatchingRule(new TestContext("a", false)));
    }

    [Fact]
    public void EvaluateCombined_FoldsRunsWithCombiner()
    {
        var engine = new RuleEngine<TestContext, string>(
            [new FixedRule("R1", true, "a"), new FixedRule("R2", false, "b"), new FixedRule("R3", true, "c")],
            runs => string.Join("|", runs.Select(r => r.Result)));

        Assert.Equal("a|c", engine.EvaluateCombined(new TestContext("x", false)));
    }

    [Fact]
    public void EvaluateCombined_WithoutCombiner_RecordsErrorAndReturnsDefault()
    {
        var engine = new RuleEngine<TestContext, string>([new FixedRule("R1", true, "a")]);

        var result = engine.EvaluateCombined(new TestContext("x", false));

        Assert.Null(result);
        Assert.True(engine.ErrorService.HasErrors);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("no combiner delegate"));
    }

    [Fact]
    public void Constructor_ExposesRulesInRegistrationOrder()
    {
        var first = new FixedRule("R1", true, "a");
        var second = new FixedRule("R2", true, "b");

        var engine = new RuleEngine<TestContext, string>([first, second]);

        Assert.Equal(new IRule<TestContext, string>[] { first, second }, engine.Rules);
    }

    [Fact]
    public void Constructor_CopiesRuleCollection()
    {
        var rule = new FixedRule("R1", true, "a");
        var list = new List<IRule<TestContext, string>> { rule };
        var engine = new RuleEngine<TestContext, string>(list);

        list.Add(new FixedRule("R2", true, "b"));

        Assert.Single(engine.Rules);
    }

    [Fact]
    public void Constructor_NullRules_RecordsErrorAndLeavesRuleSetEmpty()
    {
        var engine = new RuleEngine<TestContext, string>(null!);

        Assert.Empty(engine.Rules);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("null rule collection"));
    }

    [Fact]
    public void Constructor_NullRuleEntry_RecordsErrorAndSkipsEntry()
    {
        var kept = new FixedRule("R1", true, "a");
        var engine = new RuleEngine<TestContext, string>([kept, null!, new FixedRule("R2", true, "b")]);

        Assert.Equal(2, engine.Rules.Count);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("ignored a null rule entry"));
    }

    [Fact]
    public void Constructor_InjectedErrorService_ReceivesErrors()
    {
        var errors = new ErrorService();
        var engine = new RuleEngine<TestContext, string>([null!], errorService: errors);

        Assert.Same(errors, engine.ErrorService);
        Assert.True(errors.HasErrors);
    }

    [Fact]
    public void RuleEvaluation_FirstResult_ReturnsNullWhenNoRuns()
    {
        var engine = new RuleEngine<TestContext, string>([]);

        var evaluation = engine.Evaluate(new TestContext("a", false));

        Assert.False(evaluation.HasMatch);
        Assert.Null(evaluation.FirstResult);
    }

    private sealed class PredicateAppliesRule : RuleBase<TestContext, string>
    {
        public PredicateAppliesRule()
            : base("R-BASE", "Base rule test")
        {
        }

        public override bool IsApplies(TestContext context) => context.Search == "a";

        public override string RunRule(TestContext context) => "applied";
    }

    [Fact]
    public void RuleBase_ExposesIdentityAndRunsThroughEngine()
    {
        var rule = new PredicateAppliesRule();
        var engine = new RuleEngine<TestContext, string>([rule]);

        var evaluation = engine.Evaluate(new TestContext("a", false));

        Assert.Equal("R-BASE", rule.RuleId);
        Assert.Equal("Base rule test", rule.Description);
        Assert.Equal("applied", evaluation.FirstResult);
    }

    [Theory]
    [InlineData("", "description")]
    [InlineData(" ", "description")]
    [InlineData(null, "description")]
    public void RuleBase_InvalidRuleId_Throws(string? ruleId, string description)
    {
        Assert.ThrowsAny<ArgumentException>(() => new TestRuleBase(ruleId!, description));
    }

    [Theory]
    [InlineData("id", "")]
    [InlineData("id", " ")]
    [InlineData("id", null)]
    public void RuleBase_InvalidDescription_Throws(string ruleId, string? description)
    {
        Assert.ThrowsAny<ArgumentException>(() => new TestRuleBase(ruleId, description!));
    }

    [Fact]
    public void SubjectRuleBase_ExposesIdentityAndPassesSubject()
    {
        var rule = new SubjectRule();

        Assert.Equal("S-1", rule.RuleId);
        Assert.Equal("Subject rule", rule.Description);
        Assert.True(rule.IsApplies(new TestContext("a", false)));
        Assert.Equal("a!", rule.RunRule("a", new TestContext("a", false)));
    }

    [Theory]
    [InlineData(null, "description")]
    [InlineData("id", null)]
    public void SubjectRuleBase_InvalidMetadata_Throws(string? ruleId, string? description)
    {
        Assert.ThrowsAny<ArgumentException>(() => new SubjectRuleBaseProbe(ruleId!, description!));
    }

    private sealed class TestRuleBase(string ruleId, string description)
        : RuleBase<TestContext, string>(ruleId, description)
    {
        public override bool IsApplies(TestContext context) => true;

        public override string RunRule(TestContext context) => "ok";
    }

    private sealed class SubjectRule : RuleBase<TestContext, string, string>
    {
        public SubjectRule()
            : base("S-1", "Subject rule")
        {
        }

        public override bool IsApplies(TestContext context) => context.Search == "a";

        public override string RunRule(string subject, TestContext context) => subject + "!";
    }

    private sealed class SubjectRuleBaseProbe(string ruleId, string description)
        : RuleBase<TestContext, string, string>(ruleId, description)
    {
        public override bool IsApplies(TestContext context) => true;

        public override string RunRule(string subject, TestContext context) => subject;
    }
}
