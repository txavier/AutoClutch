using System.Linq.Expressions;
using AutoClutch.Repo.Core.OData;

namespace AutoClutch.Tests;

public class ODataQueryExpressionTests
{
    private static readonly Uri EntitySet = new("http://localhost/odata/Widgets");

    private static string Translate(Expression<Func<QueryTarget, bool>> filter) =>
        Uri.UnescapeDataString(
            ODataQueryExpression.Parse(
                    Expression.Call(
                        typeof(Queryable),
                        nameof(Queryable.Where),
                        [typeof(QueryTarget)],
                        Expression.Constant(Array.Empty<QueryTarget>().AsQueryable()),
                        Expression.Quote(filter)))
                .BuildUri(EntitySet)
                .Query);

    [Fact]
    public void TranslatesComparisonOperators()
    {
        Assert.Contains("Value eq 1", Translate(target => target.Value == 1));
        Assert.Contains("Value ne 1", Translate(target => target.Value != 1));
        Assert.Contains("Value gt 1", Translate(target => target.Value > 1));
        Assert.Contains("Value ge 1", Translate(target => target.Value >= 1));
        Assert.Contains("Value lt 1", Translate(target => target.Value < 1));
        Assert.Contains("Value le 1", Translate(target => target.Value <= 1));
    }

    [Fact]
    public void TranslatesBooleanOperatorsAndNegation()
    {
        var and = Translate(target => target.Active && target.Value > 1);
        var or = Translate(target => target.Active || target.Value > 1);
        var not = Translate(target => !target.Active);

        Assert.Contains("(Active) and (Value gt 1)", and);
        Assert.Contains("(Active) or (Value gt 1)", or);
        Assert.Contains("not (Active)", not);
    }

    [Fact]
    public void TranslatesNullComparisonsInEitherOrder()
    {
        Assert.Contains("Name eq null", Translate(target => target.Name == null));
        Assert.Contains("Name ne null", Translate(target => null != target.Name));
    }

    [Fact]
    public void TranslatesStringFunctions()
    {
        Assert.Contains("contains(Name,'x')", Translate(target => target.Name!.Contains("x")));
        Assert.Contains("startswith(Name,'x')", Translate(target => target.Name!.StartsWith("x")));
        Assert.Contains("endswith(Name,'x')", Translate(target => target.Name!.EndsWith("x")));
        Assert.Contains("tolower(Name) eq 'x'", Translate(target => target.Name!.ToLower() == "x"));
        Assert.Contains("toupper(Name) eq 'X'", Translate(target => target.Name!.ToUpper() == "X"));
    }

    [Fact]
    public void TranslatesLiteralKinds()
    {
        var guid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        Assert.Contains("'O''Brien'", Translate(target => target.Name == "O'Brien"));
        Assert.Contains("eq true", Translate(target => target.Active == true));
        Assert.Contains("eq false", Translate(target => target.Active == false));
        Assert.Contains($"guid'{guid:D}'", Translate(target => target.Id == guid));
        Assert.Contains("eq 2027-01-02T03:04:05.0000000Z", Translate(target => target.When == new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
        Assert.Contains("eq 2", Translate(target => target.Kind == TargetKind.Second));
        Assert.Contains("eq 1.5", Translate(target => target.Amount == 1.5m));
        Assert.Contains("eq 2.5", Translate(target => target.Ratio == 2.5d));
        Assert.Contains("contains(Name,'c')", Translate(target => target.Name!.Contains('c')));
    }

    [Fact]
    public void TranslatesLocalCollectionContains()
    {
        var values = new[] { 1, 2, 3 };
        var filter = Translate(target => values.Contains(target.Value));

        Assert.Contains("Value in (1,2,3)", filter);
    }

    [Fact]
    public void TranslatesComplexMemberPath()
    {
        Assert.Contains("Owner/Name eq 'x'", Translate(target => target.Owner!.Name == "x"));
    }

    [Fact]
    public void RejectsUnsupportedExpressions()
    {
        Assert.Throws<NotSupportedException>(() => Translate(target => target.Name!.Length > 1));
        Assert.Throws<NotSupportedException>(() => Translate(target => target.ToString() == "x"));
    }

    [Fact]
    public void RejectsUnsupportedQueryableOperator()
    {
        var query = Array.Empty<QueryTarget>().AsQueryable();

        Assert.Throws<NotSupportedException>(
            () => ODataQueryExpression.Parse(Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Distinct),
                [typeof(QueryTarget)],
                Expression.Constant(query))).BuildUri(EntitySet));
    }

    [Fact]
    public void BuildsCountAndLongCountQuery()
    {
        var query = Array.Empty<QueryTarget>().AsQueryable();

        var count = ODataQueryExpression.Parse(Expression.Call(
            typeof(Queryable), nameof(Queryable.Count), [typeof(QueryTarget)], Expression.Constant(query)));
        var longCount = ODataQueryExpression.Parse(Expression.Call(
            typeof(Queryable), nameof(Queryable.LongCount), [typeof(QueryTarget)], Expression.Constant(query)));

        Assert.True(count.IsCountQuery);
        Assert.True(longCount.IsCountQuery);
        Assert.Contains("$count=true", count.BuildUri(EntitySet).Query);
    }

    [Fact]
    public void PredicateCountAddsFilter()
    {
        Expression<Func<QueryTarget, bool>> predicate = target => target.Value > 5;

        var parsed = ODataQueryExpression.Parse(Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Count),
            [typeof(QueryTarget)],
            Expression.Constant(Array.Empty<QueryTarget>().AsQueryable()),
            Expression.Quote(predicate)));

        var query = Uri.UnescapeDataString(parsed.BuildUri(EntitySet).Query);
        Assert.Contains("Value gt 5", query);
        Assert.Contains("$count=true", query);
    }

    [Fact]
    public void RejectsNonQueryableRoot()
    {
        Assert.Throws<NotSupportedException>(() => ODataQueryExpression.Parse(Expression.Constant(42)));
    }

    [Fact]
    public void EmptyQueryReturnsEntitySetUri()
    {
        var parsed = ODataQueryExpression.Parse(Expression.Constant(Array.Empty<QueryTarget>().AsQueryable()));

        Assert.Equal(EntitySet, parsed.BuildUri(EntitySet));
    }

    public enum TargetKind
    {
        First = 1,
        Second = 2,
    }

    public sealed class Owner
    {
        public string? Name { get; set; }
    }

    public sealed class QueryTarget
    {
        public Guid Id { get; set; }

        public int Value { get; set; }

        public string? Name { get; set; }

        public bool Active { get; set; }

        public DateTime When { get; set; }

        public TargetKind Kind { get; set; }

        public decimal Amount { get; set; }

        public double Ratio { get; set; }

        public Owner? Owner { get; set; }
    }
}
