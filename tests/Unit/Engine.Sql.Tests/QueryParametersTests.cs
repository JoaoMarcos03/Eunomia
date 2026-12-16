namespace Eunomia.Engine.Sql.Tests;

/// <summary>Query parameters <c>:name</c> (roadmap Q.7): the finder and the substitution.</summary>
public sealed class QueryParametersTests
{
    private static string[] Names(string sql, bool backslashEscapes = true) =>
        [.. QueryParameters.Find(sql, backslashEscapes).Select(p => p.Name)];

    private static string Quote(string v) => "'" + v.Replace("'", "''", StringComparison.Ordinal) + "'";

    [Fact]
    public void FindsNamedParametersWithTheirPositions()
    {
        var sql = "SELECT * FROM t WHERE id = :id AND name LIKE :Name_2";

        var found = QueryParameters.Find(sql);

        Assert.Equal(["id", "Name_2"], found.Select(p => p.Name));
        Assert.Equal(":id", sql.Substring(found[0].Start, found[0].Length));
        Assert.Equal(":Name_2", sql.Substring(found[1].Start, found[1].Length));
    }

    [Fact]
    public void FindsParametersInListsAndAtTheStartOrEnd()
    {
        Assert.Equal(["a", "b", "c"], Names("x IN(:a,:b)+:c"));
        Assert.Equal(["x"], Names(":x"));
        Assert.Equal(["_x1"], Names("LIMIT :_x1;"));
    }

    [Theory]
    [InlineData("SELECT ':a', \":b\", `:c`")]
    [InlineData("SELECT 'it\\'s :a'")]
    [InlineData("SELECT 'it''s :a'")]
    [InlineData("SELECT `a``:b`")]
    [InlineData("SELECT 1 -- :a\n")]
    [InlineData("SELECT 1 # :a")]
    [InlineData("SELECT /* :a */ 1")]
    [InlineData("SELECT /*! :a */ 1")]
    [InlineData("SELECT 1 /* :a")]
    [InlineData("SELECT a::int")]
    [InlineData("SET @a := 1")]
    [InlineData("SET @a:=1")]
    [InlineData("SELECT :1, :_")]
    [InlineData("lbl:LOOP")]
    [InlineData("SELECT @`x:y`, @'x:y'")]
    [InlineData("SELECT TIME '10:30'")]
    public void IgnoresWhatIsNotAParameter(string sql)
    {
        Assert.DoesNotContain(QueryParameters.Find(sql), p => p.Name != "_");
    }

    [Fact]
    public void ColonUnderscoreIsAParameterButDigitsAreNot()
    {
        Assert.Equal(["_"], Names("SELECT :1, :_"));
    }

    [Fact]
    public void FindsParametersAfterCommentsAndStrings()
    {
        Assert.Equal(["b"], Names("SELECT ':a' -- :x\n, :b"));
        Assert.Equal(["a"], Names("SELECT 1 --:a"));
        Assert.Equal(["v"], Names("SET @a := :v"));
        Assert.Equal(["n"], Names("SELECT a::int, :n"));
    }

    [Fact]
    public void BackslashModeDecidesWhereAStringEnds()
    {
        // With escapes, \' does not close the string; with NO_BACKSLASH_ESCAPES the string is 'C:\' and :a is outside.
        const string Sql = "SELECT 'C:\\', :a, ' :b'";

        Assert.Equal(["a"], Names(Sql, backslashEscapes: false));
        Assert.Equal(["b"], Names(Sql, backslashEscapes: true));
    }

    [Fact]
    public void NamesAreDistinctAndCaseInsensitive()
    {
        var names = QueryParameters.Names(QueryParameters.Find("SELECT :id, :b, :ID, :b"));

        Assert.Equal(["id", "b"], names);
    }

    [Theory]
    [InlineData("42", QueryParameterKind.Auto, false, "42")]
    [InlineData("-1.5e3", QueryParameterKind.Auto, false, "-1.5e3")]
    [InlineData(".5", QueryParameterKind.Auto, false, ".5")]
    [InlineData("007", QueryParameterKind.Text, false, "'007'")]
    [InlineData("1,5", QueryParameterKind.Auto, false, "'1,5'")]
    [InlineData("0x1F", QueryParameterKind.Auto, false, "'0x1F'")]
    [InlineData("O'Brien", QueryParameterKind.Auto, false, "'O''Brien'")]
    [InlineData("", QueryParameterKind.Auto, false, "''")]
    [InlineData("NOW()", QueryParameterKind.Raw, false, "NOW()")]
    [InlineData("x", QueryParameterKind.Text, true, "NULL")]
    [InlineData("x", QueryParameterKind.Raw, true, "NULL")]
    public void LiteralFollowsTheKind(string text, QueryParameterKind kind, bool isNull, string expected)
    {
        Assert.Equal(expected, QueryParameters.Literal(new QueryParameterValue(text, kind, isNull), Quote));
    }

    [Fact]
    public void SubstituteReplacesEveryOccurrenceWithTheDialectLiteral()
    {
        var values = new Dictionary<string, QueryParameterValue>
        {
            ["id"] = new("5"),
            ["name"] = new("a\\b"),
        };

        var sql = QueryParameters.Substitute("SELECT ':id', :id, :ID -- :id\n FROM t WHERE n = :Name", values, v => v.Contains('\\', StringComparison.Ordinal) ? "X'hex'" : Quote(v));

        Assert.Equal("SELECT ':id', 5, 5 -- :id\n FROM t WHERE n = X'hex'", sql);
    }

    [Fact]
    public void SubstituteLeavesUnknownNamesAndTextWithoutParameters()
    {
        var values = new Dictionary<string, QueryParameterValue> { ["a"] = new("1") };

        Assert.Equal("SELECT 1, :b", QueryParameters.Substitute("SELECT :a, :b", values, Quote));
        Assert.Equal("SELECT a::int", QueryParameters.Substitute("SELECT a::int", values, Quote));
    }

    [Fact]
    public void SubstituteUsesTheBackslashMode()
    {
        var values = new Dictionary<string, QueryParameterValue> { ["a"] = new("1") };

        Assert.Equal("SELECT 'C:\\', 1", QueryParameters.Substitute("SELECT 'C:\\', :a", values, Quote, backslashEscapes: false));
    }
}
