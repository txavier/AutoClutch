using System.Linq.Expressions;

namespace AutoClutch.AutoRule;

/// <summary>
/// Combines single-parameter predicate expressions into one tree that EF Core can still translate
/// to SQL.
/// </summary>
/// <remarks>
/// Composing with <c>Expression.AndAlso(a.Body, b.Body)</c> alone produces an invalid tree: each
/// lambda has its own <see cref="ParameterExpression"/>, so the result references a parameter that
/// is not the one it is bound to, and EF throws when translating. The visitor below rewrites the
/// second body onto the first body's parameter first.
/// </remarks>
public static class PredicateComposer
{
    /// <summary>Combines two predicates so both must hold (logical AND).</summary>
    public static Expression<Func<T, bool>> And<T>(
        Expression<Func<T, bool>> left,
        Expression<Func<T, bool>> right) =>
        Compose(left, right, Expression.AndAlso);

    /// <summary>Combines two predicates so either may hold (logical OR).</summary>
    public static Expression<Func<T, bool>> Or<T>(
        Expression<Func<T, bool>> left,
        Expression<Func<T, bool>> right) =>
        Compose(left, right, Expression.OrElse);

    /// <summary>Negates a predicate (logical NOT).</summary>
    public static Expression<Func<T, bool>> Not<T>(Expression<Func<T, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        return Expression.Lambda<Func<T, bool>>(
            Expression.Not(predicate.Body),
            predicate.Parameters[0]);
    }

    private static Expression<Func<T, bool>> Compose<T>(
        Expression<Func<T, bool>> left,
        Expression<Func<T, bool>> right,
        Func<Expression, Expression, BinaryExpression> combine)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        var parameter = left.Parameters[0];
        var rebasedRight = new ParameterRebinder(right.Parameters[0], parameter).Visit(right.Body)!;

        return Expression.Lambda<Func<T, bool>>(combine(left.Body, rebasedRight), parameter);
    }

    private sealed class ParameterRebinder(ParameterExpression from, ParameterExpression to)
        : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == from ? to : base.VisitParameter(node);
    }
}
