using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using System.Reflection;

namespace DBN.DatabaseManager.Abstractions
{
    /// <summary>
    /// Translates a filter expression into a parameterized SELECT. Values are never written into the SQL text.
    /// </summary>
    internal sealed class SqlBuilderExpression
    {
        private readonly string _parameterPrefix;
        private readonly bool _guidsAreText;

        /// <summary>The values of the parameters p0, p1, ... in the generated SQL.</summary>
        public List<object?> Values { get; } = [];

        public string Sql { get; }

        private SqlBuilderExpression(string table, Expression filter, string parameterPrefix, bool guidsAreText)
        {
            _guidsAreText = guidsAreText;
            _parameterPrefix = parameterPrefix;
            Sql = $"SELECT * FROM {table} WHERE {VisitPredicate(filter)}";
        }

        public static SqlBuilderExpression Build<T>(Expression<Func<T, bool>> expr, string parameterPrefix, bool guidsAreText)
        {
            return new SqlBuilderExpression(GetTableName(typeof(T)), expr.Body, parameterPrefix, guidsAreText);
        }

        private static string GetTableName(Type type)
        {
            var attribute = type.GetCustomAttribute<TableAttribute>();

            if (attribute == null)
            {
                return type.Name.ToUpperInvariant();
            }

            return string.IsNullOrEmpty(attribute.Schema) ? attribute.Name : $"{attribute.Schema}.{attribute.Name}";
        }

        /// <summary>Visits an expression that is used as a condition.</summary>
        private string VisitPredicate(Expression expr)
        {
            expr = StripConvert(expr);

            if (!ReferencesRow(expr))
            {
                return Evaluate(expr) is true ? "1=1" : "1=0";
            }

            switch (expr)
            {
                case BinaryExpression { NodeType: ExpressionType.AndAlso } and:
                    return $"({VisitPredicate(and.Left)} AND {VisitPredicate(and.Right)})";

                case BinaryExpression { NodeType: ExpressionType.OrElse } or:
                    return $"({VisitPredicate(or.Left)} OR {VisitPredicate(or.Right)})";

                case BinaryExpression comparison:
                    return VisitComparison(comparison);

                case UnaryExpression { NodeType: ExpressionType.Not } not:
                    return $"(NOT {VisitPredicate(not.Operand)})";

                case MemberExpression { Member.Name: nameof(Nullable<int>.HasValue), Expression: { } inner } when Nullable.GetUnderlyingType(inner.Type) != null:
                    return $"({VisitColumn(inner)} IS NOT NULL)";

                case MemberExpression member:
                    return $"({VisitColumn(member)} = 1)";

                default:
                    throw Unsupported(expr);
            }
        }

        private string VisitComparison(BinaryExpression b)
        {
            string op = b.NodeType switch
            {
                ExpressionType.Equal => "=",
                ExpressionType.NotEqual => "<>",
                ExpressionType.GreaterThan => ">",
                ExpressionType.GreaterThanOrEqual => ">=",
                ExpressionType.LessThan => "<",
                ExpressionType.LessThanOrEqual => "<=",
                _ => throw new NotSupportedException($"Binary operator {b.NodeType} not supported")
            };

            string? left = VisitOperand(b.Left);
            string? right = VisitOperand(b.Right);

            // SQL never matches "= NULL"
            if (op is "=" or "<>" && (left == null || right == null))
            {
                return $"({left ?? right} IS {(op == "=" ? "" : "NOT ")}NULL)";
            }

            return $"({left ?? "NULL"} {op} {right ?? "NULL"})";
        }

        /// <summary>Returns the SQL for one side of a comparison, or null when that side is a null value.</summary>
        private string? VisitOperand(Expression expr)
        {
            if (ReferencesRow(expr))
            {
                return VisitColumn(expr);
            }

            var value = Evaluate(expr);

            if (value == null || value is DBNull)
            {
                return null;
            }

            if (value is bool flag)
            {
                return flag ? "1" : "0";
            }

            Values.Add(value);

            // SQLite compares text case-sensitively, and GUIDs are stored in either case depending on who wrote them.
            var collation = _guidsAreText && value is Guid ? " COLLATE NOCASE" : "";

            return $"{_parameterPrefix}p{Values.Count - 1}{collation}";
        }

        private static string VisitColumn(Expression expr)
        {
            expr = StripConvert(expr);

            if (expr is not MemberExpression { Expression: { } owner } member)
            {
                throw Unsupported(expr);
            }

            if (StripConvert(owner) is ParameterExpression)
            {
                return member.Member.GetCustomAttribute<MapsToAttribute>()?.ColumnName ?? member.Member.Name.ToUpperInvariant();
            }

            // row.NullableColumn.Value
            if (member.Member.Name == nameof(Nullable<int>.Value) && Nullable.GetUnderlyingType(owner.Type) != null)
            {
                return VisitColumn(owner);
            }

            throw new NotSupportedException($"Member '{member.Member.Name}' is not supported in the SQL builder. Use the columns of the model directly.");
        }

        private static Expression StripConvert(Expression expr)
        {
            while (expr is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
            {
                expr = convert.Operand;
            }

            return expr;
        }

        private static NotSupportedException Unsupported(Expression expr)
        {
            return new NotSupportedException(expr is MethodCallExpression call
                ? $"Method '{call.Method.Name}' is not supported in the SQL builder. Use only simple binary comparisons and literal values."
                : $"Expression type {expr.NodeType} not supported");
        }

        /// <summary>Computes a value that does not depend on the row, such as a constant or a captured variable.</summary>
        private static object? Evaluate(Expression expr)
        {
            switch (expr)
            {
                case ConstantExpression constant:
                    return constant.Value;

                // Captured variables are fields of a closure object. Reading them directly avoids compiling a lambda.
                case MemberExpression { Member: FieldInfo field } member:
                    return field.GetValue(member.Expression == null ? null : Evaluate(member.Expression));

                case UnaryExpression { NodeType: ExpressionType.Convert, Method: null } convert when IsSameValue(convert.Operand.Type, convert.Type):
                    return Evaluate(convert.Operand);

                default:
                    return Expression.Lambda<Func<object?>>(Expression.Convert(expr, typeof(object))).Compile(preferInterpretation: true)();
            }
        }

        // Boxing, T to T?, and enum to its integer type leave the value as it is.
        private static bool IsSameValue(Type from, Type to)
        {
            from = Nullable.GetUnderlyingType(from) ?? from;
            to = Nullable.GetUnderlyingType(to) ?? to;

            return from == to || to == typeof(object) || (from.IsEnum && Enum.GetUnderlyingType(from) == to);
        }

        private static bool ReferencesRow(Expression expr)
        {
            var finder = new RowReferenceFinder();
            finder.Visit(expr);
            return finder.Found;
        }

        private sealed class RowReferenceFinder : ExpressionVisitor
        {
            public bool Found { get; private set; }

            public override Expression? Visit(Expression? node) => Found ? node : base.Visit(node);

            protected override Expression VisitParameter(ParameterExpression node)
            {
                Found = true;
                return node;
            }
        }
    }
}
