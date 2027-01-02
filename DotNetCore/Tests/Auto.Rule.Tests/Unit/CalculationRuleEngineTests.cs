using AutoClutch.AutoRule;

namespace AutoClutch.AutoRule.Tests.Unit;

public class CalculationRuleEngineTests
{
    private sealed record PricingContext(bool Wholesale, bool Loyalty);

    private sealed class WholesaleDiscountRule : CalculationRule<PricingContext, decimal>
    {
        public WholesaleDiscountRule()
            : base("C-1", "Wholesale customers receive ten percent off.")
        {
        }

        public override bool IsApplies(PricingContext context) => context.Wholesale;

        public override decimal RunRule(decimal subject, PricingContext context) => subject * 0.9m;
    }

    private sealed class LoyaltySurchargeRule : CalculationRule<PricingContext, decimal>
    {
        public LoyaltySurchargeRule()
            : base("C-2", "Loyalty members add a five dollar handling fee.")
        {
        }

        public override bool IsApplies(PricingContext context) => context.Loyalty;

        public override decimal RunRule(decimal subject, PricingContext context) => subject + 5m;
    }

    [Fact]
    public void Apply_FoldsMatchingRulesInRegistrationOrder()
    {
        var engine = new CalculationRuleEngine<PricingContext, decimal>(
            [new WholesaleDiscountRule(), new LoyaltySurchargeRule()]);

        var result = engine.Apply(new PricingContext(true, true), 100m);

        Assert.Equal(95m, result);
    }

    [Fact]
    public void Apply_NoMatchingRule_ReturnsValueUnchanged()
    {
        var engine = new CalculationRuleEngine<PricingContext, decimal>(
            [new WholesaleDiscountRule(), new LoyaltySurchargeRule()]);

        Assert.Equal(100m, engine.Apply(new PricingContext(false, false), 100m));
    }

    [Fact]
    public void Apply_EmptyRules_ReturnsValueUnchanged()
    {
        var engine = new CalculationRuleEngine<PricingContext, decimal>([]);

        Assert.Empty(engine.Rules);
        Assert.Equal(12m, engine.Apply(new PricingContext(true, true), 12m));
    }

    [Fact]
    public void Rules_ExposedInRegistrationOrder()
    {
        var first = new WholesaleDiscountRule();
        var second = new LoyaltySurchargeRule();
        var engine = new CalculationRuleEngine<PricingContext, decimal>([first, second]);

        Assert.Equal(new ICalculationRule<PricingContext, decimal>[] { first, second }, engine.Rules);
        Assert.Equal("C-1", first.RuleId);
        Assert.Equal("Wholesale customers receive ten percent off.", first.Description);
    }

    [Fact]
    public void Constructor_NullRules_RecordsErrorAndLeavesRuleSetEmpty()
    {
        var engine = new CalculationRuleEngine<PricingContext, decimal>(null!);

        Assert.Empty(engine.Rules);
        Assert.Equal(100m, engine.Apply(new PricingContext(true, true), 100m));
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("null rule collection"));
    }

    [Fact]
    public void Constructor_NullRuleEntry_RecordsErrorAndSkipsEntry()
    {
        var kept = new WholesaleDiscountRule();
        var engine = new CalculationRuleEngine<PricingContext, decimal>([null!, kept]);

        Assert.Equal(new ICalculationRule<PricingContext, decimal>[] { kept }, engine.Rules);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("ignored a null rule entry"));
    }

    [Fact]
    public void ErrorService_CanBeInjected()
    {
        var errors = new ErrorService();
        var engine = new CalculationRuleEngine<PricingContext, decimal>([new WholesaleDiscountRule()], errors);

        Assert.Same(errors, engine.ErrorService);
        Assert.False(errors.HasErrors);
    }
}
