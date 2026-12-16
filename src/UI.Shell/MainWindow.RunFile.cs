using System.Globalization;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Eunomia.App.Query;
using Eunomia.App.Sessions;
using Eunomia.App.Transfer;
using Eunomia.Engine.Execution;
using Eunomia.Engine.Transfer;
using Eunomia.Presentation.Logging;
using Eunomia.UI.Controls.Common.Dialogs;
using Eunomia.UI.Shell.Views;

namespace Eunomia.UI.Shell;

/// <summary>
/// Run SQL file (phase 8; 27.1 #21; appendix B §4.1–4.2): "Run SQL file..." runs the files without opening them; Load asks
/// with "Opening large files" when any of them is over 5 MiB. Each file is an <see cref="SqlFileJob"/> on a job
/// connection, with the session's current database, and Stop on errors and "Send batch in one go" from the SQL menu. The SQL
/// log gets each file's summary ("File X [partially] executed, with N queries and R affected rows") and the errors with their
/// number and line. A stopped job (error, cancel, crash) stays in the journal: Resume in the window, or the question on the next start.
/// </summary>
public sealed partial class MainWindow
{
    private SqlFileRunWindow? _runWindow;

    /// <summary>Replaces "Opening large files" (tests).</summary>
    internal Func<IReadOnlyList<(string Path, long Bytes)>, LargeFilesChoice>? LargeFilesOverride { get; set; }

    /// <summary>File runs in progress (tests wait for them).</summary>
    internal Task RunningFiles { get; private set; } = Task.CompletedTask;

    internal SqlFileRunWindow? RunWindow => _runWindow;

    /// <summary>
    /// Replaces the question on resuming after a packet whose connection was lost (tests): Yes runs it again, No skips it,
    /// Cancel does not resume.
    /// </summary>
    internal Func<TransferJournalEntry, MessageDialogResult>? InterruptedPacketOverride { get; set; }

    /// <summary>Replaces the target dialog of Run SQL file (tests); <c>null</c> cancels.</summary>
    internal Func<RunSqlFileDialog, RunSqlFileTarget?>? RunTargetOverride { get; set; }

    private void InitRunFile()
    {
        _context.Commands.SetHandler("query.runFile", _ => new ValueTask(RunSqlFileCommandAsync()), () => ActiveSession is { Host.State: SessionState.Ready } && _runWindow is null);
        Opened += async (_, _) => await ResumeInterruptedJobsAsync();
    }

    private async Task RunSqlFileCommandAsync()
    {
        IReadOnlyList<string> paths;
        if (OpenSqlFilesOverride is { } fake)
        {
            paths = fake();
        }
        else
        {
            paths = [.. await PathPicker.OpenFilesAsync(this, new FilePickerOpenOptions
            {
                Title = "Run SQL file",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("SQL files") { Patterns = ["*.sql"] }, FilePickerFileTypes.All],
            })];
        }
        if (paths.Count == 0)
        {
            return;
        }
        var encoding = LoadEncodingOverride is { } choose
            ? choose()
            : await ChoiceDialog.ShowAsync(this, "Run SQL file", "Encoding:", SqlFile.LoadEncodings, SqlFile.AutoDetect);
        if (encoding is not null)
        {
            await OpenSqlFilesAsync(paths, encoding, forceRun: true);
        }
    }

    /// <summary>
    /// Load or Run: without <paramref name="forceRun"/>, files over 5 MiB lead to "Opening large files" (run,
    /// open in the editor or cancel).
    /// </summary>
    private async Task OpenSqlFilesAsync(IReadOnlyList<string> paths, string encoding, bool forceRun)
    {
        if (!forceRun)
        {
            List<(string Path, long Bytes)> sizes;
            try
            {
                sizes = [.. paths.Select(p => (Path.GetFullPath(p), new FileInfo(p).Length))];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ShowError(ex);
                return;
            }
            if (sizes.Any(s => s.Bytes > SqlFile.LargeFileBytes))
            {
                var choice = await AskLargeFilesAsync(sizes);
                if (choice == LargeFilesChoice.Cancel)
                {
                    return;
                }
                forceRun = choice == LargeFilesChoice.Run;
            }
        }
        if (forceRun)
        {
            await RunFilesNowAsync(paths, encoding);
            return;
        }
        foreach (var path in paths)
        {
            await LoadFileAsync(path, encoding, askLarge: false);
        }
    }

    private async Task<LargeFilesChoice> AskLargeFilesAsync(IReadOnlyList<(string Path, long Bytes)> sizes) =>
        LargeFilesOverride is { } fake ? fake(sizes) : await LargeFilesDialog.ShowAsync(this, sizes);

    private async Task RunFilesNowAsync(IReadOnlyList<string> paths, string encoding)
    {
        if (ActiveSession is not { Host.State: SessionState.Ready } open)
        {
            await MessageDialog.ShowAsync(this, "Run SQL file", "Connect to a session first.", MessageDialogButtons.Ok);
            return;
        }
        if (open.Definition.ReadOnly)
        {
            ShowEditError(ReadOnlyMessage(open));
            return;
        }
        var backslashEscapes = open.Host.ServerServices?.Dialect.BackslashEscapes ?? true;
        var selected = await Task.Run(() => SelectedDatabases(paths, encoding, backslashEscapes));
        IReadOnlyList<string> databases;
        try
        {
            databases = await open.Metadata.GetDatabasesAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _context.Log.Append(LogCategory.Error, e.Message);
            databases = open.Host.CurrentDatabase is { } current ? [current] : [];
        }
        // The database selected in the tree (the session's own: ActiveSession is the focused node's), else the current one.
        var database = _tree.Tree.FocusedNode?.Database?.Name ?? open.Host.CurrentDatabase;
        var dialog = new RunSqlFileDialog(ServerText(open), paths, databases, database, selected);
        var target = RunTargetOverride is { } choose ? choose(dialog) : await RunSqlFileDialog.ShowAsync(this, dialog);
        if (target is null || !await ConfirmWritesAsync(open, string.Create(CultureInfo.InvariantCulture, $"Run {paths.Count} SQL file(s)?")))
        {
            return;
        }
        RunningFiles = RunSqlFilesAsync(open, paths, encoding, resume: null, target);
        await RunningFiles;
    }

    /// <summary>"name (host:port)", in the target dialog and the progress window.</summary>
    private static string ServerText(OpenSession open) =>
        string.Create(CultureInfo.InvariantCulture, $"{open.Name} ({open.Definition.Host}:{open.Definition.Port})");

    /// <summary>Runs the files one by one in the progress window; a stopped job waits for Resume or Close.</summary>
    private async Task RunSqlFilesAsync(OpenSession open, IReadOnlyList<string> paths, string encoding, TransferJournalEntry? resume, RunSqlFileTarget? target = null)
    {
        var journal = _context.TransferJournal;
        var total = paths.Sum(SizeOf) + (resume is null ? 0 : SizeOf(resume.Path));
        var window = new SqlFileRunWindow(total, ServerText(open));
        _runWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_runWindow, window))
            {
                _runWindow = null;
            }
        };
        window.Show(this);
        var queue = new Queue<string>(paths);
        var started = DateTime.UtcNow;
        long done = 0;
        var processed = 0;
        while (resume is not null || queue.Count > 0)
        {
            SqlFileJob job;
            string path;
            string? database;
            if (resume is not null)
            {
                if (resume.InterruptedPacket is not null)
                {
                    switch (await AskInterruptedPacketAsync(window, resume))
                    {
                        case MessageDialogResult.Yes:
                            break;
                        case MessageDialogResult.No:
                            resume = SqlFileJob.SkipInterruptedPacket(resume);
                            journal?.Save(resume);
                            break;
                        default:
                            window.Finish("Not resumed: the import stays in the journal.", canResume: false);
                            return;
                    }
                }
                path = resume.Path;
                database = resume.Database;
                job = journal is null ? new SqlFileJob(open.Host, SqlFileJob.RequestOf(resume)) : new SqlFileJob(open.Host, resume, journal);
                resume = null;
            }
            else
            {
                path = Path.GetFullPath(queue.Dequeue());
                database = target is null ? open.Host.CurrentDatabase : target.Database;
                job = new SqlFileJob(open.Host, new SqlFileRequest
                {
                    Path = path,
                    Encoding = encoding,
                    Database = database,
                    StayInDatabase = target is { StayInDatabase: true } && database is not null,
                    StopOnErrors = _context.Settings.Query.StopOnErrors,
                    BatchInOneGo = _context.Settings.Query.BatchInOneGo,
                    Delimiter = _context.Settings.Query.Delimiter,
                    Session = open.Name,
                }, journal);
            }
            window.Start(path, done, database);
            var result = await RunFileJobAsync(window, job, path);
            if (result is { Completed: true })
            {
                done += SizeOf(path);
                processed++;
                continue;
            }
            var entry = journal?.List().FirstOrDefault(e => e.Id == job.Id);
            window.Finish(StopMessage(result), canResume: entry is not null);
            if (entry is null || !await WaitForResumeAsync(window))
            {
                return;
            }
            resume = journal!.List().FirstOrDefault(e => e.Id == job.Id) ?? entry;
        }
        var elapsed = DateTime.UtcNow - started;
        var summary = string.Create(CultureInfo.InvariantCulture, $"{processed} file(s) processed, in {elapsed.TotalSeconds:0.0} s");
        _context.Log.Append(LogCategory.Info, summary);
        window.Finish(summary + ".", canResume: false);
    }

    /// <summary>Databases the files select with USE at their start (a file that cannot be read adds nothing: running it reports the error).</summary>
    private static List<string> SelectedDatabases(IReadOnlyList<string> paths, string encoding, bool backslashEscapes)
    {
        var result = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                result.AddRange(SqlFileJob.DatabasesSelectedBy(path, encoding, backslashEscapes: backslashEscapes).Where(d => !result.Contains(d, StringComparer.Ordinal)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }
        return result;
    }

    /// <summary>
    /// The job stopped in the middle of a "Send batch in one go" packet with the connection lost: which of its statements ran
    /// is unknown. Yes runs the packet again, No skips it, Cancel does not resume.
    /// </summary>
    private async Task<MessageDialogResult> AskInterruptedPacketAsync(Window owner, TransferJournalEntry entry)
    {
        if (InterruptedPacketOverride is { } fake)
        {
            return fake(entry);
        }
        var packet = entry.InterruptedPacket!;
        var message = string.Create(CultureInfo.CurrentCulture,
            $"The import of {entry.Path} stopped in the middle of a packet of {packet.Statements:N0} queries (\"Send batch in one go\") when the connection was lost. Some of them may have run already, and there is no way to know which.")
            + string.Create(CultureInfo.CurrentCulture, $"\n\nRunning the packet again may run up to {packet.Statements:N0} queries a second time (duplicate rows, errors on existing objects). Skipping it continues after the packet: any of its queries that did not run are lost.")
            + (packet.LastStatement is { } last ? "\n\nLast query of the packet:\n" + last : string.Empty);
        return await MessageDialog.ShowAsync(owner, "Resume import", message, MessageDialogButtons.YesNoCancel, new Dictionary<MessageDialogResult, string>
        {
            [MessageDialogResult.Yes] = "Run the packet again",
            [MessageDialogResult.No] = "Skip the packet",
        });
    }

    private static long SizeOf(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    private static string StopMessage(SqlFileResult? result) => result switch
    {
        null => "The import failed (see the SQL log).",
        { Cancelled: true } => string.Create(CultureInfo.CurrentCulture, $"Cancelled after {result.Statements:N0} queries."),
        { StoppedOnError: true } => string.Create(CultureInfo.CurrentCulture, $"Stopped at query #{result.Statements + 1:N0}: {result.ErrorList.LastOrDefault()?.Message}"),
        _ => string.Empty,
    };

    private static Task<bool> WaitForResumeAsync(SqlFileRunWindow window)
    {
        var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnResume(object? sender, EventArgs e) => resume.TrySetResult(true);
        window.ResumeRequested += OnResume;
        window.Closed += (_, _) => resume.TrySetResult(false);
        return resume.Task.ContinueWith(
            t =>
            {
                window.ResumeRequested -= OnResume;
                return t.Result;
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>One file: the job off the UI thread, the summary and the errors in the SQL log; <c>null</c> if the job failed.</summary>
    private async Task<SqlFileResult?> RunFileJobAsync(SqlFileRunWindow window, SqlFileJob job, string path)
    {
        var progress = new Progress<SqlFileProgress>(window.Show);
        SqlFileResult result;
        try
        {
            result = await Task.Run(() => job.RunAsync(progress, window.Token), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _context.Log.Append(LogCategory.Error, $"File {path}: {ex.Message}");
            window.Finish("Error: " + ex.Message, canResume: false);
            return null;
        }
        _context.Settings.Query.RecentFiles = SqlFile.AddRecent(_context.Settings.Query.RecentFiles, path);
        _context.Diagnostics.Write(Eunomia.App.Diagnostics.DiagnosticLevel.Info, "import",
            $"Run SQL file {path}: {result.Statements} statements, {result.Errors} errors, {result.BytesRead} bytes, completed: {result.Completed}");
        foreach (var error in result.ErrorList.Take(100))
        {
            _context.Log.Append(LogCategory.Error, string.Create(CultureInfo.InvariantCulture, $"Error in query #{error.Statement} (line {error.Line}): {error.Message}"));
        }
        _context.Log.Append(
            LogCategory.Info,
            string.Create(CultureInfo.InvariantCulture, $"File {path} {(result.Completed ? string.Empty : "partially ")}executed, with {result.Statements} queries and {result.AffectedRows} affected rows"));
        if (result.StoppedOnError)
        {
            _context.Log.Append(LogCategory.Info, "Notice: You can disable the \"Stop on errors in batch mode\" option to ignore such errors");
        }
        else if (result.Completed && result.Errors > 0)
        {
            window.Show(new SqlFileProgress(result.BytesRead, result.TotalBytes, result.Statements, result.Errors, result.AffectedRows, result.Elapsed));
            _context.Log.Append(LogCategory.Error, string.Create(CultureInfo.InvariantCulture,
                $"100% of your file has been processed, but there were {result.Errors} errors when executing {result.Statements} queries. Please check the SQL log panel."));
        }
        return result;
    }

    /// <summary>Import jobs stopped in an earlier run: Resume (connects the session), discard, or leave for later.</summary>
    private async Task ResumeInterruptedJobsAsync()
    {
        if (_context.TransferJournal is not { } journal || Sessions is not { } sessions)
        {
            return;
        }
        foreach (var entry in journal.List().Where(e => e.Kind == TransferJobKind.SqlImport))
        {
            var percent = entry.InputSize > 0 ? entry.Offset * 100 / entry.InputSize : 0;
            var answer = await MessageDialog.ShowAsync(this, "Interrupted import",
                string.Create(CultureInfo.CurrentCulture, $"The import of file {entry.Path} into session \"{entry.Session}\" stopped after {entry.Count:N0} queries ({percent}%, line {entry.Line:N0}).")
                + (entry.LastStatement is { } last ? "\n\nLast executed query:\n" + last : string.Empty)
                + "\n\nResume it now? \"No\" discards it, \"Cancel\" keeps it for later.",
                MessageDialogButtons.YesNoCancel);
            if (answer == MessageDialogResult.No)
            {
                journal.Delete(entry.Id);
                continue;
            }
            if (answer != MessageDialogResult.Yes)
            {
                continue;
            }
            var definition = sessions.Catalog.FindByPath(entry.Session);
            var open = definition is null ? null : sessions.Connector.Find(definition.Id);
            if (definition is not null && open is not { Host.State: SessionState.Ready } && await ConnectAsync(this, definition, null, showHostTab: false))
            {
                open = sessions.Connector.Find(definition.Id);
            }
            if (open is not { Host.State: SessionState.Ready })
            {
                await MessageDialog.ShowAsync(this, "Interrupted import", $"Session \"{entry.Session}\" is not available.", MessageDialogButtons.Ok);
                continue;
            }
            if (!await ConfirmWritesAsync(open, $"Resume the import of \"{Path.GetFileName(entry.Path)}\"?"))
            {
                // The import's statements change data: refused (read-only) or not confirmed like a new Run SQL file,
                // and the journal stays for later.
                continue;
            }
            RunningFiles = RunSqlFilesAsync(open, [], entry.Options.GetValueOrDefault("encoding") ?? SqlFile.AutoDetect, entry);
            await RunningFiles;
        }
    }
}
