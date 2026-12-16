using System.Text;

namespace Eunomia.Engine.Sql;

/// <summary>A <c>:name</c> parameter in the text: the position of the colon, the length with the name, and the name.</summary>
public readonly record struct QueryParameter(int Start, int Length, string Name);

/// <summary>How a parameter's value goes into the SQL.</summary>
public enum QueryParameterKind
{
    /// <summary>A valid number goes as is, anything else as a text literal.</summary>
    Auto,

    /// <summary>Always a text literal (<c>'007'</c>, not <c>7</c>).</summary>
    Text,

    /// <summary>The text goes into the SQL as typed (an expression, a column, <c>NOW()</c>).</summary>
    Raw,
}

/// <summary>Value typed for a parameter in the Query parameters dialog.</summary>
public sealed record QueryParameterValue(string Text, QueryParameterKind Kind = QueryParameterKind.Auto, bool IsNull = false);

/// <summary>
/// Query parameters of the SQL editor (roadmap Q.7): <c>:name</c>, with the name <c>[A-Za-z_][A-Za-z0-9_]*</c>, outside
/// strings, quoted identifiers and comments. <c>::</c> (a cast in other dialects) and <c>:=</c> (assignment, as in
/// <c>@a := 1</c>) are not parameters, nor is <c>:1</c>, nor a colon right after a word (the label in <c>lbl:LOOP</c>).
/// The values are put in the text as literals before it is sent; the server never sees the names.
/// </summary>
public static class QueryParameters
{
    /// <summary>The parameters of <paramref name="sql"/>, in order.</summary>
    /// <param name="sql">The text.</param>
    /// <param name="backslashEscapes">The session reads a backslash in a string as an escape (no <c>NO_BACKSLASH_ESCAPES</c>).</param>
    public static IReadOnlyList<QueryParameter> Find(string sql, bool backslashEscapes = true)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var found = new List<QueryParameter>();
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (c is '\'' or '"' or '`')
            {
                i = SkipQuoted(sql, i, backslashEscapes && c != '`');
            }
            else if (c == '#' || (c == '-' && At(sql, i + 1) == '-' && (i + 2 >= sql.Length || char.IsWhiteSpace(sql[i + 2]))))
            {
                var end = sql.IndexOf('\n', i);
                i = end < 0 ? sql.Length : end + 1;
            }
            else if (c == '/' && At(sql, i + 1) == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 2;
            }
            else if (c == '@')
            {
                // @var, @@var and @`quoted` (the quoted forms are skipped as quotes on the next pass).
                i++;
                while (i < sql.Length && (IsWordChar(sql[i]) || sql[i] is '@' or '.'))
                {
                    i++;
                }
            }
            else if (c == ':')
            {
                var next = At(sql, i + 1);
                if (next is ':' or '=')
                {
                    i += 2;
                    continue;
                }
                if (IsNameStart(next) && (i == 0 || !IsWordChar(sql[i - 1])))
                {
                    var end = i + 2;
                    while (end < sql.Length && IsNameChar(sql[end]))
                    {
                        end++;
                    }
                    found.Add(new QueryParameter(i, end - i, sql[(i + 1)..end]));
                    i = end;
                    continue;
                }
                i++;
            }
            else if (IsWordChar(c))
            {
                while (i < sql.Length && IsWordChar(sql[i]))
                {
                    i++;
                }
            }
            else
            {
                i++;
            }
        }
        return found;
    }

    /// <summary>The distinct names of <paramref name="parameters"/>, case-insensitive, in the order they first appear.</summary>
    public static IReadOnlyList<string> Names(IEnumerable<QueryParameter> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. parameters.Select(p => p.Name).Where(seen.Add)];
    }

    /// <summary>
    /// The text with each parameter replaced by the literal of its value (names compared case-insensitively). A name
    /// without a value is left as is.
    /// </summary>
    /// <param name="sql">The text.</param>
    /// <param name="values">Value of each name.</param>
    /// <param name="stringLiteral">The session dialect's text literal (<c>IDialect.StringLiteral</c>).</param>
    /// <param name="backslashEscapes">As in <see cref="Find"/>.</param>
    public static string Substitute(string sql, IReadOnlyDictionary<string, QueryParameterValue> values, Func<string, string> stringLiteral, bool backslashEscapes = true)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(stringLiteral);
        var parameters = Find(sql, backslashEscapes);
        if (parameters.Count == 0)
        {
            return sql;
        }
        var lookup = new Dictionary<string, QueryParameterValue>(values, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder(sql.Length + 16);
        var last = 0;
        foreach (var p in parameters)
        {
            if (!lookup.TryGetValue(p.Name, out var value))
            {
                continue;
            }
            sb.Append(sql, last, p.Start - last).Append(Literal(value, stringLiteral));
            last = p.Start + p.Length;
        }
        return sb.Append(sql, last, sql.Length - last).ToString();
    }

    /// <summary>
    /// SQL for a value: <c>NULL</c>; the text as typed (raw SQL); a number as is (unless marked as text); otherwise
    /// <paramref name="stringLiteral"/>.
    /// </summary>
    public static string Literal(QueryParameterValue value, Func<string, string> stringLiteral)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(stringLiteral);
        return value switch
        {
            { IsNull: true } => "NULL",
            { Kind: QueryParameterKind.Raw } => value.Text,
            { Kind: QueryParameterKind.Auto } when SqlLiterals.Number().IsMatch(value.Text) => value.Text,
            _ => stringLiteral(value.Text),
        };
    }

    private static int SkipQuoted(string sql, int i, bool backslashEscapes)
    {
        var quote = sql[i];
        i++;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (backslashEscapes && c == '\\')
            {
                i += 2;
                continue;
            }
            if (c == quote)
            {
                if (At(sql, i + 1) == quote)
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return sql.Length;
    }

    private static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c == '_';

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    private static char At(string text, int i) => (uint)i < (uint)text.Length ? text[i] : '\0';
}
