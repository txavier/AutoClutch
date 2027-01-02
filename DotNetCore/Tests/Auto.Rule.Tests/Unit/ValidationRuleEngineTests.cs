using AutoClutch.AutoRule;

namespace AutoClutch.AutoRule.Tests.Unit;

public class ValidationRuleEngineTests
{
    private sealed record ContractContext(int StatusId, bool HasFinalPayment, bool PaymentOutSet);

    private sealed class RetainageRule : ValidationRule<ContractContext>
    {
        public RetainageRule()
            : base("V-1", "A closing contract must carry a final payment with its payment-out date.")
        {
        }

        public override bool IsApplies(ContractContext context) => context.StatusId == 6;

        public override IReadOnlyList<RuleMessage> RunRule(ContractContext context) =>
            [Message("The contract has no final payment with a payment-out date.", "payments")];

        public RuleMessage BuildMessage(string description) => Message(description);
    }

    private sealed class PaymentOutRule : ValidationRule<ContractContext>
    {
        public PaymentOutRule()
            : base("V-2", "A final payment must have its payment-out date set.")
        {
        }

        public override bool IsApplies(ContractContext context) => !context.PaymentOutSet;

        public override IReadOnlyList<RuleMessage> RunRule(ContractContext context) =>
            [Message("The payment-out date has not been set.", "paymentOut")];
    }

    private sealed class SyncRule : IRule<NoRuleContext, string>
    {
        public string RuleId => "V-3";

        public string Description => "Uses the context-free marker.";

        public bool IsApplies(NoRuleContext context) => true;

        public string RunRule(NoRuleContext context) => "ran";
    }

    [Fact]
    public void Validate_RunsMatchingRulesAndAggregatesMessages()
    {
        var engine = new ValidationRuleEngine<ContractContext>([new RetainageRule(), new PaymentOutRule()]);
        var context = new ContractContext(6, true, false);

        var result = engine.Validate(context);

        Assert.False(result.IsValid);
        Assert.Collection(
            result.Messages,
            message =>
            {
                Assert.Equal("V-1", message.RuleId);
                Assert.Equal("The contract has no final payment with a payment-out date.", message.Description);
                Assert.Equal("payments", message.Property);
            },
            message =>
            {
                Assert.Equal("V-2", message.RuleId);
                Assert.Equal("The payment-out date has not been set.", message.Description);
                Assert.Equal("paymentOut", message.Property);
            });
    }

    [Fact]
    public void Validate_NoMatchingRule_IsValid()
    {
        var engine = new ValidationRuleEngine<ContractContext>([new RetainageRule()]);

        var result = engine.Validate(new ContractContext(1, false, false));

        Assert.True(result.IsValid);
        Assert.Same(ValidationResult.Valid, result);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void Validate_MatchingRuleWithNoMessages_IsValid()
    {
        var engine = new ValidationRuleEngine<ContractContext>([new EmptyMessageRule()]);

        var result = engine.Validate(new ContractContext(1, false, false));

        Assert.True(result.IsValid);
        Assert.Same(ValidationResult.Valid, result);
    }

    [Fact]
    public void Validate_RuleReturningNullMessages_RecordsErrorAndSkipsRule()
    {
        var engine = new ValidationRuleEngine<ContractContext>([new NullMessageRule(), new RetainageRule()]);

        var result = engine.Validate(new ContractContext(6, true, false));

        Assert.False(result.IsValid);
        Assert.Single(result.Messages);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("V-NULL"));
    }

    [Fact]
    public void Validate_OnlyNullMessageRule_RecordsErrorAndIsValid()
    {
        var engine = new ValidationRuleEngine<ContractContext>([new NullMessageRule()]);

        var result = engine.Validate(new ContractContext(1, false, false));

        Assert.True(result.IsValid);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("null message list"));
    }

    [Fact]
    public void Message_BlankDescription_Throws()
    {
        var rule = new BlankMessageRule();

        Assert.Throws<ArgumentException>(() => rule.BuildBlankMessage());
    }

    [Fact]
    public void Message_PropertyDefaultsToNull()
    {
        var rule = new RetainageRule();

        var message = rule.BuildMessage("plain");

        Assert.Null(message.Property);
        Assert.Equal("V-1", message.RuleId);
    }

    [Fact]
    public void HasMatchingRule_ReflectsIsApplies()
    {
        var engine = new ValidationRuleEngine<ContractContext>([new RetainageRule()]);

        Assert.True(engine.HasMatchingRule(new ContractContext(6, true, false)));
        Assert.False(engine.HasMatchingRule(new ContractContext(5, true, false)));
    }

    [Fact]
    public void Rules_ExposedInRegistrationOrder()
    {
        var first = new RetainageRule();
        var second = new PaymentOutRule();
        var engine = new ValidationRuleEngine<ContractContext>([first, second]);

        Assert.Equal(new IValidationRule<ContractContext>[] { first, second }, engine.Rules);
    }

    [Fact]
    public void Constructor_NullRules_RecordsErrorAndLeavesRuleSetEmpty()
    {
        var engine = new ValidationRuleEngine<ContractContext>(null!);

        Assert.Empty(engine.Rules);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("null rule collection"));
    }

    [Fact]
    public void Constructor_NullRuleEntry_RecordsErrorAndSkipsEntry()
    {
        var kept = new RetainageRule();
        var engine = new ValidationRuleEngine<ContractContext>([null!, kept]);

        Assert.Equal(new IValidationRule<ContractContext>[] { kept }, engine.Rules);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("ignored a null rule entry"));
    }

    [Fact]
    public void ErrorService_CanBeInjected()
    {
        var errors = new ErrorService();
        var engine = new ValidationRuleEngine<ContractContext>([new RetainageRule()], errors);

        Assert.Same(errors, engine.ErrorService);
        Assert.False(errors.HasErrors);
    }

    [Fact]
    public void ValidationResult_NullMessages_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new ValidationResult(null!));
    }

    [Fact]
    public void NoRuleContext_WorksWithGeneralEngine()
    {
        var engine = new RuleEngine<NoRuleContext, string>([new SyncRule()]);

        Assert.Equal("ran", engine.Evaluate(default).FirstResult);
    }

    [Fact]
    public void RuleMessage_ExposesValues()
    {
        var message = new RuleMessage("R", "Description");

        Assert.Equal("R", message.RuleId);
        Assert.Equal("Description", message.Description);
        Assert.Null(message.Property);
        Assert.Equal(new RuleMessage("R", "Description"), message);
    }

    private sealed class EmptyMessageRule : ValidationRule<ContractContext>
    {
        public EmptyMessageRule()
            : base("V-EMPTY", "Matches but raises no message.")
        {
        }

        public override bool IsApplies(ContractContext context) => true;

        public override IReadOnlyList<RuleMessage> RunRule(ContractContext context) => [];
    }

    private sealed class NullMessageRule : ValidationRule<ContractContext>
    {
        public NullMessageRule()
            : base("V-NULL", "Returns null messages.")
        {
        }

        public override bool IsApplies(ContractContext context) => true;

        public override IReadOnlyList<RuleMessage> RunRule(ContractContext context) => null!;
    }

    private sealed class BlankMessageRule : ValidationRule<ContractContext>
    {
        public BlankMessageRule()
            : base("V-BLANK", "Builds a blank message.")
        {
        }

        public override bool IsApplies(ContractContext context) => true;

        public override IReadOnlyList<RuleMessage> RunRule(ContractContext context) => [BuildBlankMessage()];

        public RuleMessage BuildBlankMessage() => Message(" ");
    }
}
