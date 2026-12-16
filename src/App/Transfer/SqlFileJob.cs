using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Eunomia.App.Export;
using Eunomia.App.Query;
using Eunomia.Drivers.Abstractions;
using Eunomia.Engine.Execution;
using Eunomia.Engine.Sql;
using Eunomia.Engine.Sql.Splitting;
using Eunomia.Engine.Transfer;

namespace Eunomia.App.Transfer;

public sealed record SqlFileRequest
{
    public required string Path { get; init; }

    /// <summary>Name from <see cref="SqlFile.LoadEncodings"/>; with a BOM, the BOM rules.</summary>
    public string Encoding { get; init; } = SqlFile.AutoDetect;

    /// <summary>The session's current database (the file runs in it, as in HeidiSQL), or <c>null</c>.</summary>
    public string? Database { get; init; }

    public bool StopOnErrors { get; init; } = true;

    /// <summary>"Send batch in one go": statements in multi-statement packets up to <c>max_allowed_packet</c>.</summary>
    public bool BatchInOneGo { get; init; }

    public string Delimiter { get; init; } = ";";

    /// <summary>
    /// "Run everything in <see cref="Database"/>": the file's <c>USE</c> and <c>CREATE</c>/<c>DROP</c>/<c>ALTER DATABASE</c>
    /// are skipped (counted as run), so a dump of another database is restored into this one. Requires <see cref="Database"/>.
    /// </summary>
    public bool StayInDatabase { get; init; }

    /// <summary>Name of the saved session (in the journal, to resume).</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>Error of a statement in the file (section 13.1: located by statement number and line).</summary>
public sealed record SqlFileError(long Statement, long Line, string Message, string Sql);

/// <param name="Database">Database the statements run in now (the file's last <c>USE</c>), or <c>null</c> if none.</param>
public sealed record SqlFileProgress(long BytesRead, long TotalBytes, long Statements, long Errors, long AffectedRows, TimeSpan Elapsed, string? Database = null);

public sealed record SqlFileResult(
    Guid JobId,
    bool Cancelled,
    bool StoppedOnError,
    long Statements,
    long Errors,
    long AffectedRows,
    long BytesRead,
    long TotalBytes,
    TimeSpan Elapsed,
    IReadOnlyList<SqlFileError> ErrorList)
{
    /// <summary>The file finished (the journal was deleted).</summary>
    public bool Completed => !Cancelled && !StoppedOnError;
}

/// <summary>The file changed since the job stopped (different size or fingerprint).</summary>
public sealed class SqlFileChangedException(string path)
    : Exception($"The file has changed since the import stopped and cannot be resumed: {path}");

/// <summary>The file read as UTF-8 has a byte that is not UTF-8 (a Latin-1 accent after the auto-detected start, say).</summary>
public sealed class SqlFileEncodingException(string path, long byteOffset, Exception inner)
    : Exception(string.Create(CultureInfo.InvariantCulture, $"The file is not valid UTF-8 (invalid byte near byte {byteOffset}): {path}. Choose its encoding (ANSI, for example) and run it again."), inner);

/// <summary>
/// Streaming Run SQL file (27.1 #21; PR-14; sections 13.1–13.3; appendix B §4.2): the file is read in 1 MB blocks
/// and split by the <see cref="StreamingSqlSplitter"/> (<c>DELIMITER</c> is not lost between blocks), and the
/// statements run on a job connection, one by one or in multi-statement packets ("Send batch in one go"), without going
/// to the SQL log (only the summary and the errors). Stop on errors stops at the first error; without it, errors are
/// counted and the job continues. The journal keeps the position after the last statement run (bytes, characters, line
/// and delimiter), and the file's size and fingerprint: a stopped job (cancel, error, crash) resumes from that point.
/// </summary>
public sealed partial class SqlFileJob
{
    private const int ChunkBytes = 1024 * 1024;
    private const int MaxErrorsKept = 1000;
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan JournalInterval = TimeSpan.FromSeconds(1);

    private readonly SessionHost _host;
    private readonly SqlFileRequest _request;
    private readonly TransferJournal? _journal;
    private readonly TransferJournalEntry? _resume;
    private readonly List<SqlFileError> _errors = [];
    private readonly Stopwatch _clock = new();
    private TimeSpan _lastReport;
    private TimeSpan _lastJournal;
    private TransferJournalEntry? _entry;
    private SessionStateLog _session = new();
    private TimeSpan _previousElapsed;
    private string? _database;

    // The statement that stopped the job runs again when it resumes: its error is not kept in the journal.
    private bool _retryPending;

    // Job state (only the job thread writes it).
    private long _statements;
    private long _errorCount;
    private long _affected;
    private long _bytesRead;
    private long _totalBytes;

    public SqlFileJob(SessionHost host, SqlFileRequest request, TransferJournal? journal = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(request);
        if (request.StayInDatabase && string.IsNullOrEmpty(request.Database))
        {
            throw new ArgumentException("Running everything in one database needs that database.", nameof(request));
        }
        _host = host;
        _request = request;
        _journal = journal;
        Id = Guid.NewGuid();
    }

    /// <summary>Resumes a stopped job from the journal.</summary>
    public SqlFileJob(SessionHost host, TransferJournalEntry resume, TransferJournal journal)
        : this(host, RequestOf(resume), journal)
    {
        _resume = resume;
        Id = resume.Id;
    }

    public Guid Id { get; }

    /// <summary>Size of the blocks read from the file (tests use small blocks to land on the boundaries).</summary>
    internal int ChunkSize { get; init; } = ChunkBytes;

    /// <summary>Packet size instead of the server's <c>max_allowed_packet</c> (tests choose where the packets end).</summary>
    internal long? MaxPacketBytes { get; init; }

    /// <summary>Limit of the unfinished statement instead of the one derived from <c>max_allowed_packet</c> (tests).</summary>
    internal long? MaxPendingBytes { get; init; }

    public static SqlFileRequest RequestOf(TransferJournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new SqlFileRequest
        {
            Path = entry.Path,
            Encoding = entry.Options.GetValueOrDefault("encoding") ?? SqlFile.AutoDetect,
            Database = entry.Database,
            StopOnErrors = entry.Options.GetValueOrDefault("stopOnErrors") != "false",
            BatchInOneGo = entry.Options.GetValueOrDefault("batch") == "true",
            Delimiter = entry.Options.GetValueOrDefault("startDelimiter") ?? entry.Delimiter,
            StayInDatabase = entry.Options.GetValueOrDefault("stayInDatabase") == "true" && !string.IsNullOrEmpty(entry.Database),
            Session = entry.Session,
        };
    }

    /// <summary>
    /// Databases the file selects with <c>USE</c> in its first <paramref name="maxBytes"/> bytes: a dump with
    /// <c>CREATE DATABASE</c> and <c>USE</c> runs there, not in the session's database (the confirmation says so).
    /// </summary>
    /// <param name="backslashEscapes">The session reads a backslash in a string as an escape (no <c>NO_BACKSLASH_ESCAPES</c>).</param>
    public static IReadOnlyList<string> DatabasesSelectedBy(string path, string encoding = SqlFile.AutoDetect, string delimiter = ";", int maxBytes = 4 * 1024 * 1024, bool backslashEscapes = true)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var bytes = new byte[(int)Math.Min(maxBytes, stream.Length)];
        var read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        var (name, bom) = TextFileEncoding.Detect(bytes.AsSpan(0, read), encoding);
        var text = TextFileEncoding.For(name).GetString(bytes, bom, read - bom);
        var splitter = new StreamingSqlSplitter(delimiter, backslashEscapes);
        var emitted = new List<StreamedStatement>();
        splitter.Append(text, emitted);
        if (read == stream.Length)
        {
            splitter.Complete(emitted);
        }
        var result = new List<string>();
        foreach (var statement in emitted)
        {
            if (SessionStatements.UseTarget(statement.Text) is { } database && !result.Contains(database, StringComparer.Ordinal))
            {
                result.Add(database);
            }
        }
        return result;
    }

    public async Task<SqlFileResult> RunAsync(IProgress<SqlFileProgress>? progress, CancellationToken cancellationToken)
    {
        _clock.Restart();
        _previousElapsed = _resume?.Elapsed ?? TimeSpan.Zero;
        var cancelled = false;
        var stopped = false;
        try
        {
            stopped = await _host.RunJobAsync((handle, ct) => RunOnConnectionAsync(handle, progress, ct), cancellationToken, logCommands: false).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch
        {
            SaveJournal(force: true);
            throw;
        }
        if (cancelled || stopped)
        {
            SaveJournal(force: true);
        }
        else if (_journal is not null)
        {
            _journal.Delete(Id);
        }
        progress?.Report(Progress());
        return new SqlFileResult(Id, cancelled, stopped, _statements, _errorCount, _affected, _bytesRead, _totalBytes, Elapsed, [.. _errors]);
    }

    /// <summary>Runs the file; returns <c>true</c> if it stopped on an error (Stop on errors).</summary>
    private async Task<bool> RunOnConnectionAsync(IDbConnectionHandle handle, IProgress<SqlFileProgress>? progress, CancellationToken cancellationToken)
    {
        var dialect = (_host.ServerServices ?? throw new InvalidOperationException("The session is not connected.")).Dialect;
        foreach (var setup in dialect.ImportSession)
        {
            await TryExecuteAsync(handle, setup, cancellationToken).ConfigureAwait(false);
        }
        // The job connection may come from the pool with the markers of an earlier job (see PacketSql).
        await handle.ExecuteNonQueryAsync($"SET {MarkerVariable} = NULL, {RowsVariable} = NULL", cancellationToken).ConfigureAwait(false);
        if (_request.Database is { Length: > 0 } database)
        {
            await handle.ExecuteNonQueryAsync(dialect.ChangeDatabase(database), cancellationToken).ConfigureAwait(false);
            _database = database;
        }
        var maxPacket = MaxPacketBytes
            ?? Convert.ToInt64(await handle.ExecuteScalarAsync("SELECT @@max_allowed_packet", cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);

        // A file that does not read (deleted, on a lost network share) fails the run, not the connection: see LocalFileException.
        await using var stream = LocalFileStream.Open(_request.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan);
        _totalBytes = stream.Length;
        var bytes = new byte[Math.Max(ChunkSize, 4096)];
        Encoding encoding;
        string encodingName;
        StreamingSqlSplitter splitter;
        long byteOffset;
        long charOffset;
        if (_resume is { } resume)
        {
            if (resume.InputSize != stream.Length || (resume.InputFingerprint is { } print && print != LocalFileException.Guard(() => TransferJournal.Fingerprint(_request.Path))))
            {
                throw new SqlFileChangedException(_request.Path);
            }
            encodingName = _request.Encoding;
            encoding = Strict(TextFileEncoding.For(encodingName));
            // The file's USE and SETs run before the resume point: without them the rest would run in the database chosen
            // in the dialog and without the dump's settings (FOREIGN_KEY_CHECKS=0, time zone, sql_mode…).
            var state = resume.SessionState ?? await ReadSessionStateAsync(stream, encoding, resume, dialect.BackslashEscapes, progress, cancellationToken).ConfigureAwait(false);
            foreach (var statement in state)
            {
                if (SessionStatements.UseTarget(statement) is { } used)
                {
                    await handle.ExecuteNonQueryAsync(statement, cancellationToken).ConfigureAwait(false);
                    _database = used;
                }
                else
                {
                    await TryExecuteAsync(handle, statement, cancellationToken).ConfigureAwait(false);
                }
            }
            _session = new SessionStateLog(state);
            stream.Seek(resume.Offset, SeekOrigin.Begin);
            splitter = new StreamingSqlSplitter(new SplitterPosition(resume.CharOffset, resume.Line, resume.Delimiter, dialect.BackslashEscapes));
            byteOffset = resume.Offset;
            charOffset = resume.CharOffset;
            _statements = resume.Count;
            _errorCount = resume.Errors;
        }
        else
        {
            var head = await stream.ReadAsync(bytes.AsMemory(0, (int)Math.Min(bytes.Length, stream.Length)), cancellationToken).ConfigureAwait(false);
            (encodingName, var bom) = TextFileEncoding.Detect(bytes.AsSpan(0, head), _request.Encoding);
            encoding = Strict(TextFileEncoding.For(encodingName));
            stream.Seek(bom, SeekOrigin.Begin);
            splitter = new StreamingSqlSplitter(_request.Delimiter, dialect.BackslashEscapes);
            byteOffset = bom;
            charOffset = 0;
        }
        _bytesRead = byteOffset;
        _entry = new TransferJournalEntry
        {
            Id = Id,
            Kind = TransferJobKind.SqlImport,
            Session = _request.Session,
            Database = _request.Database,
            Path = _request.Path,
            InputSize = stream.Length,
            InputFingerprint = _journal is null ? null : _resume?.InputFingerprint ?? LocalFileException.Guard(() => TransferJournal.Fingerprint(_request.Path)),
            Started = _resume?.Started ?? DateTimeOffset.Now,
            Updated = DateTimeOffset.Now,
            Options = new Dictionary<string, string>
            {
                ["encoding"] = encodingName,
                ["stopOnErrors"] = _request.StopOnErrors ? "true" : "false",
                ["batch"] = _request.BatchInOneGo ? "true" : "false",
                ["startDelimiter"] = _request.Delimiter,
                ["stayInDatabase"] = _request.StayInDatabase ? "true" : "false",
            },
            Offset = byteOffset,
            CharOffset = charOffset,
            Line = _resume?.Line ?? 1,
            Delimiter = _resume?.Delimiter ?? _request.Delimiter,
            Count = _statements,
            Errors = _errorCount,
            SessionState = [.. _session.Statements],
        };
        SaveJournal(force: true);

        var decoder = encoding.GetDecoder();
        var chars = new char[encoding.GetMaxCharCount(ChunkSize) + 2];
        var emitted = new List<StreamedStatement>();
        var packet = new List<(StreamedStatement Statement, long NextByte)>();
        long packetBytes = 0;
        // Limit of the unfinished statement: larger than the server accepts is useless (and memory stays constant).
        var maxPending = MaxPendingBytes ?? Math.Max(16L * 1024 * 1024, maxPacket + (1024 * 1024));
        var eof = false;
        while (!eof)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = await stream.ReadAsync(bytes.AsMemory(0, ChunkSize), cancellationToken).ConfigureAwait(false);
            eof = read == 0;
            var count = Decode(decoder, bytes, read, chars, eof, stream.Position - read);
            _bytesRead = stream.Position;

            // Byte positions of the resume points: counted gradually within the block (each character once).
            var chunkStart = charOffset;
            var countedChars = 0;
            var countedBytes = byteOffset;
            long ByteOffsetOf(long absoluteChar)
            {
                var upTo = (int)Math.Clamp(absoluteChar - chunkStart, countedChars, count);
                countedBytes += encoding.GetByteCount(chars, countedChars, upTo - countedChars);
                countedChars = upTo;
                return countedBytes;
            }

            splitter.Append(chars.AsSpan(0, count), emitted);
            if (eof)
            {
                splitter.Complete(emitted);
            }
            foreach (var statement in emitted)
            {
                var nextByte = ByteOffsetOf(statement.Next.Offset);
                if (!_request.BatchInOneGo)
                {
                    if (await ExecuteAsync(handle, [(statement, nextByte)], cancellationToken).ConfigureAwait(false))
                    {
                        return true;
                    }
                    Report(progress);
                    continue;
                }
                var size = encoding.GetByteCount(statement.Text) + 2 + MarkerBytes;
                // A statement that reads the previous one's diagnostics starts a packet: no marker goes before it (see PacketSql).
                if (packet.Count > 0 && (packetBytes + size > maxPacket || ReadsDiagnostics().IsMatch(statement.Text)))
                {
                    if (await ExecuteAsync(handle, packet, cancellationToken).ConfigureAwait(false))
                    {
                        return true;
                    }
                    packet.Clear();
                    packetBytes = 0;
                    Report(progress);
                }
                packet.Add((statement, nextByte));
                packetBytes += size;
            }
            emitted.Clear();
            charOffset += count;
            byteOffset = ByteOffsetOf(charOffset);
            if (splitter.PendingLength > maxPending)
            {
                throw new InvalidOperationException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"No delimiter (\"{splitter.Delimiter}\") found in the last {splitter.PendingLength / (1024 * 1024)} MiB of the file, after statement #{_statements}. The statement would be larger than max_allowed_packet."));
            }
            Report(progress);
        }
        if (packet.Count > 0 && await ExecuteAsync(handle, packet, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }
        _bytesRead = _totalBytes;
        return false;
    }

    /// <summary>One statement, or a multi-statement packet; returns <c>true</c> if the job must stop (Stop on errors).</summary>
    private async Task<bool> ExecuteAsync(IDbConnectionHandle handle, IReadOnlyList<(StreamedStatement Statement, long NextByte)> statements, CancellationToken cancellationToken)
    {
        IReadOnlyList<(StreamedStatement Statement, long NextByte)> run = _request.StayInDatabase ? [.. statements.Where(s => !Skipped(s.Statement.Text))] : statements;
        if (run.Count == 0)
        {
            return Advance(statements, recordSession: false);
        }
        var packet = run.Count > 1;
        var first = _statements;
        var sql = packet ? PacketSql(statements, first) : run[0].Statement.Text;
        try
        {
            var affected = await handle.ExecuteNonQueryAsync(sql, cancellationToken).ConfigureAwait(false);
            _affected += Math.Max(0, affected);
        }
        catch (Exception e) when (packet && (cancellationToken.IsCancellationRequested || _host.StatementError(e) is null))
        {
            // Cancelled or connection lost in the middle of a packet: the statements the server finished stay done. After a
            // cancel the connection is alive and the marker says how many, so the journal moves past them. After a dropped
            // connection the marker is gone with the session: the journal stays after the last whole packet and records the
            // packet (InterruptedPacket), so resuming asks whether to run it again (its statements that finished before the
            // drop run twice) or skip it.
            var (known, done, rows) = await PacketProgressAsync(handle, first, statements.Count).ConfigureAwait(false);
            if (done > 0)
            {
                _affected += rows;
                Advance([.. statements.Take(done)], recordSession: true);
            }
            else if (!known)
            {
                RecordInterruptedPacket(statements);
            }
            throw;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && _host.StatementError(e) is { } error)
        {
            // In a packet the server ran the statements before the one that failed and stopped there: the marker says how
            // many (and their affected rows), so the error points at that statement and the journal moves past the earlier
            // ones (none runs twice).
            var failed = 0;
            if (packet)
            {
                (_, failed, var rows) = await PacketProgressAsync(handle, first, statements.Count).ConfigureAwait(false);
                _affected += rows;
            }
            while (failed < statements.Count - 1 && Skipped(statements[failed].Statement.Text))
            {
                failed++;
            }
            if (failed > 0)
            {
                Advance([.. statements.Take(failed)], recordSession: true);
            }
            _errorCount++;
            var statement = statements[failed].Statement;
            if (_errors.Count < MaxErrorsKept)
            {
                var text = SecretMasking.MaskSql(statement.Text);
                _errors.Add(new SqlFileError(_statements + 1, statement.Line + ErrorLine(error) - 1, error.Message, text.Length > 2000 ? text[..2000] : text));
            }
            if (_request.StopOnErrors)
            {
                // Resuming starts at the statement that failed.
                _retryPending = true;
                return true;
            }
            Advance([statements[failed]], recordSession: false);
            return failed + 1 < statements.Count && await ExecuteAsync(handle, [.. statements.Skip(failed + 1)], cancellationToken).ConfigureAwait(false);
        }
        return Advance(statements, recordSession: true);
    }

    // Between the statements of a packet, the packet sets these session variables: the job's number of statements done
    // (unique, so a value left by an earlier packet is never taken for this one's) and the rows the packet's statements
    // affected so far.
    private const string MarkerVariable = "@eunomia_sql_file_done";
    private const string RowsVariable = "@eunomia_sql_file_rows";
    private const int MarkerBytes = 128;
    private static readonly TimeSpan MarkerTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The packet's statements (those not skipped), with the marker of how many statements are done between them. The
    /// marker is a statement, so it resets <c>ROW_COUNT()</c>, the warnings and the like for the statement after it:
    /// nothing goes before the packet's first statement or after its last, and a statement that reads them
    /// (<see cref="ReadsDiagnostics"/>) always starts a packet, so it sees the statement before it.
    /// </summary>
    private string PacketSql(IReadOnlyList<(StreamedStatement Statement, long NextByte)> statements, long first)
    {
        var sb = new StringBuilder();
        var marked = false;
        for (var i = 0; i < statements.Count; i++)
        {
            if (Skipped(statements[i].Statement.Text))
            {
                continue;
            }
            if (sb.Length > 0)
            {
                var rows = marked ? RowsVariable + " + " : string.Empty;
                sb.Append(CultureInfo.InvariantCulture, $";\nSET {MarkerVariable} = {first + i}, {RowsVariable} = {rows}GREATEST(ROW_COUNT(), 0);\n");
                marked = true;
            }
            sb.Append(statements[i].Statement.Text);
        }
        return sb.ToString();
    }

    /// <summary>
    /// How many of the packet's statements finished (at most all but the last; 0 if the marker is not this packet's or
    /// cannot be read, the connection dropped say) and the rows they affected. <c>Known</c> is <c>false</c> when the
    /// marker could not be read: how many finished is unknown.
    /// </summary>
    private static async Task<(bool Known, int Done, long Rows)> PacketProgressAsync(IDbConnectionHandle handle, long first, int count)
    {
        if (!handle.IsOpen)
        {
            return (false, 0, 0);
        }
        try
        {
            using var timeout = new CancellationTokenSource(MarkerTimeout);
            var marker = await handle.ExecuteScalarAsync($"SELECT {MarkerVariable}", timeout.Token).ConfigureAwait(false);
            var done = marker is null or DBNull ? 0 : Convert.ToInt64(marker, CultureInfo.InvariantCulture) - first;
            if (done <= 0)
            {
                return (true, 0, 0);
            }
            var rows = await handle.ExecuteScalarAsync($"SELECT {RowsVariable}", timeout.Token).ConfigureAwait(false);
            return (true, (int)Math.Min(done, count - 1), rows is null or DBNull ? 0 : Convert.ToInt64(rows, CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The real error is the statement's (or the dropped connection's): this one must not hide it.
            return (false, 0, 0);
        }
    }

    /// <summary>The connection was lost in the middle of the packet: the journal keeps it, with the resume point after it.</summary>
    private void RecordInterruptedPacket(IReadOnlyList<(StreamedStatement Statement, long NextByte)> statements)
    {
        var after = new SessionStateLog(_session.Statements);
        foreach (var (statement, _) in statements)
        {
            if (!Skipped(statement.Text))
            {
                after.Record(statement.Text);
            }
        }
        var last = statements[^1];
        _entry = _entry! with
        {
            InterruptedPacket = new InterruptedPacket(
                statements.Count,
                last.NextByte,
                last.Statement.Next.Offset,
                last.Statement.Next.Line,
                last.Statement.Next.Delimiter,
                last.Statement.Text.Length > 500 ? last.Statement.Text[..500] : last.Statement.Text,
                [.. after.Statements]),
        };
    }

    /// <summary>
    /// "Skip the packet" when resuming: the resume point moves past the <see cref="TransferJournalEntry.InterruptedPacket"/>
    /// (its statements count as run, with their <c>USE</c> and <c>SET</c>s). Without one, the entry stays as it is.
    /// </summary>
    public static TransferJournalEntry SkipInterruptedPacket(TransferJournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.InterruptedPacket is not { } packet)
        {
            return entry;
        }
        return entry with
        {
            Offset = packet.Offset,
            CharOffset = packet.CharOffset,
            Line = packet.Line,
            Delimiter = packet.Delimiter,
            Count = entry.Count + packet.Statements,
            LastStatement = packet.LastStatement,
            SessionState = packet.SessionState ?? entry.SessionState,
            InterruptedPacket = null,
        };
    }

    /// <summary>
    /// Line of the error within the failed statement (1 if the server does not say): syntax errors end in
    /// <c>at line N</c>, which the server counts from the start of the failed statement, in a packet too.
    /// </summary>
    internal static int ErrorLine(DbError error)
    {
        if (error.Line is > 0 and var line)
        {
            return line;
        }
        var match = ErrorLinePattern().Match(error.Message);
        return match.Success && int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : 1;
    }

    [GeneratedRegex(@"' at line (\d{1,9})\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLinePattern();

    /// <summary>The statement reads the previous statement's diagnostics (<c>ROW_COUNT()</c>, warnings, errors).</summary>
    [GeneratedRegex(
        @"\bROW_COUNT\s*\(|\bFOUND_ROWS\s*\(|@@(?:SESSION\.)?(?:WARNING|ERROR)_COUNT\b|\bSHOW\s+(?:COUNT\s*\(\s*\*\s*\)\s+)?(?:WARNINGS|ERRORS)\b|\bDIAGNOSTICS\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReadsDiagnostics();

    private static Encoding Strict(Encoding encoding) => encoding is UTF8Encoding ? new UTF8Encoding(false, throwOnInvalidBytes: true) : encoding;

    /// <summary>Decodes a block; a byte that is not UTF-8 fails the run with a clear message (not U+FFFD and offsets that drift).</summary>
    private int Decode(Decoder decoder, byte[] bytes, int read, char[] chars, bool flush, long blockStart)
    {
        try
        {
            return decoder.GetChars(bytes, 0, read, chars, 0, flush);
        }
        catch (DecoderFallbackException e)
        {
            throw new SqlFileEncodingException(_request.Path, blockStart + Math.Max(0, e.Index), e);
        }
    }

    /// <summary>Moves the resume point past <paramref name="statements"/>; returns <c>false</c> (the job continues).</summary>
    private bool Advance(IReadOnlyList<(StreamedStatement Statement, long NextByte)> statements, bool recordSession)
    {
        var sessionChanged = false;
        if (recordSession)
        {
            foreach (var (statement, _) in statements)
            {
                if (Skipped(statement.Text))
                {
                    continue;
                }
                sessionChanged |= _session.Record(statement.Text);
                if (SessionStatements.UseTarget(statement.Text) is { } used)
                {
                    _database = used;
                }
            }
        }
        _statements += statements.Count;
        var last = statements[^1];
        _entry = _entry! with
        {
            Offset = last.NextByte,
            CharOffset = last.Statement.Next.Offset,
            Line = last.Statement.Next.Line,
            Delimiter = last.Statement.Next.Delimiter,
            Count = _statements,
            Errors = _errorCount,
            LastStatement = last.Statement.Text.Length > 500 ? last.Statement.Text[..500] : last.Statement.Text,
            SessionState = sessionChanged ? [.. _session.Statements] : _entry.SessionState,
        };
        SaveJournal(force: false);
        return false;
    }

    /// <summary>With "Run everything in the database", the file's statements on databases do not run.</summary>
    private bool Skipped(string statement) => _request.StayInDatabase && SessionStatements.IsDatabaseStatement(statement);

    /// <summary>Optional statement (setup, a SET replayed when resuming): an error from the server is ignored.</summary>
    private async Task TryExecuteAsync(IDbConnectionHandle handle, string sql, CancellationToken cancellationToken)
    {
        try
        {
            await handle.ExecuteNonQueryAsync(sql, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && _host.StatementError(e) is not null)
        {
            // Not allowed or not known by this server: the file runs as it would without it.
        }
    }

    /// <summary>
    /// Journal from an older version, without the session state: the file's USE and SETs before the resume point are read
    /// from the start of the file (once; the progress shows the reading). Leaves the stream at an undefined position.
    /// </summary>
    private async Task<IReadOnlyList<string>> ReadSessionStateAsync(LocalFileStream stream, Encoding encoding, TransferJournalEntry resume, bool backslashEscapes, IProgress<SqlFileProgress>? progress, CancellationToken cancellationToken)
    {
        var log = new SessionStateLog();
        var bytes = new byte[Math.Max(ChunkSize, 4096)];
        stream.Seek(0, SeekOrigin.Begin);
        var head = await stream.ReadAsync(bytes.AsMemory(0, (int)Math.Min(bytes.Length, stream.Length)), cancellationToken).ConfigureAwait(false);
        var (_, bom) = TextFileEncoding.Detect(bytes.AsSpan(0, head), _request.Encoding);
        stream.Seek(bom, SeekOrigin.Begin);
        var decoder = encoding.GetDecoder();
        var chars = new char[encoding.GetMaxCharCount(bytes.Length) + 2];
        var splitter = new StreamingSqlSplitter(_request.Delimiter, backslashEscapes);
        var emitted = new List<StreamedStatement>();
        long charOffset = 0;
        var eof = false;
        while (!eof && charOffset < resume.CharOffset)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = await stream.ReadAsync(bytes, cancellationToken).ConfigureAwait(false);
            eof = read == 0;
            var count = Decode(decoder, bytes, read, chars, eof, stream.Position - read);
            splitter.Append(chars.AsSpan(0, count), emitted);
            if (eof)
            {
                splitter.Complete(emitted);
            }
            foreach (var statement in emitted)
            {
                if (statement.Next.Offset <= resume.CharOffset && !Skipped(statement.Text))
                {
                    log.Record(statement.Text);
                }
            }
            emitted.Clear();
            charOffset += count;
            _bytesRead = Math.Min(stream.Position, resume.Offset);
            Report(progress);
        }
        return log.Statements;
    }

    private void Report(IProgress<SqlFileProgress>? progress)
    {
        if (progress is not null && _clock.Elapsed - _lastReport >= ReportInterval)
        {
            _lastReport = _clock.Elapsed;
            progress.Report(Progress());
        }
    }

    private TimeSpan Elapsed => _previousElapsed + _clock.Elapsed;

    private SqlFileProgress Progress() => new(_bytesRead, _totalBytes, _statements, _errorCount, _affected, Elapsed, _database);

    private void SaveJournal(bool force)
    {
        if (_journal is null || _entry is null || (!force && _clock.Elapsed - _lastJournal < JournalInterval))
        {
            return;
        }
        _lastJournal = _clock.Elapsed;
        _entry = _entry with { Updated = DateTimeOffset.Now, Count = _statements, Errors = _errorCount - (_retryPending ? 1 : 0), Elapsed = Elapsed };
        try
        {
            _journal.Save(_entry);
        }
        catch (IOException)
        {
            // Without a journal there is no resume, but the import continues.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
