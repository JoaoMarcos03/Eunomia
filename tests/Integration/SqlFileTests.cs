using System.Globalization;
using System.Text;
using Eunomia.App.Transfer;
using Eunomia.Drivers.MySql;
using Eunomia.Engine.Execution;
using Eunomia.Engine.Transfer;
using MySqlConnector;

namespace Eunomia.Integration.Tests;

/// <summary>Streaming Run SQL file (phase 8; 27.1 #21; PR-14): blocks, DELIMITER, batch, errors and resume.</summary>
public sealed class SqlFileTests : IAsyncLifetime
{
    private SessionHost _host = null!;
    private string _database = string.Empty;
    private string _directory = string.Empty;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        if (TestServer.ConnectionString is null)
        {
            return;
        }
        var password = new MySqlConnectionStringBuilder(TestServer.ConnectionString).Password;
        _host = new SessionHost(new SessionConnectionSettings("it", TestServer.Options()) { KeepAlive = null }, new SessionServices
        {
            Provider = new MySqlProvider(),
            ResolveSecret = (_, _) => ValueTask.FromResult(password),
        });
        await _host.ConnectAsync(Ct);
        _database = "eunomia_sf_" + Guid.NewGuid().ToString("N")[..8];
        _directory = Path.Combine(Path.GetTempPath(), "eunomia-it", "sqlfile-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_directory);
        await ExecAsync($"CREATE DATABASE `{_database}` CHARACTER SET utf8mb4");
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await ExecAsync($"DROP DATABASE IF EXISTS `{_database}`");
            await _host.DisposeAsync();
        }
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private Task ExecAsync(string sql) => _host.RunPrimaryAsync((h, ct) => h.ExecuteNonQueryAsync(sql, ct), CancellationToken.None);

    private async Task<string?> ScalarAsync(string sql) =>
        Convert.ToString(await _host.RunPrimaryAsync((h, ct) => h.ExecuteScalarAsync(sql, ct), Ct), CultureInfo.InvariantCulture);

    /// <summary>Script with DELIMITER, comments, text with accents and quotes, and <paramref name="rows"/> INSERTs.</summary>
    private static string Script(int rows, string? broken = null)
    {
        var sb = new StringBuilder();
        sb.Append("-- header; with a semicolon\r\n/*!40101 SET NAMES utf8mb4 */;\r\n");
        sb.Append("CREATE TABLE t (id INT PRIMARY KEY, txt VARCHAR(100)) ENGINE=InnoDB;\r\n");
        sb.Append("DELIMITER //\r\nCREATE PROCEDURE p()\r\nBEGIN\r\n  SELECT 'a;b';\r\n  SELECT 2;\r\nEND//\r\nDELIMITER ;\r\n");
        for (var i = 1; i <= rows; i++)
        {
            if (broken is not null && i == rows / 2)
            {
                sb.Append(broken).Append("\r\n");
            }
            sb.Append(CultureInfo.InvariantCulture, $"INSERT INTO t VALUES ({i}, 'ação \"{i}\"; it''s # not -- a comment');\r\n");
        }
        sb.Append("# end\r\n");
        return sb.ToString();
    }

    private string Write(string name, string text, bool bom = false)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, text, new UTF8Encoding(bom));
        return path;
    }

    private SqlFileRequest Request(string path) => new() { Path = path, Database = _database, Session = "it" };

    [Fact]
    public async Task SmallBlocksLoseNeitherTheDelimiterNorTheAccents()
    {
        TestServer.RequireServer();
        var path = Write("script.sql", Script(300), bom: true);
        var progress = new List<SqlFileProgress>();
        // 37 bytes: the boundaries fall inside the DELIMITER, the strings and the 2-byte characters.
        var result = await new SqlFileJob(_host, Request(path)) { ChunkSize = 37 }.RunAsync(new SyncProgress<SqlFileProgress>(progress.Add), Ct);

        Assert.True(result.Completed);
        Assert.Equal(0, result.Errors);
        Assert.Equal(303, result.Statements);
        Assert.Equal(300, result.AffectedRows);
        Assert.Equal(new FileInfo(path).Length, result.BytesRead);
        Assert.Equal("300", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.t"));
        Assert.Equal("ação \"7\"; it's # not -- a comment", await ScalarAsync($"SELECT txt FROM `{_database}`.t WHERE id = 7"));
        Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = '{_database}' AND ROUTINE_NAME = 'p'"));
        Assert.NotEmpty(progress);
    }

    [Fact]
    public async Task BatchInPacketsGivesTheSameResult()
    {
        TestServer.RequireServer();
        var path = Write("batch.sql", Script(2000));
        var result = await new SqlFileJob(_host, Request(path) with { BatchInOneGo = true }) { ChunkSize = 4096 }.RunAsync(null, Ct);

        Assert.True(result.Completed);
        Assert.Equal(2003, result.Statements);
        Assert.Equal("2000", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.t"));
        Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = '{_database}' AND ROUTINE_NAME = 'p'"));
    }

    [Fact]
    public async Task StopsOnTheErrorAndResumesAtTheFailedStatement()
    {
        TestServer.RequireServer();
        var path = Write("broken.sql", Script(100, broken: "INSERT INTO missing_table VALUES (1);"));
        var journal = new TransferJournal(Path.Combine(_directory, "jobs"));

        var first = await new SqlFileJob(_host, Request(path), journal) { ChunkSize = 64 }.RunAsync(null, Ct);
        Assert.True(first.StoppedOnError);
        var error = Assert.Single(first.ErrorList);
        // Statements: SET NAMES, CREATE, PROCEDURE, 49 INSERTs; the 53rd fails. Line: 2 for the header + 1 + 7 for the DELIMITER + 49 + 1.
        Assert.Equal(53, error.Statement);
        Assert.Equal(60, error.Line);
        Assert.Contains("missing_table", error.Message, StringComparison.Ordinal);
        Assert.Equal("49", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.t"));
        var entry = Assert.Single(journal.List());
        Assert.Equal(52, entry.Count);
        Assert.Equal(";", entry.Delimiter);

        // With the problem fixed, resuming runs the statement that failed and the rest, without repeating the earlier ones.
        await ExecAsync($"CREATE TABLE `{_database}`.missing_table (a INT)");
        var resumed = await new SqlFileJob(_host, entry, journal) { ChunkSize = 64 }.RunAsync(null, Ct);
        Assert.True(resumed.Completed);
        Assert.Equal(first.JobId, resumed.JobId);
        Assert.Equal(104, resumed.Statements);
        Assert.Equal("100", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.t"));
        Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.missing_table"));
        Assert.Empty(journal.List());

        // Without Stop on errors, the errors are counted and the file runs to the end.
        await ExecAsync($"DROP TABLE `{_database}`.t, `{_database}`.missing_table");
        await ExecAsync($"DROP PROCEDURE `{_database}`.p");
        var lenient = await new SqlFileJob(_host, Request(path) with { StopOnErrors = false }).RunAsync(null, Ct);
        Assert.False(lenient.StoppedOnError);
        Assert.Equal(1, lenient.Errors);
        Assert.Equal(104, lenient.Statements);
        Assert.Equal("100", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.t"));
    }

    /// <summary>
    /// A packet that fails in the middle: the error points at the statement that failed, the journal moves past the ones the
    /// server already ran, and resuming does not run them twice (they would be duplicate keys).
    /// </summary>
    [Fact]
    public async Task PacketErrorPointsAtTheFailedStatementAndResumesAfterTheEarlierOnes()
    {
        TestServer.RequireServer();
        const string broken = "INSERT INTO missing_table VALUES (1)";
        var path = Write("packet.sql", Script(100, broken: broken + ";"));
        var journal = new TransferJournal(Path.Combine(_directory, "jobs-packet"));
        var request = Request(path) with { BatchInOneGo = true };

        var first = await new SqlFileJob(_host, request, journal).RunAsync(null, Ct);
        Assert.True(first.StoppedOnError);
        var error = Assert.Single(first.ErrorList);
        Assert.Equal(53, error.Statement);
        Assert.Equal(60, error.Line);
        Assert.Equal(broken, error.Sql);
        Assert.Equal("49", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.t"));
        var entry = Assert.Single(journal.List());
        Assert.Equal(52, entry.Count);

        await ExecAsync($"CREATE TABLE `{_database}`.missing_table (a INT)");
        var resumed = await new SqlFileJob(_host, entry, journal).RunAsync(null, Ct);
        Assert.True(resumed.Completed, string.Join("; ", resumed.ErrorList.Select(e => e.Message)));
        Assert.Equal(104, resumed.Statements);
        Assert.Equal("100", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.t"));
        Assert.Empty(journal.List());

        // Without Stop on errors: one error, at the failed statement, and the rest of the packet runs once.
        await ExecAsync($"DROP TABLE `{_database}`.t, `{_database}`.missing_table");
        await ExecAsync($"DROP PROCEDURE `{_database}`.p");
        var lenient = await new SqlFileJob(_host, request with { StopOnErrors = false }).RunAsync(null, Ct);
        Assert.False(lenient.StoppedOnError);
        Assert.Equal(53, Assert.Single(lenient.ErrorList).Statement);
        Assert.Equal(104, lenient.Statements);
        Assert.Equal("100", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.t"));
    }

    /// <summary>Auto detect sees UTF-8 in the first block; a Latin-1 byte after it fails clearly instead of becoming U+FFFD.</summary>
    [Fact]
    public async Task LatinByteAfterTheFirstBlockIsNotValidUtf8()
    {
        TestServer.RequireServer();
        var text = $"CREATE TABLE t (id INT, txt LONGTEXT);\nINSERT INTO t VALUES (1, '{new string('x', 1_200_000)}');\nINSERT INTO t VALUES (2, 'a";
        var path = Path.Combine(_directory, "latin.sql");
        File.WriteAllBytes(path, [.. Encoding.ASCII.GetBytes(text), 0xE7, .. "a');\n"u8]);

        var error = await Assert.ThrowsAsync<SqlFileEncodingException>(() => new SqlFileJob(_host, Request(path)).RunAsync(null, Ct));

        Assert.Contains("not valid UTF-8", error.Message, StringComparison.Ordinal);
        Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.t WHERE txt LIKE '%�%'"));
    }

    /// <summary>
    /// Dump with its own database and settings (like mysqldump and the Eunomia export): resuming replays the file's USE and
    /// SETs, so the rest runs in the file's database, with FOREIGN_KEY_CHECKS=0, the time zone and the variables. A journal
    /// from an older version (without the state) reads them from the start of the file.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResumeReplaysTheFileUseAndSessionSets(bool olderJournal)
    {
        TestServer.RequireServer();
        var other = _database + "_use";
        var path = Write("dump.sql", $"""
            /*!40014 SET @OLD_FOREIGN_KEY_CHECKS=@@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS=0 */;
            /*!40103 SET TIME_ZONE='+05:00' */;
            SET GLOBAL eunomia_not_a_variable = 1;
            CREATE DATABASE `{other}`;
            USE `{other}`;
            SET @marker = 'from the file';
            CREATE TABLE child (id INT PRIMARY KEY, parent INT, CONSTRAINT fk FOREIGN KEY (parent) REFERENCES parent (id)) ENGINE=InnoDB;
            INSERT INTO child VALUES (1, 99);
            INSERT INTO missing_table VALUES (1);
            INSERT INTO child VALUES (2, 98);
            CREATE TABLE seen (marker VARCHAR(50), tz VARCHAR(10), fk INT, db VARCHAR(64));
            INSERT INTO seen SELECT @marker, @@time_zone, @@foreign_key_checks, DATABASE();
            """);
        var journal = new TransferJournal(Path.Combine(_directory, "jobs-state"));
        try
        {
            // The SET GLOBAL fails (unknown variable) and stops the job; it is never part of the session state.
            var first = await new SqlFileJob(_host, Request(path), journal) { ChunkSize = 64 }.RunAsync(null, Ct);
            Assert.True(first.StoppedOnError);
            Assert.Contains("eunomia_not_a_variable", first.ErrorList[0].Message, StringComparison.OrdinalIgnoreCase);

            // Resumes past the SET GLOBAL (statement 3), as a user would after reading the error.
            var entry = Assert.Single(journal.List());
            Assert.Equal(0, entry.Errors);
            journal.Save(entry = SkipStatement(path, entry));
            var second = await new SqlFileJob(_host, entry, journal) { ChunkSize = 64 }.RunAsync(null, Ct);
            Assert.True(second.StoppedOnError);
            Assert.Contains("missing_table", second.ErrorList[0].Message, StringComparison.Ordinal);
            entry = Assert.Single(journal.List());
            Assert.Equal(8, entry.Count);
            // The statement that stopped the job runs again when it resumes: its error is not counted twice.
            Assert.Equal(0, entry.Errors);
            Assert.True(entry.Elapsed > TimeSpan.Zero);
            Assert.Equal(
                [
                    "/*!40014 SET @OLD_FOREIGN_KEY_CHECKS=@@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS=0 */",
                    "/*!40103 SET TIME_ZONE='+05:00' */",
                    $"USE `{other}`",
                    "SET @marker = 'from the file'",
                ],
                entry.SessionState);
            if (olderJournal)
            {
                journal.Save(entry = entry with { SessionState = null });
            }

            // Resumes on a new job connection whose default database is the one chosen in the dialog.
            await ExecAsync($"CREATE TABLE `{other}`.missing_table (a INT)");
            var progress = new List<SqlFileProgress>();
            var resumed = await new SqlFileJob(_host, entry, journal) { ChunkSize = 64 }.RunAsync(new SyncProgress<SqlFileProgress>(progress.Add), Ct);

            Assert.True(resumed.Completed, string.Join("; ", resumed.ErrorList.Select(e => e.Message)));
            // The run window shows the database the file selected, not the one chosen in the dialog.
            Assert.Equal(other, progress[^1].Database);
            Assert.Equal(0, resumed.Errors);
            Assert.True(resumed.Elapsed >= entry.Elapsed);
            Assert.Equal("2", await ScalarAsync($"SELECT COUNT(*) FROM `{other}`.child"));
            Assert.Equal("from the file|+05:00|0|" + other, await ScalarAsync($"SELECT CONCAT_WS('|', marker, tz, fk, db) FROM `{other}`.seen"));
            Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{_database}'"));
        }
        finally
        {
            await ExecAsync($"DROP DATABASE IF EXISTS `{other}`");
        }
    }

    /// <summary>
    /// "Run everything in the chosen database": a dump of another database (DROP, CREATE, USE, ALTER DATABASE) is restored
    /// into the session's database; the file's statements on databases are counted but touch nothing.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StayInDatabaseRestoresADumpOfAnotherDatabaseInTheChosenOne(bool batch)
    {
        TestServer.RequireServer();
        var other = _database + "_src";
        var fresh = _database + "_new";
        await ExecAsync($"CREATE DATABASE `{other}` CHARACTER SET utf8mb4");
        await ExecAsync($"CREATE TABLE `{other}`.keep (id INT)");
        var path = Write("other.sql", $"""
            /*!40014 SET @OLD_FOREIGN_KEY_CHECKS=@@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS=0 */;
            /*!40000 DROP DATABASE IF EXISTS `{other}`*/;
            CREATE DATABASE IF NOT EXISTS `{fresh}` /*!40100 DEFAULT CHARACTER SET latin1 */;
            USE `{fresh}`;
            ALTER DATABASE `{other}` CHARACTER SET latin1;
            CREATE TABLE t (id INT PRIMARY KEY, db VARCHAR(64), fk INT);
            INSERT INTO t VALUES (1, DATABASE(), @@foreign_key_checks);
            /*!40000 USE `{other}` */;
            INSERT INTO t VALUES (2, DATABASE(), @@foreign_key_checks);
            """);
        try
        {
            var progress = new List<SqlFileProgress>();
            var result = await new SqlFileJob(_host, Request(path) with { StayInDatabase = true, BatchInOneGo = batch }) { ChunkSize = 64 }
                .RunAsync(new SyncProgress<SqlFileProgress>(progress.Add), Ct);

            Assert.True(result.Completed, string.Join("; ", result.ErrorList.Select(e => e.Message)));
            Assert.Equal(9, result.Statements);
            Assert.Equal(_database, progress[^1].Database);
            Assert.Equal($"1|{_database}|0,2|{_database}|0", await ScalarAsync($"SELECT GROUP_CONCAT(CONCAT_WS('|', id, db, fk) ORDER BY id) FROM `{_database}`.t"));
            // Nothing of the file reached the databases it names.
            Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{other}'"));
            Assert.Equal("utf8mb4", await ScalarAsync($"SELECT DEFAULT_CHARACTER_SET_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{other}'"));
            Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{fresh}'"));
        }
        finally
        {
            await ExecAsync($"DROP DATABASE IF EXISTS `{other}`");
            await ExecAsync($"DROP DATABASE IF EXISTS `{fresh}`");
        }
    }

    /// <summary>The choice is kept in the journal: a resumed job (also from an older journal) stays in the chosen database.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StayInDatabaseSurvivesAResume(bool olderJournal)
    {
        TestServer.RequireServer();
        var other = _database + "_src";
        var path = Write("stay.sql", $"""
            CREATE DATABASE IF NOT EXISTS `{other}`;
            USE `{other}`;
            SET @marker = 'kept';
            CREATE TABLE t (id INT PRIMARY KEY, db VARCHAR(64), marker VARCHAR(20));
            INSERT INTO t VALUES (1, DATABASE(), @marker);
            INSERT INTO missing_table VALUES (1);
            INSERT INTO t VALUES (2, DATABASE(), @marker);
            """);
        var journal = new TransferJournal(Path.Combine(_directory, "jobs-stay"));
        try
        {
            var first = await new SqlFileJob(_host, Request(path) with { StayInDatabase = true }, journal) { ChunkSize = 64 }.RunAsync(null, Ct);
            Assert.True(first.StoppedOnError);
            var entry = Assert.Single(journal.List());
            Assert.Equal("true", entry.Options["stayInDatabase"]);
            Assert.True(SqlFileJob.RequestOf(entry).StayInDatabase);
            Assert.Equal(["SET @marker = 'kept'"], entry.SessionState);
            if (olderJournal)
            {
                journal.Save(entry = entry with { SessionState = null });
            }

            await ExecAsync($"CREATE TABLE `{_database}`.missing_table (a INT)");
            var resumed = await new SqlFileJob(_host, entry, journal) { ChunkSize = 64 }.RunAsync(null, Ct);

            Assert.True(resumed.Completed, string.Join("; ", resumed.ErrorList.Select(e => e.Message)));
            Assert.Equal($"1|{_database}|kept,2|{_database}|kept", await ScalarAsync($"SELECT GROUP_CONCAT(CONCAT_WS('|', id, db, marker) ORDER BY id) FROM `{_database}`.t"));
            Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{other}'"));
        }
        finally
        {
            await ExecAsync($"DROP DATABASE IF EXISTS `{other}`");
        }
    }

    [Fact]
    public async Task StayInDatabaseNeedsADatabase()
    {
        await using var host = new SessionHost(new SessionConnectionSettings("x", TestServer.Options()), new SessionServices { Provider = new MySqlProvider(), ResolveSecret = (_, _) => ValueTask.FromResult(string.Empty) });
        var request = new SqlFileRequest { Path = "x.sql", StayInDatabase = true };

        Assert.Throws<ArgumentException>(() => new SqlFileJob(host, request));
        _ = new SqlFileJob(host, request with { Database = "shop" });
    }

    /// <summary>Moves the journal past the statement at its resume point (the "Skip" of a stopped job).</summary>
    private static TransferJournalEntry SkipStatement(string path, TransferJournalEntry entry)
    {
        var text = File.ReadAllText(path);
        var end = text.IndexOf(';', (int)entry.CharOffset) + 1;
        var skipped = text[(int)entry.CharOffset..end];
        return entry with
        {
            Offset = entry.Offset + Encoding.UTF8.GetByteCount(skipped),
            CharOffset = end,
            Line = entry.Line + skipped.Count(c => c == '\n'),
            Count = entry.Count + 1,
        };
    }

    [Fact]
    public void FindsTheDatabasesTheFileSelects()
    {
        var directory = Path.Combine(Path.GetTempPath(), "eunomia-sf-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);
        try
        {
            var dump = Path.Combine(directory, "dump.sql");
            File.WriteAllText(dump, "-- USE commented;\nCREATE DATABASE IF NOT EXISTS `shop`;\nUSE `shop`;\nINSERT INTO t VALUES ('USE fake');\n/*!40000 USE archive */;\nUSE `shop`;\n", new UTF8Encoding(true));
            var plain = Path.Combine(directory, "plain.sql");
            File.WriteAllText(plain, "INSERT INTO t VALUES (1);");

            Assert.Equal(["shop", "archive"], SqlFileJob.DatabasesSelectedBy(dump));
            Assert.Empty(SqlFileJob.DatabasesSelectedBy(plain));
            // Only the start of the file is read.
            Assert.Equal(["shop"], SqlFileJob.DatabasesSelectedBy(dump, maxBytes: 80));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ChangedFileDoesNotResume()
    {
        TestServer.RequireServer();
        var path = Write("changed.sql", Script(10, broken: "SELECT * FROM missing_table;"));
        var journal = new TransferJournal(Path.Combine(_directory, "jobs2"));
        var first = await new SqlFileJob(_host, Request(path), journal).RunAsync(null, Ct);
        Assert.True(first.StoppedOnError);
        File.AppendAllText(path, "SELECT 1;");

        await Assert.ThrowsAsync<SqlFileChangedException>(() => new SqlFileJob(_host, journal.List().Single(), journal).RunAsync(null, Ct));
    }

    /// <summary>A file that does not read (another program holds it, a lost network share) fails the run; the connection is fine.</summary>
    [Fact]
    public async Task UnreadableFileIsNotALostConnection()
    {
        TestServer.RequireServer();
        var path = Write("locked.sql", Script(3));
        var states = new List<SessionState>();
        _host.StateChanged += (_, e) => { lock (states) { states.Add(e.State); } };
        await using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var error = await Assert.ThrowsAsync<LocalFileException>(() => new SqlFileJob(_host, Request(path)).RunAsync(null, Ct));
            Assert.Contains("used by another process", error.Message, StringComparison.Ordinal);
        }
        Assert.Equal(SessionState.Ready, _host.State);
        lock (states)
        {
            Assert.DoesNotContain(SessionState.Reconnecting, states);
        }
        var result = await new SqlFileJob(_host, Request(path)).RunAsync(null, Ct);
        Assert.True(result.Completed);
        Assert.Equal(0, result.Errors);
    }

    /// <summary>
    /// File of single-row INSERTs into a PK table (rows 1..<paramref name="rows"/>), with <c>SELECT SLEEP(5)</c> after row
    /// <paramref name="sleepAfter"/>. All statements have the same length, so <see cref="StatementsPerPacket"/> sets the packets.
    /// </summary>
    private string SleepFile(string name, int rows, int sleepAfter)
    {
        var sb = new StringBuilder();
        for (var i = 1; i <= rows; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"INSERT INTO k VALUES ({i:000});\n");
            if (i == sleepAfter)
            {
                sb.Append("SELECT SLEEP(5) AS sleeper;\n");
            }
        }
        return Write(name, sb.ToString());
    }

    // "INSERT INTO k VALUES (001)" and "SELECT SLEEP(5) AS sleeper" are 26 characters; the job adds 2 + 128 per statement.
    private static long StatementsPerPacket(int count) => count * (26 + 2 + 128);

    private async Task<long> WaitForSleepAsync()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            var id = await ScalarAsync($"SELECT ID FROM information_schema.PROCESSLIST WHERE DB = '{_database}' AND INFO LIKE '%SLEEP(5)%' AND ID <> CONNECTION_ID() LIMIT 1");
            if (!string.IsNullOrEmpty(id))
            {
                return long.Parse(id, CultureInfo.InvariantCulture);
            }
            await Task.Delay(50, Ct);
        }
        throw new TimeoutException("The SLEEP did not start.");
    }

    /// <summary>
    /// The job connection is killed in the middle of a packet: the journal stays after the last packet that ran whole, and
    /// resuming inserts nothing twice.
    /// </summary>
    [Fact]
    public async Task KilledConnectionInAPacketResumesAfterTheLastWholePacket()
    {
        TestServer.RequireServer();
        await ExecAsync($"CREATE TABLE `{_database}`.k (id INT PRIMARY KEY)");
        // Packets of 3: [1,2,3] [4,5,6] [SLEEP,7,8] [9,10,11] [12].
        var path = SleepFile("killed.sql", 12, sleepAfter: 6);
        var journal = new TransferJournal(Path.Combine(_directory, "jobs-killed"));
        var request = Request(path) with { BatchInOneGo = true };
        var run = new SqlFileJob(_host, request, journal) { MaxPacketBytes = StatementsPerPacket(3) }.RunAsync(null, Ct);

        var id = await WaitForSleepAsync();
        await ExecAsync($"KILL {id}");
        await Assert.ThrowsAnyAsync<Exception>(() => run);

        Assert.Equal("6", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.k"));
        var entry = Assert.Single(journal.List());
        Assert.Equal(6, entry.Count);
        // The journal says the job stopped in the middle of a 3-statement packet with the connection lost.
        var packet = Assert.IsType<InterruptedPacket>(entry.InterruptedPacket);
        Assert.Equal(3, packet.Statements);
        Assert.Equal(9, packet.Line);
        Assert.Equal("INSERT INTO k VALUES (008)", packet.LastStatement);
        var resumed = await new SqlFileJob(_host, entry, journal) { MaxPacketBytes = StatementsPerPacket(3) }.RunAsync(null, Ct);
        Assert.True(resumed.Completed, string.Join("; ", resumed.ErrorList.Select(e => e.Message)));
        Assert.Equal(0, resumed.Errors);
        Assert.Equal(13, resumed.Statements);
        Assert.Equal("12", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.k"));
        Assert.Empty(journal.List());
    }

    /// <summary>
    /// The connection is killed in a packet after its first statement ran: the journal records the packet, and "Skip the
    /// packet" moves past it (row 4 is not inserted twice; row 5, which never ran, is lost, as the dialog warns).
    /// </summary>
    [Fact]
    public async Task KilledConnectionInAPacketCanSkipThePacket()
    {
        TestServer.RequireServer();
        await ExecAsync($"CREATE TABLE `{_database}`.k (id INT PRIMARY KEY)");
        // Packets of 3: [1,2,3] [4,SLEEP,5] [6,7,8] [9,10,11] [12].
        var path = SleepFile("killed-skip.sql", 12, sleepAfter: 4);
        var journal = new TransferJournal(Path.Combine(_directory, "jobs-killed-skip"));
        var request = Request(path) with { BatchInOneGo = true };
        var run = new SqlFileJob(_host, request, journal) { MaxPacketBytes = StatementsPerPacket(3) }.RunAsync(null, Ct);

        var id = await WaitForSleepAsync();
        await ExecAsync($"KILL {id}");
        await Assert.ThrowsAnyAsync<Exception>(() => run);

        Assert.Equal("4", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.k"));
        var entry = Assert.Single(journal.List());
        Assert.Equal(3, entry.Count);
        var packet = Assert.IsType<InterruptedPacket>(entry.InterruptedPacket);
        Assert.Equal(3, packet.Statements);

        var skipped = SqlFileJob.SkipInterruptedPacket(entry);
        Assert.Null(skipped.InterruptedPacket);
        Assert.Equal(6, skipped.Count);
        Assert.Equal(packet.Offset, skipped.Offset);
        Assert.Equal(packet.CharOffset, skipped.CharOffset);
        Assert.Equal(6, skipped.Line);
        var plain = entry with { InterruptedPacket = null };
        Assert.Same(plain, SqlFileJob.SkipInterruptedPacket(plain));

        journal.Save(skipped);
        var resumed = await new SqlFileJob(_host, skipped, journal) { MaxPacketBytes = StatementsPerPacket(3) }.RunAsync(null, Ct);
        Assert.True(resumed.Completed, string.Join("; ", resumed.ErrorList.Select(e => e.Message)));
        Assert.Equal(0, resumed.Errors);
        Assert.Equal(13, resumed.Statements);
        Assert.Equal("11", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.k"));
        Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.k WHERE id = 5"));
        Assert.Empty(journal.List());
    }

    /// <summary>
    /// Cancel in the middle of a packet: the statements of the packet that finished stay done and the journal moves past
    /// them, so resuming inserts nothing twice.
    /// </summary>
    [Fact]
    public async Task CancelInAPacketResumesAfterTheStatementsDone()
    {
        TestServer.RequireServer();
        await ExecAsync($"CREATE TABLE `{_database}`.k (id INT PRIMARY KEY)");
        // Packets of 3: [1,2,3] [4,SLEEP,5] [6,7,8] [9,10,11] [12].
        var path = SleepFile("cancelled.sql", 12, sleepAfter: 4);
        var journal = new TransferJournal(Path.Combine(_directory, "jobs-cancelled"));
        var request = Request(path) with { BatchInOneGo = true };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = new SqlFileJob(_host, request, journal) { MaxPacketBytes = StatementsPerPacket(3) }.RunAsync(null, cancel.Token);

        await WaitForSleepAsync();
        await cancel.CancelAsync();
        var first = await run;

        Assert.True(first.Cancelled);
        var entry = Assert.Single(journal.List());
        // After a cancel the connection is alive and the marker says how many ran: no question when resuming.
        Assert.Null(entry.InterruptedPacket);
        var done = long.Parse(await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.k") ?? "0", CultureInfo.InvariantCulture);
        // Row 4 ran before the SLEEP; row 5 too if the server finished the packet after the cancel.
        Assert.InRange(done, 4, 5);
        Assert.Equal(done, first.AffectedRows);
        Assert.InRange(entry.Count, 4, 6);
        var resumed = await new SqlFileJob(_host, entry, journal) { MaxPacketBytes = StatementsPerPacket(3) }.RunAsync(null, Ct);
        Assert.True(resumed.Completed, string.Join("; ", resumed.ErrorList.Select(e => e.Message)));
        Assert.Equal(0, resumed.Errors);
        Assert.Equal("12", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.k"));
        Assert.Empty(journal.List());
    }

    /// <summary>An unclosed <c>DELIMITER $$</c> stops at the max_allowed_packet guard; the job is not completed.</summary>
    [Fact]
    public async Task UnclosedDelimiterStopsAtThePacketGuard()
    {
        TestServer.RequireServer();
        var sb = new StringBuilder("CREATE TABLE u (id INT);\nDELIMITER $$\n");
        for (var i = 0; i < 500; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"INSERT INTO u VALUES ({i});\n");
        }
        var path = Write("unclosed.sql", sb.ToString());
        var journal = new TransferJournal(Path.Combine(_directory, "jobs-unclosed"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new SqlFileJob(_host, Request(path), journal) { ChunkSize = 1024, MaxPendingBytes = 4096 }.RunAsync(null, Ct));

        Assert.Contains("No delimiter (\"$$\")", error.Message, StringComparison.Ordinal);
        var entry = Assert.Single(journal.List());
        Assert.Equal(1, entry.Count);
        Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM `{_database}`.u"));
    }

    /// <summary>
    /// In a packet, the error line is the file's: the server counts it from the start of the failed statement, and the
    /// rows of the statements before it count; the statement shown has its secrets masked.
    /// </summary>
    [Fact]
    public async Task PacketErrorLineIsTheFileLineAndKeepsTheEarlierRows()
    {
        TestServer.RequireServer();
        const string broken = "INSERT INTO t\r\nVALUES (1,, 'x')";
        var path = Write("line.sql", Script(100, broken: broken + ";"));
        var request = Request(path) with { BatchInOneGo = true };

        var result = await new SqlFileJob(_host, request).RunAsync(null, Ct);

        Assert.True(result.StoppedOnError);
        var error = Assert.Single(result.ErrorList);
        Assert.Equal(53, error.Statement);
        Assert.Equal(61, error.Line);
        Assert.Equal(49, result.AffectedRows);
        // One statement at a time: the same line.
        await ExecAsync($"DROP DATABASE `{_database}`");
        await ExecAsync($"CREATE DATABASE `{_database}`");
        var single = await new SqlFileJob(_host, Request(path)).RunAsync(null, Ct);
        Assert.Equal(61, Assert.Single(single.ErrorList).Line);

        await ExecAsync($"DROP DATABASE `{_database}`");
        await ExecAsync($"CREATE DATABASE `{_database}`");
        const string secret = "ALTER USER 'nobody_eunomia'@'%' IDENTIFIED BY 'hunter2'";
        var masked = await new SqlFileJob(_host, Request(Write("secret.sql", "SELECT 1;\n" + secret + ";\nSELECT 2;\n")) with { BatchInOneGo = true }).RunAsync(null, Ct);
        var maskedError = Assert.Single(masked.ErrorList);
        Assert.Equal(2, maskedError.Statement);
        Assert.DoesNotContain("hunter2", maskedError.Sql, StringComparison.Ordinal);
    }

    /// <summary>A statement that reads <c>ROW_COUNT()</c> sees the statement before it, in a packet too.</summary>
    [Fact]
    public async Task RowCountInAPacketSeesThePreviousStatement()
    {
        TestServer.RequireServer();
        var path = Write("rowcount.sql", "CREATE TABLE r (id INT);\nINSERT INTO r VALUES (1), (2), (3);\nSET @seen = ROW_COUNT();\nCREATE TABLE seen AS SELECT @seen AS n;\n");

        var result = await new SqlFileJob(_host, Request(path) with { BatchInOneGo = true }).RunAsync(null, Ct);

        Assert.True(result.Completed, string.Join("; ", result.ErrorList.Select(e => e.Message)));
        Assert.Equal("3", await ScalarAsync($"SELECT n FROM `{_database}`.seen"));
    }

    /// <summary><c>SELECT ROW_COUNT()</c> after an UPDATE in the middle of a packet sees the UPDATE's rows, not the marker's.</summary>
    [Fact]
    public async Task SelectRowCountAfterAnUpdateInAPacketSeesTheUpdate()
    {
        TestServer.RequireServer();
        var path = Write("rowcount-update.sql",
            "CREATE TABLE u (id INT, v INT);\nINSERT INTO u VALUES (1, 0), (2, 0), (3, 0);\nUPDATE u SET v = 1 WHERE id >= 2;\nSELECT ROW_COUNT() INTO @seen;\nCREATE TABLE seen AS SELECT @seen AS n;\n");

        var result = await new SqlFileJob(_host, Request(path) with { BatchInOneGo = true }).RunAsync(null, Ct);

        Assert.True(result.Completed, string.Join("; ", result.ErrorList.Select(e => e.Message)));
        Assert.Equal(5, result.Statements);
        Assert.Equal("2", await ScalarAsync($"SELECT n FROM `{_database}`.seen"));
    }

    [Fact]
    public void EncodingDetection()
    {
        Assert.Equal(("UTF-8", 3), TextFileEncoding.Detect([0xEF, 0xBB, 0xBF, 0x41], App.Query.SqlFile.AutoDetect));
        Assert.Equal(("Unicode", 2), TextFileEncoding.Detect([0xFF, 0xFE, 0x41, 0], "UTF-8"));
        Assert.Equal(("UTF-8", 0), TextFileEncoding.Detect("ação"u8.ToArray().AsSpan(0, 4), App.Query.SqlFile.AutoDetect));
        Assert.Equal(("ANSI", 0), TextFileEncoding.Detect([0x61, 0xE7, 0x61], App.Query.SqlFile.AutoDetect));
        Assert.Equal(("ANSI", 0), TextFileEncoding.Detect([0x61, 0xE7, 0x61], "ANSI"));
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
