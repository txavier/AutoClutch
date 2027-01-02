using System.Collections;
using System.Linq.Expressions;

namespace AutoClutch.Repo.Core.OData;

/// <summary>The <see cref="IQueryable{T}"/> handed out by <see cref="ODataRepository{TEntity, TKey}.Query"/>.</summary>
internal sealed class ODataQuery<TEntity> : IOrderedQueryable<TEntity>
    where TEntity : class
{
    private readonly ODataQueryProvider<TEntity> _provider;

    public ODataQuery(ODataQueryProvider<TEntity> provider)
    {
        _provider = provider;
        Expression = Expression.Constant(this);
    }

    public ODataQuery(Expression expression, ODataQueryProvider<TEntity> provider)
    {
        Expression = expression;
        _provider = provider;
    }

    public Type ElementType => typeof(TEntity);

    public Expression Expression { get; }

    public IQueryProvider Provider => _provider;

    public IEnumerator<TEntity> GetEnumerator() => _provider.ExecuteQuery(Expression).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Executes LINQ expressions composed over <see cref="ODataQuery{TEntity}"/> by translating them to
/// OData query options and issuing an HTTP GET. Failures are reported through the supplied error
/// callback and produce an empty result, matching the repository's non-throwing contract.
/// </summary>
internal sealed class ODataQueryProvider<TEntity> : IQueryProvider
    where TEntity : class
{
    private readonly Uri _entitySetUri;
    private readonly Func<Uri, IReadOnlyList<TEntity>> _fetch;
    private readonly Func<Uri, long> _fetchCount;
    private readonly Action<string> _addError;

    public ODataQueryProvider(
        Uri entitySetUri,
        Func<Uri, IReadOnlyList<TEntity>> fetch,
        Func<Uri, long> fetchCount,
        Action<string> addError)
    {
        _entitySetUri = entitySetUri;
        _fetch = fetch;
        _fetchCount = fetchCount;
        _addError = addError;
    }

    public IQueryable CreateQuery(Expression expression) => new ODataQuery<TEntity>(expression, this);

    public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
    {
        if (typeof(TElement) != typeof(TEntity))
        {
            throw new NotSupportedException(
                $"Projections to '{typeof(TElement).Name}' are not supported against an OData endpoint; query '{typeof(TEntity).Name}' directly.");
        }

        return (IQueryable<TElement>)(object)new ODataQuery<TEntity>(expression, this);
    }

    public object? Execute(Expression expression) => ExecuteQuery(expression);

    public TResult Execute<TResult>(Expression expression)
    {
        if (typeof(TResult) == typeof(IEnumerable<TEntity>) ||
            typeof(TResult) == typeof(IReadOnlyList<TEntity>) ||
            typeof(TResult) == typeof(IQueryable<TEntity>))
        {
            return (TResult)ExecuteQuery(expression);
        }

        if (typeof(TResult) == typeof(int) || typeof(TResult) == typeof(long))
        {
            return (TResult)Convert.ChangeType(ExecuteCount(expression), typeof(TResult));
        }

        throw new NotSupportedException(
            $"The result type '{typeof(TResult).Name}' is not supported against an OData endpoint.");
    }

    public IReadOnlyList<TEntity> ExecuteQuery(Expression expression)
    {
        try
        {
            return _fetch(ODataQueryExpression.Parse(expression).BuildUri(_entitySetUri));
        }
        catch (NotSupportedException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _addError($"OData query failed: {exception.Message}");
            return [];
        }
    }

    private long ExecuteCount(Expression expression)
    {
        try
        {
            var parsed = ODataQueryExpression.Parse(expression);
            if (!parsed.IsCountQuery)
            {
                throw new NotSupportedException("OData count queries require Queryable.Count or Queryable.LongCount.");
            }

            return _fetchCount(parsed.BuildUri(_entitySetUri));
        }
        catch (NotSupportedException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _addError($"OData count failed: {exception.Message}");
            return 0;
        }
    }
}
