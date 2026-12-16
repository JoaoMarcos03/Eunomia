using System.Text;
using Eunomia.Engine.Sql.Splitting;

namespace Eunomia.Engine.Sql.Tests;

/// <summary>Streaming splitter: the same result as <see cref="SqlSplitter"/> with any chunk size, and resume.</summary>
public sealed class StreamingSqlSplitterTests
{
    private static readonly string[] Scripts =
    [
        "SELECT 1; SELECT 2;\nSELECT 3",
        "INSERT INTO t VALUES ('a;b', \"c;d\", `e;f`);\nSELECT 'it''s', 'x\\'y;', \"q\"\"r;\";\n",
        "-- comment; with a semicolon\nSELECT 1; # another;\nSELECT 2 /* block ; \n continues; */ ;\n--\nSELECT 3;--x\nSELECT 4",
        "SET @a = 1;\nDELIMITER //\nCREATE PROCEDURE p()\nBEGIN\n  SELECT 1;\n  SELECT 2;\nEND//\nDELIMITER ;\nCALL p();\n",
        "  DELIMITER $$\r\nSELECT 1; SELECT 2$$\r\n\tdelimiter ;\r\nSELECT 3;\r\n",
        "SELECT 1; DELIMITER //\nSELECT 2;",
        "/*!40101 SET NAMES utf8 */;\n/* just a comment */;\n;;\nSELECT '\n;\n';\n",
        "DELIMITER\nSELECT 1;\nDELIMITERX //\nSELECT 2;\nDELIMITER '\nSELECT 3;",
        "SELECT 'open; no end",
        "SELECT 1 /* open ; ",
        "SELECT a-b; SELECT a--b;\nSELECT c- -d; SELECT 1 --",
        "SELECT '\\\\'; SELECT '\\\n;'; SELECT `a\\`;",
        "DELIMITER ;;\nSELECT 1;;\nSELECT 2;\nSELECT 3;;\nDELIMITER ;\nSELECT 4;",
        "SELECT 1;\n\n\n  SELECT 2  ;  \n\t-- end\n",
        "DELIMITER //",
        "SELECT 'ação', \"€\"; SELECT `ü`;",
    ];

    public static TheoryData<int, int> Cases()
    {
        var data = new TheoryData<int, int>();
        for (var s = 0; s < Scripts.Length; s++)
        {
            foreach (var chunk in new[] { 1, 2, 3, 5, 8, 64, 100_000 })
            {
                data.Add(s, chunk);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void SameAsTheSplitterWithAnyChunkSize(int script, int chunk)
    {
        var text = Scripts[script];
        var expected = SqlSplitter.Split(text);
        var actual = SplitInChunks(text, chunk, new StreamingSqlSplitter());

        Assert.Equal(expected.Select(e => (e.Text, (long)e.Start, (long)e.End, (long)e.Line, e.Delimiter)), actual.Select(a => (a.Text, a.Start, a.End, a.Line, a.Delimiter)));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ResumingAtEachPointGivesTheMissingSequence(int script, int chunk)
    {
        var text = Scripts[script];
        var all = SplitInChunks(text, 100_000, new StreamingSqlSplitter());
        for (var i = 0; i < all.Count; i++)
        {
            var next = all[i].Next;
            var rest = SplitInChunks(text[(int)next.Offset..], chunk, new StreamingSqlSplitter(next));
            Assert.Equal(all.Skip(i + 1), rest);
        }
    }

    [Fact]
    public void DelimiterSurvivesTheChunkBoundary()
    {
        // HeidiSQL's bug (appendix B §4.3): DELIMITER is lost when the 20 MB block ends inside it.
        var body = new StringBuilder("DELIMITER //\n");
        for (var i = 0; i < 200; i++)
        {
            body.Append("CREATE PROCEDURE p").Append(i).Append("() BEGIN SELECT 1; SELECT 2; END//\n");
        }
        var statements = SplitInChunks(body.ToString(), 4096, new StreamingSqlSplitter());

        Assert.Equal(200, statements.Count);
        Assert.All(statements, s => Assert.Equal("//", s.Delimiter));
        Assert.All(statements, s => Assert.EndsWith("END", s.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void ResumingAfterADelimiterLineUsesTheNewDelimiter()
    {
        const string text = "SELECT 1\nDELIMITER //\nSELECT 2; SELECT 3//\n";
        var all = SplitInChunks(text, 100_000, new StreamingSqlSplitter());

        Assert.Equal(["SELECT 1", "SELECT 2; SELECT 3"], all.Select(s => s.Text));
        Assert.Equal(";", all[0].Delimiter);
        Assert.Equal("//", all[0].Next.Delimiter);
        Assert.Equal(text.IndexOf("\nSELECT 2", StringComparison.Ordinal), all[0].Next.Offset);
        Assert.Equal(2, all[0].Next.Line);
    }

    [Fact]
    public void OnlyTheUnfinishedStatementStaysInMemory()
    {
        var splitter = new StreamingSqlSplitter();
        var output = new List<StreamedStatement>();
        var row = "INSERT INTO t VALUES (1, 'abcdefghij');\n";
        for (var i = 0; i < 10_000; i++)
        {
            splitter.Append(row, output);
        }
        splitter.Append("SELECT 'por acabar", output);

        Assert.Equal(10_000, output.Count);
        Assert.Equal("SELECT 'por acabar".Length + 1, splitter.PendingLength);
        Assert.Equal((long)row.Length * 9_999, output[^1].Start);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(100)]
    public void BackslashBeforeTheClosingQuoteEndsTheStringOnlyWithNoBackslashEscapes(int chunk)
    {
        const string sql = @"'C:\'; SELECT 1";

        var off = SplitInChunks(sql, chunk, new StreamingSqlSplitter(";", backslashEscapes: false));
        Assert.Equal([@"'C:\'", "SELECT 1"], [.. off.Select(s => s.Text)]);
        Assert.False(off[0].Next.BackslashEscapes);
        // Without NO_BACKSLASH_ESCAPES the string is still open: one statement, up to the end of the text.
        Assert.Equal([sql], [.. SplitInChunks(sql, chunk, new StreamingSqlSplitter()).Select(s => s.Text)]);
    }

    [Fact]
    public void ResumePointKeepsNoBackslashEscapes()
    {
        const string text = @"SELECT 1; SELECT 'C:\'; SELECT 2";
        var first = SplitInChunks(text, 100, new StreamingSqlSplitter(";", backslashEscapes: false))[0];
        var resumed = new StreamingSqlSplitter(first.Next);

        Assert.False(resumed.BackslashEscapes);
        Assert.Equal([@"SELECT 'C:\'", "SELECT 2"], [.. SplitInChunks(text[(int)first.Next.Offset..], 3, resumed).Select(s => s.Text)]);
    }

    private static List<StreamedStatement> SplitInChunks(string text, int chunk, StreamingSqlSplitter splitter)
    {
        var output = new List<StreamedStatement>();
        for (var i = 0; i < text.Length; i += chunk)
        {
            splitter.Append(text.AsSpan(i, Math.Min(chunk, text.Length - i)), output);
        }
        splitter.Complete(output);
        return output;
    }

    [Fact]
    public void InvalidStartDelimiterAndSecondCompleteAreHandled()
    {
        Assert.Throws<ArgumentException>(() => new StreamingSqlSplitter(new SplitterPosition(0, 1, " ")));
        var splitter = new StreamingSqlSplitter();
        var output = new List<StreamedStatement>();
        splitter.Append("SELECT 1", output);
        splitter.Complete(output);
        splitter.Complete(output);
        Assert.Single(output);
    }

    [Fact]
    public void AWordThatStartsWithDelimiterIsNotTheCommand()
    {
        var statements = SplitInChunks("DELIMITERX = 1;\nSELECT 2;", 4, new StreamingSqlSplitter());
        Assert.Equal(["DELIMITERX = 1", "SELECT 2"], statements.Select(s => s.Text));
    }
}
