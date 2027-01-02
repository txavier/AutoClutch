using System.Linq.Expressions;
using AutoClutch.AutoRule;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AutoClutch.AutoRule.Tests.Unit;

public class PredicateRuleEngineTests
{
    private readonly record struct QueueContext(DateTime TargetDate, string? Search, bool OnHold);

    private sealed class TestVisit
    {
        public int Id { get; set; }

        public DateTime VisitDate { get; set; }

        public bool OnHold { get; set; }

        public string? PatientName { get; set; }
    }

    private sealed class VisitContext : DbContext
    {
        public VisitContext(DbContextOptions<VisitContext> options)
            : base(options)
        {
        }

        public DbSet<TestVisit> Visits => Set<TestVisit>();
    }

    private sealed class UpcomingRule : PredicateRule<QueueContext, TestVisit>
    {
        public UpcomingRule()
            : base("Q-1", "Only visits on or after the target date.")
        {
        }

        public override bool IsApplies(QueueContext context) => !context.OnHold;

        public override Expression<Func<TestVisit, bool>> RunRule(QueueContext context) =>
            visit => visit.VisitDate >= context.TargetDate;
    }

    private sealed class HoldRule : PredicateRule<QueueContext, TestVisit>
    {
        public HoldRule()
            : base("Q-2", "Hold tab lists only on-hold visits.")
        {
        }

        public override bool IsApplies(QueueContext context) => context.OnHold;

        public override Expression<Func<TestVisit, bool>> RunRule(QueueContext context) =>
            visit => visit.OnHold;
    }

    private sealed class SearchRule : PredicateRule<QueueContext, TestVisit>
    {
        public SearchRule()
            : base("Q-3", "Filters by patient name when a search is supplied.")
        {
        }

        public override bool IsApplies(QueueContext context) => !string.IsNullOrWhiteSpace(context.Search);

        public override Expression<Func<TestVisit, bool>> RunRule(QueueContext context)
        {
            var search = context.Search!;
            return visit => visit.PatientName != null && visit.PatientName.Contains(search);
        }
    }

    private sealed class VisibilityRule : PredicateRule<QueueContext, TestVisit>
    {
        public VisibilityRule()
            : base("Q-4", "Always excludes visits marked deleted.")
        {
        }

        public override bool IsApplies(QueueContext context) => true;

        public override bool Scopes => false;

        public override Expression<Func<TestVisit, bool>> RunRule(QueueContext context) =>
            visit => visit.Id > 0;
    }

    private static readonly DateTime Target = new(2027, 1, 1);

    private static IReadOnlyList<TestVisit> SampleVisits() =>
    [
        new TestVisit { Id = 1, VisitDate = new DateTime(2027, 1, 1), OnHold = false, PatientName = "Alice" },
        new TestVisit { Id = 2, VisitDate = new DateTime(2026, 12, 31), OnHold = false, PatientName = "Alice" },
        new TestVisit { Id = 3, VisitDate = new DateTime(2027, 1, 5), OnHold = true, PatientName = "Bob" },
        new TestVisit { Id = 4, VisitDate = new DateTime(2027, 1, 5), OnHold = false, PatientName = "Bob" },
    ];

    [Fact]
    public void BuildPredicate_AndCombinesMatchingRules()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([new UpcomingRule(), new HoldRule(), new SearchRule()]);
        var context = new QueueContext(Target, "Bob", false);

        var predicate = engine.BuildPredicate(context);
        var matches = SampleVisits().AsQueryable().Where(predicate).Select(v => v.Id).ToList();

        Assert.Equal(new[] { 3, 4 }, matches);
    }

    [Fact]
    public void BuildPredicate_WhenOnHold_UsesHoldRuleOnly()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([new UpcomingRule(), new HoldRule()], requireScopingRule: true);

        var predicate = engine.BuildPredicate(new QueueContext(Target, null, true));
        var matches = SampleVisits().AsQueryable().Where(predicate).Select(v => v.Id).ToList();

        Assert.Equal(new[] { 3 }, matches);
    }

    [Fact]
    public void BuildPredicate_OrCombinator_AllowsEitherPredicate()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>(
            [new UpcomingRule(), new SearchRule()],
            PredicateCombinator.Or);
        var context = new QueueContext(Target, "Bob", false);

        var predicate = engine.BuildPredicate(context);
        var matches = SampleVisits().AsQueryable().Where(predicate).Select(v => v.Id).OrderBy(id => id).ToList();

        Assert.Equal(new[] { 1, 3, 4 }, matches);
    }

    [Fact]
    public void BuildPredicate_NoMatchingRule_ReturnsAdmitAllByDefault()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([new SearchRule()]);

        var predicate = engine.BuildPredicate(new QueueContext(Target, null, false));

        Assert.Equal(new[] { 1, 2, 3, 4 }, SampleVisits().AsQueryable().Where(predicate).Select(v => v.Id).ToList());
    }

    [Fact]
    public void BuildPredicate_NoMatchingRuleWithRequireMatch_RecordsErrorAndMatchesNothing()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([new SearchRule()], requireMatch: true);

        var predicate = engine.BuildPredicate(new QueueContext(Target, null, false));

        Assert.Empty(SampleVisits().AsQueryable().Where(predicate).ToList());
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("No predicate rule matched"));
    }

    [Fact]
    public void BuildPredicate_RequireScopingRule_RecordsErrorWhenOnlyNonScopingRulesMatch()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([new VisibilityRule()], requireScopingRule: true);

        var predicate = engine.BuildPredicate(new QueueContext(Target, null, false));

        Assert.Empty(SampleVisits().AsQueryable().Where(predicate).ToList());
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("scopes the query"));
    }

    [Fact]
    public void BuildPredicate_RequireScopingRule_SucceedsWhenScopingRuleMatches()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>(
            [new UpcomingRule(), new VisibilityRule()],
            requireScopingRule: true);

        var predicate = engine.BuildPredicate(new QueueContext(Target, null, false));
        var matches = SampleVisits().AsQueryable().Where(predicate).Select(v => v.Id).ToList();

        Assert.Equal(new[] { 1, 3, 4 }, matches);
    }

    [Fact]
    public void BuildPredicate_RequireScopingRule_DoesNotCountNonMatchingScopingRule()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>(
            [new SearchRule(), new VisibilityRule()],
            requireScopingRule: true);

        var predicate = engine.BuildPredicate(new QueueContext(Target, "  ", false));

        Assert.Empty(SampleVisits().AsQueryable().Where(predicate).ToList());
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("scopes the query"));
    }

    [Fact]
    public void MatchingRules_ReturnsOnlyMatchingRulesInOrder()
    {
        var upcoming = new UpcomingRule();
        var hold = new HoldRule();
        var search = new SearchRule();
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([upcoming, hold, search]);

        var matched = engine.MatchingRules(new QueueContext(Target, "Bob", false));

        Assert.Equal(new IPredicateRule<QueueContext, TestVisit>[] { upcoming, search }, matched);
        Assert.True(engine.HasMatchingRule(new QueueContext(Target, "Bob", false)));
    }

    [Fact]
    public void HasMatchingRule_FalseWhenNothingMatches()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([new SearchRule()]);

        Assert.False(engine.HasMatchingRule(new QueueContext(Target, "  ", false)));
    }

    [Fact]
    public void Constructor_ExposesRules()
    {
        var rule = new UpcomingRule();
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([rule]);

        Assert.Equal(new IPredicateRule<QueueContext, TestVisit>[] { rule }, engine.Rules);
    }

    [Fact]
    public void Constructor_NoRules_RecordsErrorAndBuildMatchesNothing()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([]);

        var predicate = engine.BuildPredicate(new QueueContext(Target, null, false));

        Assert.Empty(engine.Rules);
        Assert.Empty(SampleVisits().AsQueryable().Where(predicate).ToList());
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("no registered rules"));
    }

    [Fact]
    public void Constructor_NullRules_RecordsErrorAndBuildMatchesNothing()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>(null!);

        var predicate = engine.BuildPredicate(new QueueContext(Target, null, false));

        Assert.Empty(engine.Rules);
        Assert.Empty(SampleVisits().AsQueryable().Where(predicate).ToList());
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("null rule collection"));
    }

    [Fact]
    public void Constructor_NullRuleEntry_RecordsErrorAndSkipsEntry()
    {
        var kept = new UpcomingRule();
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([kept, null!]);

        Assert.Equal(new IPredicateRule<QueueContext, TestVisit>[] { kept }, engine.Rules);
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("ignored a null rule entry"));
    }

    [Fact]
    public void BuildPredicate_NullPredicateFromRule_RecordsErrorAndMatchesNothing()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([new NullPredicateRule()]);

        var predicate = engine.BuildPredicate(new QueueContext(Target, null, false));

        Assert.Empty(SampleVisits().AsQueryable().Where(predicate).ToList());
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("N-1"));
    }

    [Fact]
    public void BuildPredicate_SecondRuleReturnsNull_RecordsErrorAndMatchesNothing()
    {
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([new UpcomingRule(), new NullPredicateRule()]);

        var predicate = engine.BuildPredicate(new QueueContext(Target, null, false));

        Assert.Empty(SampleVisits().AsQueryable().Where(predicate).ToList());
        Assert.Contains(engine.ErrorService.GetErrorList(), message => message.Contains("N-1"));
    }

    [Fact]
    public void ErrorService_CanBeInjected()
    {
        var errors = new ErrorService();
        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([new UpcomingRule()], errorService: errors);

        Assert.Same(errors, engine.ErrorService);
        Assert.False(errors.HasErrors);
    }

    [Fact]
    public void BuildPredicate_ComposedPredicateTranslatesToSql()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<VisitContext>().UseSqlite(connection).Options;
        using var db = new VisitContext(options);
        db.Database.EnsureCreated();
        db.Visits.AddRange(SampleVisits());
        db.SaveChanges();

        var engine = new PredicateRuleEngine<QueueContext, TestVisit>([new UpcomingRule(), new SearchRule()]);
        var predicate = engine.BuildPredicate(new QueueContext(Target, "Bob", false));

        var matches = db.Visits.Where(predicate).Select(v => v.Id).ToList();

        Assert.Equal(new[] { 3, 4 }, matches);
    }

    [Fact]
    public void PredicateComposer_And_UsesSingleParameter()
    {
        Expression<Func<TestVisit, bool>> left = visit => visit.Id > 1;
        Expression<Func<TestVisit, bool>> right = other => other.OnHold == false;

        var combined = PredicateComposer.And(left, right);

        Assert.Single(combined.Parameters);
        var compiled = combined.Compile();
        Assert.True(compiled(new TestVisit { Id = 2, OnHold = false }));
        Assert.False(compiled(new TestVisit { Id = 1, OnHold = false }));
        Assert.False(compiled(new TestVisit { Id = 2, OnHold = true }));
    }

    [Fact]
    public void PredicateComposer_Or_UsesSingleParameter()
    {
        Expression<Func<TestVisit, bool>> left = visit => visit.Id == 1;
        Expression<Func<TestVisit, bool>> right = other => other.OnHold;

        var combined = PredicateComposer.Or(left, right);

        Assert.Single(combined.Parameters);
        var compiled = combined.Compile();
        Assert.True(compiled(new TestVisit { Id = 1, OnHold = false }));
        Assert.True(compiled(new TestVisit { Id = 2, OnHold = true }));
        Assert.False(compiled(new TestVisit { Id = 2, OnHold = false }));
    }

    [Fact]
    public void PredicateComposer_Not_NegatesPredicate()
    {
        Expression<Func<TestVisit, bool>> predicate = visit => visit.OnHold;

        var negated = PredicateComposer.Not(predicate);

        Assert.Single(negated.Parameters);
        var compiled = negated.Compile();
        Assert.True(compiled(new TestVisit { OnHold = false }));
        Assert.False(compiled(new TestVisit { OnHold = true }));
    }

    [Fact]
    public void PredicateComposer_NullArguments_Throw()
    {
        Expression<Func<TestVisit, bool>> predicate = visit => visit.OnHold;

        Assert.Throws<ArgumentNullException>(() => PredicateComposer.And<TestVisit>(null!, predicate));
        Assert.Throws<ArgumentNullException>(() => PredicateComposer.And(predicate, null!));
        Assert.Throws<ArgumentNullException>(() => PredicateComposer.Or<TestVisit>(null!, predicate));
        Assert.Throws<ArgumentNullException>(() => PredicateComposer.Or(predicate, null!));
        Assert.Throws<ArgumentNullException>(() => PredicateComposer.Not<TestVisit>(null!));
    }

    [Fact]
    public void PredicateRule_DefaultScopesIsTrue()
    {
        IPredicateRule<QueueContext, TestVisit> rule = new UpcomingRule();

        Assert.True(rule.Scopes);
        Assert.Equal("Q-1", rule.RuleId);
        Assert.Equal("Only visits on or after the target date.", rule.Description);
    }

    private sealed class NullPredicateRule : RuleBase<QueueContext, Expression<Func<TestVisit, bool>>>, IPredicateRule<QueueContext, TestVisit>
    {
        public NullPredicateRule()
            : base("N-1", "Returns a null predicate.")
        {
        }

        public override bool IsApplies(QueueContext context) => true;

        public bool Scopes => true;

        public override Expression<Func<TestVisit, bool>> RunRule(QueueContext context) => null!;
    }
}
