using Eunomia.Drivers.Abstractions;
using Eunomia.Engine.Metadata;

namespace Eunomia.App.Search;

/// <summary>
/// A quick open entry (roadmap Q.6): a database (<see cref="Object"/> <c>null</c>) or an object of a database, in an open
/// session. <see cref="Name"/> is what is matched; the session and database are shown next to it.
/// </summary>
public sealed record QuickOpenItem(Guid SessionId, string Session, string Database, DbObjectRef? Object = null)
{
    public string Name => Object?.Name ?? Database;

    public bool IsDatabase => Object is null;

    /// <summary>Kind as shown in the list ("table", "view", "procedure"…, "database").</summary>
    public string KindLabel => Object?.Kind switch
    {
        null => "database",
        DbObjectKind.MaterializedView => "materialized view",
        { } kind => kind.ToString().ToLowerInvariant(),
    };

    /// <summary>Where the entry lives: the session and, for objects, the database.</summary>
    public string Location => IsDatabase ? Session : Session + " › " + Database;
}

/// <summary>A match with its score (higher is better).</summary>
public sealed record QuickOpenMatch(QuickOpenItem Item, int Score);

/// <summary>
/// Quick open search (Ctrl+Shift+O; roadmap Q.6): fuzzy matching of object and database names. The typed letters must
/// appear in the name in order (a subsequence, case-insensitive); the score rewards the start of the name, the start of a
/// word (after <c>_</c>, <c>-</c>, <c>.</c>, a space, a digit run or a camelCase hump) and consecutive letters, and
/// takes a point for every letter skipped (at most three per gap). A dot in the query splits it: the part before it is matched against the
/// database, the part after it against the name (<c>shop.ord</c> finds <c>orders</c> in <c>shop</c>). Ties go to the
/// shorter name, then tables before views before routines, then by name. Pure and allocation-light: it runs on every
/// keystroke over the cached metadata of every open session.
/// </summary>
public static class QuickOpenSearch
{
    private const int MatchPoint = 1;
    private const int PrefixBonus = 10;
    private const int BoundaryBonus = 8;
    private const int ConsecutiveBonus = 3;

    /// <summary>Most a gap costs, however long: a word start far into the name still wins over scattered letters.</summary>
    private const int MaxGapPenalty = 3;
    private const int ExactBonus = 100;
    private const int StartsWithBonus = 20;

    /// <summary>
    /// The entries of the sessions' metadata caches: every cached database and the objects of the databases already
    /// loaded (by the tree, completion or the Database tab). It reads only what is cached: nothing goes to the server.
    /// </summary>
    public static IReadOnlyList<QuickOpenItem> Collect(IEnumerable<(Guid Id, string Name, MetadataCache Metadata)> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var items = new List<QuickOpenItem>();
        foreach (var (id, name, metadata) in sessions)
        {
            foreach (var database in metadata.CachedDatabases ?? [])
            {
                items.Add(new QuickOpenItem(id, name, database));
                if (metadata.CachedObjects(database) is { } objects)
                {
                    items.AddRange(objects.Objects.Select(o => new QuickOpenItem(id, name, database, o.Ref)));
                }
            }
        }
        return items;
    }

    /// <summary>The best matches, best first. An empty query lists the entries as they are (up to <paramref name="max"/>).</summary>
    public static IReadOnlyList<QuickOpenMatch> Filter(IEnumerable<QuickOpenItem> items, string? query, int max = 100)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        var text = (query ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal);
        if (text.Length == 0)
        {
            return [.. items.Take(max).Select(i => new QuickOpenMatch(i, 0))];
        }
        var dot = text.LastIndexOf('.');
        var databasePart = dot >= 0 ? text[..dot] : string.Empty;
        var namePart = dot >= 0 ? text[(dot + 1)..] : text;
        var matches = new List<QuickOpenMatch>();
        foreach (var item in items)
        {
            if (Match(item, databasePart, namePart) is { } score)
            {
                matches.Add(new QuickOpenMatch(item, score));
            }
        }
        return [.. matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Item.Name.Length)
            .ThenBy(m => KindOrder(m.Item))
            .ThenBy(m => m.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Item.Session, StringComparer.CurrentCultureIgnoreCase)
            .Take(max)];
    }

    private static int? Match(QuickOpenItem item, string databasePart, string namePart)
    {
        if (databasePart.Length == 0)
        {
            return Score(item.Name, namePart);
        }
        // "db.name": a database entry matches on the first part alone, with an empty name part ("shop.").
        if (item.IsDatabase)
        {
            return namePart.Length == 0 ? Score(item.Database, databasePart) : null;
        }
        if (Score(item.Database, databasePart) is not { } db)
        {
            return null;
        }
        if (namePart.Length == 0)
        {
            return db;
        }
        return Score(item.Name, namePart) is { } name ? db + name : null;
    }

    /// <summary>
    /// Score of <paramref name="query"/> in <paramref name="candidate"/>, or <c>null</c> when the letters are not a
    /// subsequence of the name. The best alignment is found by dynamic programming (O(name × query)).
    /// </summary>
    public static int? Score(string candidate, string query)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(query);
        var n = candidate.Length;
        var m = query.Length;
        if (m == 0)
        {
            return 0;
        }
        if (m > n || !IsSubsequence(candidate, query))
        {
            return null;
        }
        // previous[j]: best score with query[i - 1] matched at candidate[j] (int.MinValue = impossible).
        var previous = new int[n];
        var current = new int[n];
        for (var j = 0; j < n; j++)
        {
            // Letters before the first match cost a point each, as gaps do.
            previous[j] = Same(candidate[j], query[0]) ? Bonus(candidate, j) - Math.Min(j, MaxGapPenalty) : int.MinValue;
        }
        for (var i = 1; i < m; i++)
        {
            // far = best previous[k] with a gap of MaxGapPenalty letters or more before j (k <= j - 1 - MaxGapPenalty).
            var far = int.MinValue;
            for (var j = 0; j < n; j++)
            {
                if (j - 1 - MaxGapPenalty >= 0)
                {
                    far = Math.Max(far, previous[j - 1 - MaxGapPenalty]);
                }
                var value = int.MinValue;
                if (j > 0 && Same(candidate[j], query[i]))
                {
                    var bonus = Bonus(candidate, j);
                    if (previous[j - 1] != int.MinValue)
                    {
                        value = previous[j - 1] + bonus + ConsecutiveBonus;
                    }
                    for (var gap = 1; gap < MaxGapPenalty && j - 1 - gap >= 0; gap++)
                    {
                        if (previous[j - 1 - gap] != int.MinValue)
                        {
                            value = Math.Max(value, previous[j - 1 - gap] - gap + bonus);
                        }
                    }
                    if (far != int.MinValue)
                    {
                        value = Math.Max(value, far - MaxGapPenalty + bonus);
                    }
                }
                current[j] = value;
            }
            (previous, current) = (current, previous);
        }
        var score = previous.Max();
        if (score == int.MinValue)
        {
            return null;
        }
        if (candidate.Length == query.Length && candidate.Equals(query, StringComparison.OrdinalIgnoreCase))
        {
            score += ExactBonus;
        }
        else if (candidate.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            score += StartsWithBonus;
        }
        return score;
    }

    private static bool IsSubsequence(string candidate, string query)
    {
        var i = 0;
        foreach (var c in candidate)
        {
            if (Same(c, query[i]) && ++i == query.Length)
            {
                return true;
            }
        }
        return false;
    }

    private static bool Same(char a, char b) => a == b || char.ToUpperInvariant(a) == char.ToUpperInvariant(b);

    private static int Bonus(string candidate, int j)
    {
        if (j == 0)
        {
            return MatchPoint + PrefixBonus;
        }
        return IsBoundary(candidate[j - 1], candidate[j]) ? MatchPoint + BoundaryBonus : MatchPoint;
    }

    private static bool IsBoundary(char before, char c) =>
        before is '_' or '-' or '.' or ' ' or '$'
        || (char.IsLower(before) && char.IsUpper(c))
        || (char.IsDigit(before) != char.IsDigit(c) && char.IsLetterOrDigit(before));

    private static int KindOrder(QuickOpenItem item) => item.Object?.Kind switch
    {
        DbObjectKind.Table => 0,
        DbObjectKind.View or DbObjectKind.MaterializedView => 1,
        DbObjectKind.Procedure or DbObjectKind.Function => 2,
        DbObjectKind.Trigger => 3,
        DbObjectKind.Event => 4,
        null => 5,
        _ => 6,
    };
}
