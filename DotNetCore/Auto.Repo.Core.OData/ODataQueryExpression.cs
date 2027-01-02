using System.Collections;
using System.Globalization;
using System.Linq.Expressions;

namespace AutoClutch.Repo.Core.OData;

/// <summary>
/// Translates the LINQ operators an OData query string can express into OData v4 query options and
/// builds the request URI.
/// </summary>
/// <remarks>
/// Supported operators: <c>Where</c>, <c>OrderBy</c>/<c>OrderByDescending</c>/
/// <c>ThenBy</c>/<c>ThenByDescending</c>, <c>Take</c>, <c>Skip</c>, <c>Count</c>/<c>LongCount</c>,
/// and boolean filter expressions using comparisons, <c>&amp;&amp;</c>, <c>||</c>, <c>!</c>,
/// string <c>Contains</c>/<c>StartsWith</c>/<c>EndsWith</c>/<c>ToLower</c>/<c>ToUpper</c>, and
/// local-collection <c>Contains</c> (OData <c>in</c>). Anything else, including projections and
/// joins, is rejected with <see cref="NotSupportedException"/> rather than evaluated in memory.
/// </remarks>
internal sealed class ODataQueryExpression
{
    private readonly List<string> _filters = [];
    private readonly List<string> _orderings = [];
    private int? _take;
    private int? _skip;

    public bool IsCountQuery { get; private set; }

    public Uri BuildUri(Uri entitySetUri)
    {
        var options = new List<string>();
        if (_filters.Count > 0)
        {
            options.Add("$filter=" + Uri.EscapeDataString(string.Join(" and ", _filters.Select(filter => $"({filter})"))));
        }

        if (_orderings.Count > 0)
        {
            options.Add("$orderby=" + Uri.EscapeDataString(string.Join(", ", _orderings)));
        }

        if (_take is { } take)
        {
            options.Add("$top=" + take.ToString(CultureInfo.InvariantCulture));
        }

        if (_skip is { } skip)
        {
            options.Add("$skip=" + skip.ToString(CultureInfo.InvariantCulture));
        }

        if (IsCountQuery)
        {
            options.Add("$count=true");
            options.Add("$top=0");
        }

        return options.Count == 0
            ? entitySetUri
            : new Uri(entitySetUri.AbsoluteUri + "?" + string.Join("&", options));
    }

    public static ODataQueryExpression Parse(Expression expression)
    {
        var result = new ODataQueryExpression();
        result.Collect(expression);
        return result;
    }

    private void Collect(Expression expression)
    {
        if (expression is ConstantExpression constant)
        {
            if (constant.Value is IQueryable)
            {
                return;
            }

            throw new NotSupportedException(
                $"The expression '{expression}' is not supported against an OData endpoint.");
        }

        if (expression is not MethodCallExpression call ||
            call.Method.DeclaringType is null ||
            (call.Method.DeclaringType != typeof(Queryable) && call.Method.DeclaringType != typeof(Enumerable)))
        {
            throw new NotSupportedException(
                $"The expression '{expression}' is not supported against an OData endpoint.");
        }

        Collect(call.Arguments[0]);
        switch (call.Method.Name)
        {
            case nameof(Queryable.Where):
                _filters.Add(Filter(GetLambda(call, 1)));
                break;
            case nameof(Queryable.OrderBy):
                _orderings.Add(Ordering(GetLambda(call, 1), descending: false));
                break;
            case nameof(Queryable.OrderByDescending):
                _orderings.Add(Ordering(GetLambda(call, 1), descending: true));
                break;
            case nameof(Queryable.ThenBy):
                _orderings.Add(Ordering(GetLambda(call, 1), descending: false));
                break;
            case nameof(Queryable.ThenByDescending):
                _orderings.Add(Ordering(GetLambda(call, 1), descending: true));
                break;
            case "Take":
                _take = EvaluateInt(call.Arguments[1]);
                break;
            case "Skip":
                _skip = EvaluateInt(call.Arguments[1]);
                break;
            case nameof(Queryable.Count):
            case nameof(Queryable.LongCount):
                if (call.Arguments.Count > 1)
                {
                    _filters.Add(Filter(GetLambda(call, 1)));
                }

                IsCountQuery = true;
                break;
            default:
                throw new NotSupportedException(
                    $"The LINQ operator '{call.Method.Name}' is not supported against an OData endpoint.");
        }
    }

    private static LambdaExpression GetLambda(MethodCallExpression call, int argumentIndex)
    {
        if (call.Arguments.Count <= argumentIndex)
        {
            throw new NotSupportedException(
                $"The LINQ operator '{call.Method.Name}' is missing its lambda argument.");
        }

        return call.Arguments[argumentIndex] switch
        {
            LambdaExpression lambda => lambda,
            UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression lambda } => lambda,
            _ => throw new NotSupportedException(
                $"The LINQ operator '{call.Method.Name}' has an unsupported lambda argument."),
        };
    }

    private static string Filter(LambdaExpression lambda) =>
        new ExpressionTranslator(lambda.Parameters[0]).Translate(lambda.Body);

    private static string Ordering(LambdaExpression lambda, bool descending)
    {
        var key = new ExpressionTranslator(lambda.Parameters[0]).Translate(lambda.Body);
        return $"{key} {(descending ? "desc" : "asc")}";
    }

    private static int EvaluateInt(Expression expression) =>
        expression is ConstantExpression { Value: int value }
            ? value
            : throw new NotSupportedException(
                "Take and Skip require an integer value that can be read from the query expression.");

    private sealed class ExpressionTranslator(ParameterExpression parameter)
    {
        public string Translate(Expression expression)
        {
            if (!ContainsParameter(expression))
            {
                return Literal(Evaluate(expression));
            }

            switch (expression.NodeType)
            {
                case ExpressionType.Convert:
                case ExpressionType.ConvertChecked:
                case ExpressionType.TypeAs:
                case ExpressionType.Quote:
                    return Translate(((UnaryExpression)expression).Operand);

                case ExpressionType.AndAlso:
                case ExpressionType.OrElse:
                    return CombineBool((BinaryExpression)expression);

                case ExpressionType.Equal:
                case ExpressionType.NotEqual:
                case ExpressionType.GreaterThan:
                case ExpressionType.GreaterThanOrEqual:
                case ExpressionType.LessThan:
                case ExpressionType.LessThanOrEqual:
                    return Compare((BinaryExpression)expression);

                case ExpressionType.Not:
                    return $"not ({Translate(((UnaryExpression)expression).Operand)})";

                case ExpressionType.MemberAccess:
                    return MemberPath((MemberExpression)expression);

                case ExpressionType.Call:
                    return TranslateCall((MethodCallExpression)expression);

                case ExpressionType.Parameter:
                    return "this";

                default:
                    throw new NotSupportedException(
                        $"The expression '{expression}' is not supported in an OData filter.");
            }
        }

        private string CombineBool(BinaryExpression binary)
        {
            var op = binary.NodeType == ExpressionType.AndAlso ? "and" : "or";
            return $"({Translate(binary.Left)}) {op} ({Translate(binary.Right)})";
        }

        private string Compare(BinaryExpression binary)
        {
            if (IsNullConstant(binary.Right))
            {
                return $"{Translate(binary.Left)} {(binary.NodeType == ExpressionType.Equal ? "eq" : "ne")} null";
            }

            if (IsNullConstant(binary.Left))
            {
                return $"{Translate(binary.Right)} {(binary.NodeType == ExpressionType.Equal ? "eq" : "ne")} null";
            }

            var op = binary.NodeType switch
            {
                ExpressionType.Equal => "eq",
                ExpressionType.NotEqual => "ne",
                ExpressionType.GreaterThan => "gt",
                ExpressionType.GreaterThanOrEqual => "ge",
                ExpressionType.LessThan => "lt",
                ExpressionType.LessThanOrEqual => "le",
                _ => throw new NotSupportedException($"The comparison '{binary.NodeType}' is not supported."),
            };
            return $"{Translate(binary.Left)} {op} {Translate(binary.Right)}";
        }

        private string MemberPath(MemberExpression member)
        {
            if (!ContainsParameter(member))
            {
                return Literal(Evaluate(member));
            }

            var names = new Stack<string>();
            Expression? current = member;
            while (current is MemberExpression memberExpression)
            {
                if (memberExpression.Expression is MemberExpression inner &&
                    (inner.Type == typeof(string) || inner.Type.IsValueType))
                {
                    throw new NotSupportedException(
                        $"The member expression '{member}' is not supported in an OData filter.");
                }

                names.Push(memberExpression.Member.Name);
                current = memberExpression.Expression;
            }

            if (current != parameter)
            {
                throw new NotSupportedException(
                    $"The member expression '{member}' is not supported in an OData filter.");
            }

            return string.Join("/", names);
        }

        private string TranslateCall(MethodCallExpression call)
        {
            if (!ContainsParameter(call))
            {
                return Literal(Evaluate(call));
            }

            if (call.Object is not null)
            {
                if (IsLocalCollectionContains(call))
                {
                    return In(call.Object, call.Arguments[0]);
                }

                if (call.Object.Type == typeof(string))
                {
                    var target = Translate(call.Object);
                    switch (call.Method.Name)
                    {
                        case nameof(string.Contains) when call.Arguments.Count == 1:
                            return $"contains({target},{Translate(call.Arguments[0])})";
                        case nameof(string.StartsWith) when call.Arguments.Count == 1:
                            return $"startswith({target},{Translate(call.Arguments[0])})";
                        case nameof(string.EndsWith) when call.Arguments.Count == 1:
                            return $"endswith({target},{Translate(call.Arguments[0])})";
                        case nameof(string.ToLower) when call.Arguments.Count == 0:
                            return $"tolower({target})";
                        case nameof(string.ToUpper) when call.Arguments.Count == 0:
                            return $"toupper({target})";
                    }
                }
            }

            if (call.Method.IsStatic &&
                call.Method.Name == nameof(Enumerable.Contains) &&
                call.Arguments.Count == 2 &&
                !ContainsParameter(call.Arguments[0]))
            {
                return In(call.Arguments[0], call.Arguments[1]);
            }

            throw new NotSupportedException(
                $"The method call '{call.Method.Name}' is not supported in an OData filter.");
        }

        private bool IsLocalCollectionContains(MethodCallExpression call) =>
            !ContainsParameter(call.Object!) &&
            call.Method.Name == nameof(Enumerable.Contains) &&
            call.Arguments.Count == 1 &&
            call.Object!.Type != typeof(string) &&
            typeof(IEnumerable).IsAssignableFrom(call.Object.Type);

        private string In(Expression source, Expression item)
        {
            var evaluatedSource = Evaluate(StripConversions(source));
            if (evaluatedSource is not IEnumerable items || items is string)
            {
                throw new NotSupportedException(
                    "Only Contains over a local collection of values is supported in an OData filter.");
            }

            var literals = items.Cast<object?>().Select(Literal);
            return $"{Translate(item)} in ({string.Join(",", literals)})";
        }

        private static Expression StripConversions(Expression expression)
        {
            while (true)
            {
                if (expression is UnaryExpression
                    {
                        NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs,
                    } unary)
                {
                    expression = unary.Operand;
                    continue;
                }

                if (expression is MethodCallExpression
                    {
                        Method.Name: "op_Implicit" or "op_Explicit",
                        Arguments.Count: 1,
                    } conversion)
                {
                    expression = conversion.Arguments[0];
                    continue;
                }

                return expression;
            }
        }

        private bool ContainsParameter(Expression expression)
        {
            var finder = new ParameterFinder(parameter);
            finder.Visit(expression);
            return finder.Found;
        }

        private static bool IsNullConstant(Expression expression) =>
            expression is ConstantExpression { Value: null } ||
            (expression is UnaryExpression { NodeType: ExpressionType.Convert, Operand: Expression operand } &&
             IsNullConstant(operand));

        private static object? Evaluate(Expression expression)
        {
            switch (expression)
            {
                case ConstantExpression constant:
                    return constant.Value;
                case MemberExpression member:
                    var instance = member.Expression is null ? null : Evaluate(member.Expression);
                    return member.Member switch
                    {
                        System.Reflection.FieldInfo field => field.GetValue(instance),
                        System.Reflection.PropertyInfo property => property.GetValue(instance),
                        _ => throw new NotSupportedException(
                            $"The member '{member.Member.Name}' is not supported in an OData filter."),
                    };
                case UnaryExpression
                {
                    NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs,
                } unary:
                    return Evaluate(unary.Operand);
                default:
                    return Expression.Lambda<Func<object?>>(Expression.Convert(expression, typeof(object)))
                        .Compile(preferInterpretation: true)
                        .Invoke();
            }
        }

        private static string Literal(object? value) =>
            value switch
            {
                null => "null",
                string text => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'",
                char character => character == '\'' ? "''''" : $"'{character}'",
                bool boolean => boolean ? "true" : "false",
                Guid guid => $"guid'{guid:D}'",
                DateTime dateTime => dateTime.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
                DateTimeOffset dateTimeOffset => dateTimeOffset.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
                Enum enumValue => Convert.ToInt64(enumValue, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => $"'{value.ToString()!.Replace("'", "''", StringComparison.Ordinal)}'",
            };
    }

    private sealed class ParameterFinder(ParameterExpression parameter) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            if (node == parameter)
            {
                Found = true;
            }

            return Found ? node : base.Visit(node);
        }
    }
}
