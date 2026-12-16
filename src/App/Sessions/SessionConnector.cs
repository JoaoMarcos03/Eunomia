using System.Globalization;
using Eunomia.App.Secrets;
using Eunomia.Drivers.Abstractions;
using Eunomia.Engine.Execution;
using Eunomia.Engine.Sql;
using Eunomia.Engine.Sql.Splitting;

namespace Eunomia.App.Sessions;

/// <summary>Credentials asked for at connection time ("Prompt for credentials" or a password that is not saved).</summary>
public sealed record LoginCredentials(string User, string Password);

/// <summary>An open session: the saved definition (a copy from when it opened) and the SessionHost.</summary>
public sealed class OpenSession(SessionDefinition definition, SessionHost host)
{
    public SessionDefinition Definition { get; } = definition;

    public SessionHost Host { get; } = host;

    /// <summary>The session's metadata cache (databases, objects, tables).</summary>
    public Eunomia.Engine.Metadata.MetadataCache Metadata { get; } = new(host, new Eunomia.Engine.Metadata.MetadataOptions
    {
        FullTableStatus = definition.FullTableStatus,
        Databases = definition.Databases,
        HideDatabasePattern = definition.HideDatabasePattern,
    });

    /// <summary>Objects already selected in this session (the others show dimmed in the tree, appendix D A2).</summary>
    public HashSet<string> SelectedObjects { get; } = new(StringComparer.Ordinal);

    /// <summary>The session's favourites (<see cref="ObjectPath.Of"/> paths), loaded from <c>app.db</c> on opening.</summary>
    public HashSet<string> Favorites { get; } = new(StringComparer.Ordinal);

    public Guid Id => Definition.Id;

    public string Name => Definition.Path;

    /// <summary>Session colour (FAM-S02), or its environment's (Q.3), as 0xRRGGBB; <c>null</c> = none.</summary>
    public uint? Color => Definition.DisplayColor;

    /// <summary>
    /// SQL language of the session's engine (names inserted in the editor, keywords and functions, highlighting); before
    /// connecting, MySQL's (every connection type belongs to the MySQL family).
    /// </summary>
    public ISqlLanguage Language => Host.ServerServices?.Server.Engine switch
    {
        null or DbEngine.MySql or DbEngine.MariaDb => SqlLanguages.MySql,
        var engine => throw new NotSupportedException($"No SQL language for {engine}."),
    };
}

/// <summary>
/// Connects saved sessions to the engine (FAM-S07): converts the Session Manager definition for the SessionHost, resolves
/// secrets at opening time (vault, or credentials asked for that only live in memory), updates the statistics
/// (FAM-S08) and keeps the list of open sessions. Several sessions open at the same time, isolated from each other.
/// </summary>
public sealed class SessionConnector(
    IDbProvider provider,
    ISecretStore secrets,
    ISshTunnelFactory? ssh,
    ISessionLog? log,
    TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly MemorySecretStore _prompted = new();
    private readonly List<OpenSession> _open = [];
    private readonly Dictionary<Guid, SemaphoreSlim> _connecting = [];
    private readonly Lock _gate = new();

    public IReadOnlyList<OpenSession> Open
    {
        get
        {
            lock (_gate)
            {
                return [.. _open];
            }
        }
    }

    public event EventHandler<OpenSession>? SessionOpened;

    public event EventHandler<OpenSession>? SessionClosed;

    public OpenSession? Find(Guid id) => Open.FirstOrDefault(s => s.Id == id);

    /// <summary>The session needs credentials before connecting (HeidiSQL's login dialog).</summary>
    public bool NeedsCredentials(SessionDefinition session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return NetTypes.IsSupported(session.NetType)
               && (session.LoginPrompt
                   || ((!session.PasswordSaved || !secrets.IsPersistent) && !session.WindowsAuth
                       && secrets.Get(SecretKeys.Password(session.Id)) is null && _prompted.Get(SecretKeys.Password(session.Id)) is null));
    }

    /// <summary>
    /// Connects. If it is already open, returns the existing one (like HeidiSQL's "Connect to", which only focuses the node).
    /// Errors (including <see cref="SshHostKeyException"/>) reach the caller; the failure statistic goes up. One connect at a
    /// time per session: a second one waits and gets the first one's session. A failed or closed session is replaced, and
    /// its host disposed.
    /// </summary>
    public async Task<OpenSession> ConnectAsync(SessionDefinition session, LoginCredentials? credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!NetTypes.IsSupported(session.NetType))
        {
            throw new NotSupportedException($"\"{NetTypes.DisplayName(session.NetType)}\" is not supported in this version.");
        }
        SemaphoreSlim gate;
        lock (_gate)
        {
            if (!_connecting.TryGetValue(session.Id, out gate!))
            {
                _connecting[session.Id] = gate = new SemaphoreSlim(1, 1);
            }
        }
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ConnectOnceAsync(session, credentials, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<OpenSession> ConnectOnceAsync(SessionDefinition session, LoginCredentials? credentials, CancellationToken cancellationToken)
    {
        var replaced = Find(session.Id);
        if (replaced is not null && replaced.Host.State is not (SessionState.Failed or SessionState.Closed))
        {
            return replaced;
        }
        var definition = session.Clone();
        var passwordKey = SecretKeys.Password(session.Id);
        var previousPassword = _prompted.Get(passwordKey);
        if (credentials is not null)
        {
            definition.User = credentials.User;
            // Needed while connecting (ResolveSecret); it stays in memory only if the connection succeeds.
            _prompted.Set(passwordKey, credentials.Password);
        }
        var settings = ToSettings(definition);
        SessionHost? host = null;
        host = new SessionHost(settings, new SessionServices
        {
            Provider = provider,
            Ssh = ssh,
            ResolveSecret = ResolveSecretAsync,
            Log = log is not null && definition.LogFilePath is { Length: > 0 } file && (definition.LogDdl || definition.LogDml)
                ? new QueryFileLog(log, file, definition.LogDdl, definition.LogDml)
                : log,
            SplitScript = script => SqlSplitter.Split(script, backslashEscapes: host?.ServerServices?.Dialect.BackslashEscapes ?? true).Select(s => s.Text).ToList(),
            Clock = _clock,
        });
        try
        {
            await host.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (credentials is not null)
            {
                // A wrong password must not stay cached (NeedsCredentials would stop asking for it).
                if (previousPassword is null)
                {
                    _prompted.Delete(passwordKey);
                }
                else
                {
                    _prompted.Set(passwordKey, previousPassword);
                }
            }
            session.Statistics.RefusedCount++;
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        session.Statistics.ConnectCount++;
        session.Statistics.LastConnect = _clock.GetUtcNow();
        session.Statistics.ServerVersionFull = host.Server is { } server
            ? server.VersionText + (server.VersionComment is { Length: > 0 } c ? " - " + c : string.Empty)
            : session.Statistics.ServerVersionFull;
        var open = new OpenSession(definition, host);
        lock (_gate)
        {
            _open.RemoveAll(o => o.Id == session.Id);
            _open.Add(open);
        }
        if (replaced is not null)
        {
            // Its connections, tunnel and keep-alive timer go, and with the host the handlers subscribed to it.
            await replaced.Host.DisposeAsync().ConfigureAwait(false);
        }
        SessionOpened?.Invoke(this, open);
        return open;
    }

    /// <summary>
    /// Connects only to list the databases (drop-down of the Databases field, appendix A §6): a single temporary connection,
    /// left out of the list of open sessions and of the statistics.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListDatabasesAsync(SessionDefinition session, LoginCredentials? credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var probe = session.Clone();
        probe.Id = Guid.NewGuid();
        // The session's secrets as ResolveSecretAsync finds them: asked for in this run first, then the vault.
        foreach (var (from, to) in SecretKeys.All(session.Id).Zip(SecretKeys.All(probe.Id)))
        {
            if ((_prompted.Get(from) ?? secrets.Get(from)) is { } value)
            {
                _prompted.Set(to, value);
            }
        }
        if (credentials is not null)
        {
            probe.User = credentials.User;
            _prompted.Set(SecretKeys.Password(probe.Id), credentials.Password);
        }
        var settings = ToSettings(probe) with { SeparateMetadataConnection = false, KeepAlive = null, StartupScriptPath = null };
        var host = new SessionHost(settings, new SessionServices { Provider = provider, Ssh = ssh, ResolveSecret = ResolveSecretAsync, Clock = _clock });
        try
        {
            await host.ConnectAsync(cancellationToken).ConfigureAwait(false);
            return await host.RunMetadataAsync((h, ct) => h.Metadata.GetCatalogsAsync(ct), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await host.DisposeAsync().ConfigureAwait(false);
            foreach (var key in SecretKeys.All(probe.Id))
            {
                _prompted.Delete(key);
            }
        }
    }

    /// <summary>
    /// Command line, before connecting <paramref name="session"/> (from <see cref="CommandLine.Resolve"/>): a <c>-d</c> clone with
    /// overrides has a new id, so it takes the saved session's secrets; <c>--ssh-password</c> goes on top. Memory only, never
    /// the vault (<c>-p</c> arrives as the login credentials).
    /// </summary>
    public void ApplyCommandLineSecrets(CommandLineRequest request, SessionDefinition session, SessionCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(catalog);
        if (request.SessionPath is { } path && catalog.FindByPath(path) is { } saved && saved.Id != session.Id)
        {
            foreach (var (from, to) in SecretKeys.All(saved.Id).Zip(SecretKeys.All(session.Id)))
            {
                if (secrets.Get(from) is { } value)
                {
                    _prompted.Set(to, value);
                }
            }
        }
        if (request.SshPassword is { } sshPassword)
        {
            _prompted.Set(SecretKeys.SshPassword(session.Id), sshPassword);
        }
    }

    public async Task DisconnectAsync(OpenSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_gate)
        {
            _open.Remove(session);
        }
        foreach (var key in SecretKeys.All(session.Id))
        {
            _prompted.Delete(key);
        }
        await session.Host.DisposeAsync().ConfigureAwait(false);
        SessionClosed?.Invoke(this, session);
    }

    public async Task DisconnectAllAsync()
    {
        foreach (var s in Open)
        {
            await DisconnectAsync(s).ConfigureAwait(false);
        }
    }

    private ValueTask<string> ResolveSecretAsync(SecretReference reference, CancellationToken cancellationToken) =>
        ValueTask.FromResult(_prompted.Get(reference.Key) ?? secrets.Get(reference.Key) ?? string.Empty);

    /// <summary>Session Manager definition → SessionHost parameters (TLS, SSH, timeouts, replay).</summary>
    public SessionConnectionSettings ToSettings(SessionDefinition s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var hasPassword = s.LoginPrompt || s.PasswordSaved || secrets.Get(SecretKeys.Password(s.Id)) is not null || _prompted.Get(SecretKeys.Password(s.Id)) is not null;
        var tls = !s.Ssl.Active ? TlsMode.Preferred : s.Ssl.Verification switch
        {
            0 => TlsMode.Required,
            1 => TlsMode.VerifyCa,
            _ => TlsMode.VerifyFull,
        };
        SshTunnelOptions? sshOptions = null;
        if (s.Ssh.Active)
        {
            var sshPassword = (secrets.Get(SecretKeys.SshPassword(s.Id)) ?? _prompted.Get(SecretKeys.SshPassword(s.Id))) is not null
                ? new SecretReference(SecretKeys.SshPassword(s.Id))
                : (SecretReference?)null;
            sshOptions = new SshTunnelOptions(
                string.IsNullOrWhiteSpace(s.Ssh.Host) ? s.Host : s.Ssh.Host,
                s.Ssh.Port,
                s.Ssh.User,
                sshPassword,
                string.IsNullOrWhiteSpace(s.Ssh.PrivateKeyFile) ? null : s.Ssh.PrivateKeyFile,
                s.Ssh.LocalPort)
            {
                UseAgent = s.Ssh.UseAgent,
                Timeout = TimeSpan.FromSeconds(Math.Max(1, s.Ssh.Timeout) + 6),
            };
        }
        var user = s.WindowsAuth ? Environment.UserName : s.User;
        var options = new ConnectionOptions(
            s.Ssh.Active && string.IsNullOrWhiteSpace(s.Host) ? "127.0.0.1" : s.Host,
            s.Port,
            user,
            hasPassword ? new SecretReference(SecretKeys.Password(s.Id)) : null,
            InitialDatabase: null,
            Tls: tls,
            Ssh: sshOptions,
            Compression: s.Compressed,
            ConnectTimeout: TimeSpan.FromSeconds(15))
        {
            TlsFiles = s.Ssl.Active
                ? new TlsFiles(Empty(s.Ssl.CaCertificate), Empty(s.Ssl.Certificate), Empty(s.Ssl.PrivateKey), Empty(s.Ssl.Cipher))
                : null,
            CleartextAuth = s.CleartextAuth,
        };
        return new SessionConnectionSettings(s.Path, options)
        {
            StartupScriptPath = Empty(s.StartupScript),
            KeepAlive = s.KeepAlive > 0 ? TimeSpan.FromSeconds(s.KeepAlive) : null,
            QueryTimeout = s.QueryTimeout > 0 ? TimeSpan.FromSeconds(s.QueryTimeout) : null,
            SeparateMetadataConnection = s.MetadataConnection,
            MaxJobConnections = Math.Max(1, s.JobConnections),
            TimeZone = s.LocalTimeZone ? LocalOffset(_clock) : null,
            ConnectDescription = $"Connecting to {s.Host} via {NetTypes.DisplayName(s.NetType)}, username {user}, using password: {(hasPassword ? "Yes" : "No")} ...",
            ReadOnly = s.ReadOnly,
        };
    }

    /// <summary>"Use own client time zone": the current Windows offset (like HeidiSQL, without following daylight saving changes).</summary>
    public static string LocalOffset(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var offset = clock.GetLocalNow().Offset;
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var abs = offset.Duration();
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{abs.Hours:00}:{abs.Minutes:00}");
    }

    private static string? Empty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
