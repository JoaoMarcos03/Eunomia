using Eunomia.Engine.Sql.Splitting;

namespace Eunomia.Engine.Sql.Tests;

/// <summary>Splitter (FAM-Q02). The compatibility suite with 100+ HeidiSQL scripts is still pending (phase 0 golden files).</summary>
public sealed class SqlSplitterTests
{
    private static string[] Texts(string sql, string delimiter = ";") => [.. SqlSplitter.Split(sql, delimiter).Select(s => s.Text)];

    [Fact]
    public void SplitsOnTheDelimiter()
    {
        Assert.Equal(["SELECT 1", "SELECT 2"], Texts("SELECT 1; SELECT 2"));
        Assert.Equal(["SELECT 1"], Texts("SELECT 1;;;"));
    }

    [Fact]
    public void DelimiterInsideStringsDoesNotCount()
    {
        var sql = "SELECT 'a;b', \"c;d\", `e;f`, 'it\\'s;', 'x''y;'; SELECT 3";

        Assert.Equal(["SELECT 'a;b', \"c;d\", `e;f`, 'it\\'s;', 'x''y;'", "SELECT 3"], Texts(sql));
    }

    [Fact]
    public void DelimiterInsideCommentsDoesNotCount()
    {
        var sql = "SELECT 1 -- c; c\n; SELECT 2 # x;y\n; /* ; */ SELECT 3";

        Assert.Equal(["SELECT 1 -- c; c", "SELECT 2 # x;y", "/* ; */ SELECT 3"], Texts(sql));
    }

    [Fact]
    public void TwoHyphensWithoutSpaceAreNotAComment()
    {
        Assert.Equal(["SELECT 1--2", "SELECT 3"], Texts("SELECT 1--2; SELECT 3"));
    }

    [Fact]
    public void DelimiterChangesTheDelimiterAndIsNotSent()
    {
        var sql = "DELIMITER //\nCREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END //\ndelimiter ;\nSELECT 3;";

        var statements = SqlSplitter.Split(sql);

        Assert.Equal(["CREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END", "SELECT 3"], statements.Select(s => s.Text));
        Assert.Equal(["//", ";"], statements.Select(s => s.Delimiter));
        Assert.Equal([2, 4], statements.Select(s => s.Line));
    }

    [Fact]
    public void OnlyCommentsAreNotSentButConditionalOnesAre()
    {
        Assert.Equal(["SELECT 1"], Texts("SELECT 1;\n-- end\n/* nothing */\n"));
        Assert.Equal(["/*!40101 SET NAMES utf8 */", "/*M!100100 SET x = 1 */"], Texts("/*!40101 SET NAMES utf8 */;\n/*M!100100 SET x = 1 */;"));
    }

    [Fact]
    public void PositionsAndLines()
    {
        var sql = "\n\n  SELECT 1;\nSELECT\n2;";

        var statements = SqlSplitter.Split(sql);

        Assert.Equal((4, 12, 3), (statements[0].Start, statements[0].End, statements[0].Line));
        Assert.Equal("SELECT\n2", statements[1].Text);
        Assert.Equal(4, statements[1].Line);
        Assert.Equal("SELECT 1", sql[statements[0].Start..statements[0].End]);
    }

    [Fact]
    public void LineBreaksInStringsCountForTheLines()
    {
        var statements = SqlSplitter.Split("SELECT 'a\nb';\nSELECT 2;");

        Assert.Equal(3, statements[1].Line);
    }

    [Fact]
    public void StatementAtTheCaretOrThePreviousOne()
    {
        var sql = "SELECT 1;\n\nSELECT 2;\n";
        var statements = SqlSplitter.Split(sql);

        Assert.Equal("SELECT 1", SqlSplitter.StatementAt(statements, 3)!.Text);
        Assert.Equal("SELECT 2", SqlSplitter.StatementAt(statements, sql.IndexOf("2", StringComparison.Ordinal))!.Text);
        Assert.Equal("SELECT 1", SqlSplitter.StatementAt(statements, 10)!.Text);
        Assert.Equal("SELECT 2", SqlSplitter.StatementAt(statements, sql.Length)!.Text);
        Assert.Null(SqlSplitter.StatementAt([], 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("/*")]
    [InlineData("--")]
    [InlineData("#")]
    [InlineData("'")]
    [InlineData("a b")]
    public void InvalidDelimiters(string delimiter)
    {
        Assert.False(SqlSplitter.IsValidDelimiter(delimiter));
        Assert.Throws<ArgumentException>(() => SqlSplitter.Split("SELECT 1", delimiter));
    }

    [Fact]
    public void UnterminatedStringStaysInOneStatement()
    {
        Assert.Equal(["SELECT 'abc; SELECT 2"], Texts("SELECT 'abc; SELECT 2"));
    }

    [Fact]
    public void BackslashEscapesFollowTheSqlMode()
    {
        const string sql = @"SELECT 'C:\'; SELECT 2; SELECT '\'";

        Assert.Equal([sql], [.. SqlSplitter.Split(sql).Select(s => s.Text)]);
        Assert.Equal([@"SELECT 'C:\'", "SELECT 2", @"SELECT '\'"], [.. SqlSplitter.Split(sql, backslashEscapes: false).Select(s => s.Text)]);
    }

    [Fact]
    public void BackslashBeforeTheClosingQuoteEndsTheStringOnlyWithNoBackslashEscapes()
    {
        const string sql = @"'C:\'; SELECT 1";

        Assert.Equal([@"'C:\'", "SELECT 1"], [.. SqlSplitter.Split(sql, backslashEscapes: false).Select(s => s.Text)]);
        Assert.Equal([sql], [.. SqlSplitter.Split(sql).Select(s => s.Text)]);
    }

    [Fact]
    public void MultiCharacterDelimiter()
    {
        Assert.Equal(["SELECT 1", "SELECT 2"], Texts("SELECT 1 $$ SELECT 2 $$", "$$"));
    }
}
