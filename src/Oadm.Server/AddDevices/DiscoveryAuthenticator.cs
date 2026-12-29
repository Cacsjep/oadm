using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

using Oadm.Core.Discovery;
using Oadm.Core.Security;
using Oadm.Core.Sites;
using Oadm.Core.Vapix;

using SdkDeviceStatus = Oadm.Sdk.Devices.DeviceStatus;

namespace Oadm.Server.AddDevices;

/// <summary>Outcome of the automatic login of a discovered device.</summary>
public enum DeviceAuthState
{
    /// <summary>Not probed yet, or a login is running.</summary>
    Pending,

    /// <summary>A known credential (or one the technician entered) worked.</summary>
    Authenticated,

    /// <summary>Factory default: no admin password yet.</summary>
    PasswordNotSet,

    /// <summary>No known credential worked.</summary>
    LoginFailed,

    /// <summary>The device did not answer.</summary>
    Unreachable,

    /// <summary>The serial is managed already.</summary>
    AlreadyAdded,
}

/// <summary>What the add page shows for a discovered device. Never contains a password.</summary>
/// <param name="State">Login outcome.</param>
/// <param name="UserName">User of the credential that worked.</param>
/// <param name="CredentialId">"list:&lt;id&gt;" or "entered".</param>
/// <param name="Detail">User facing reason for LoginFailed and Unreachable.</param>
/// <param name="PassphrasePolicy">Factory default only: systemready passphrasepolicy.</param>
public sealed record DeviceAuthResult(
    DeviceAuthState State,
    string? UserName = null,
    string? CredentialId = null,
    string? Detail = null,
    string? PassphrasePolicy = null)
{
    public static DeviceAuthResult Pending { get; } = new(DeviceAuthState.Pending);
}

/// <summary>
/// Logs in to discovered devices automatically, server side, with the technician's credentials:
/// the credentials typed on the add page (RetryAuth) and the encrypted credential list (Settings
/// page, in the order added); passwords of managed devices are never tried on new devices. At most
/// <see cref="MaxAttemptsPerDevice"/> rejected credentials per device and one attempt at a time per
/// device, so a brute-force protection on the device is never triggered by OADM.
/// Before any credential is sent the device must pass the anonymous Axis check
/// (<c>basicdeviceinfo getAllUnrestrictedProperties</c> with a 12-hex serial number equal to the
/// discovered one and a ProdNbr) on the scheme the credential goes to. Logins go to HTTPS first,
/// then HTTP, Digest preferred over Basic; Basic over plain HTTP only to such a verified device
/// (<see cref="VapixConnectionOptions.AllowBasicOverHttp"/>). One attempt is
/// <c>basicdeviceinfo getAllProperties</c> with the credential (plus <c>param.cgi</c> network
/// parameters on devices with anonymous access, where the first call proves nothing); a different
/// serial at the address counts as unreachable. Results are kept per discovery session and serial
/// (sessions expire <see cref="SessionLifetime"/> after their last use) together with the
/// credential that worked, which <see cref="AddDevicesGrpcService.Commit"/> stores for the new
/// device. Passwords stay in server memory and the database; results carry only user names.
/// <para>The credential list is tried only in sessions that allow it (<see cref="AllowCredentialList"/>: a user with all
/// devices, the server itself); a session of a user with a device group tries only the credentials typed for it
/// (docs/spec/device-scope.md, Decisions "Credential list"). Fail closed: a session allows nothing by itself.</para>
/// </summary>
public sealed partial class DiscoveryAuthenticator : IDisposable
{
    /// <summary>Most known credentials tried on one device.</summary>
    public const int MaxAttemptsPerDevice = 4;

    /// <summary>More credentials chosen than a device gets tried.</summary>
    public const string TooManyChosenText = "Choose at most 4 credentials.";

    /// <summary>Devices logged in to at the same time.</summary>
    public const int Parallelism = 64;

    /// <summary>Credential id of credentials the technician typed (RetryAuth) and did not save.</summary>
    public const string EnteredCredentialId = "entered";

    private readonly CredentialListStore _credentialList;
    private readonly IVapixConnector _connector;
    private readonly TimeProvider _time;
    private readonly ILogger<DiscoveryAuthenticator> _logger;
    private readonly ConcurrentDictionary<string, AuthSession> _sessions = new(StringComparer.Ordinal);
    private long _lastPruneTicks = long.MinValue / 2; // the first look prunes
    private readonly SemaphoreSlim _parallel = new(Parallelism);
    private readonly CancellationTokenSource _stopping = new();
    private readonly BasicOverHttpSetting? _basicOverHttp;
    private readonly Discovery.IDiscoveryBackend? _discovery;

    public DiscoveryAuthenticator(
        CredentialListStore credentialList,
        IVapixConnector connector,
        TimeProvider time,
        ILogger<DiscoveryAuthenticator> logger,
        BasicOverHttpSetting? basicOverHttp = null,
        Discovery.IDiscoveryBackend? sessions = null)
    {
        _discovery = sessions;
        _basicOverHttp = basicOverHttp;
        _credentialList = credentialList;
        _connector = connector;
        _time = time;
        _logger = logger;
        _credentialList.Changed += OnCredentialListChanged;
    }

    /// <summary>Timeout of one login request.</summary>
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Auth results of a session are forgotten this long after the session was last used.</summary>
    public TimeSpan SessionLifetime { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>The current result for a serial of a session (Pending when unknown).</summary>
    public DeviceAuthResult Get(string sessionId, string serial) =>
        _sessions.TryGetValue(sessionId, out var session) ? session.Get(serial)?.Result ?? DeviceAuthResult.Pending : DeviceAuthResult.Pending;

    /// <summary>The credentials that worked for a serial of a session, server side only.</summary>
    /// <summary>Logins running now (tests: a forgotten session's login has ended).</summary>
    internal int RunningLogins => Parallelism - _parallel.CurrentCount;

    internal DeviceCredentials? MatchedCredentials(string sessionId, string serial) =>
        _sessions.TryGetValue(sessionId, out var session) ? session.Get(serial)?.Credentials : null;

    /// <summary>
    /// Called for every discovery event: starts the automatic login once per device state
    /// (address, scheme, probe status). Managed serials become AlreadyAdded without a login.
    /// </summary>
    public void Ensure(string sessionId, DiscoveredDevice device, bool alreadyManaged)
    {
        ArgumentNullException.ThrowIfNull(device);
        var session = Session(sessionId);
        var key = string.Join('|', device.Route, device.ConnectAddress, device.Scheme, device.Status, alreadyManaged);
        int version;
        bool otherDevice;
        lock (session.Gate)
        {
            var entry = session.Get(device.Serial);
            if (entry is not null && (entry.Key == key || entry.Result.State == DeviceAuthState.Authenticated && !alreadyManaged))
            {
                return; // same state, or a login already worked (keep it, also when the address follows a new observation)
            }

            version = session.NextVersion();
            otherDevice = !alreadyManaged && session.ExpectedSerial is { } expected
                && !string.Equals(device.Serial, expected, StringComparison.OrdinalIgnoreCase);
            var initial = alreadyManaged
                ? new DeviceAuthResult(DeviceAuthState.AlreadyAdded)
                : otherDevice
                ? new DeviceAuthResult(DeviceAuthState.Unreachable, Detail: OtherDeviceText(device.Serial, session.ExpectedSerial!))
                : device.Status switch
                {
                    DiscoveredDeviceStatus.PasswordNotSet => new DeviceAuthResult(DeviceAuthState.PasswordNotSet),
                    DiscoveredDeviceStatus.Unreachable => new DeviceAuthResult(DeviceAuthState.Unreachable, Detail: device.Problem ?? NoAxisAnswerText),
                    _ => DeviceAuthResult.Pending,
                };
            // Rejected credentials stay counted for the serial (lockout protection survives a new address).
            session.Set(device.Serial, new AuthEntry(key, version, initial, null, device, entry?.Attempts ?? 0, entry?.Tried ?? []));
        }

        session.Notify(device.Serial);
        if (alreadyManaged || otherDevice)
        {
            return;
        }

        switch (device.Status)
        {
            case DiscoveredDeviceStatus.PasswordNotSet:
                session.Track(Core.Auth.CallerContext.RunDetached(() => ReadPolicyAsync(session, device, version, session.Token)));
                break;
            case DiscoveredDeviceStatus.CredentialsRequired or DiscoveredDeviceStatus.AnonymousAccess:
                session.Track(Core.Auth.CallerContext.RunDetached(() => TryKnownCredentialsAsync(session, device, version, session.Token)));
                break;
        }
    }

    /// <summary>
    /// Logs in with credentials the technician typed, right away. On success the credential is kept
    /// for the add (and stored in the credential list when <paramref name="saveToList"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The device is factory default (nothing to log in to).</exception>
    public Task<DeviceAuthResult> RetryAsync(string sessionId, DiscoveredDevice device, string userName, string password, bool saveToList, CancellationToken ct) =>
        RetryAsync(sessionId, device, userName, password, saveToList, [], ct);

    /// <summary>
    /// Logs in with credentials the technician typed, right away. On success the credential is kept
    /// for the add (and stored in the credential list when <paramref name="saveToList"/>), and it is
    /// tried on every device of this session and of <paramref name="relatedSessionIds"/> (the other
    /// sessions of the same add page) whose login failed: at most <see cref="MaxAttemptsPerDevice"/>
    /// rejected credentials per device, one login at a time per device. Those devices show Pending
    /// before this method returns; their results reach the session watchers.
    /// </summary>
    /// <exception cref="InvalidOperationException">The device is factory default (nothing to log in to).</exception>
    public async Task<DeviceAuthResult> RetryAsync(
        string sessionId,
        DiscoveredDevice device,
        string userName,
        string password,
        bool saveToList,
        IEnumerable<string> relatedSessionIds,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(relatedSessionIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (device.Status == DiscoveredDeviceStatus.PasswordNotSet)
        {
            throw new InvalidOperationException("The device has no password yet (factory default); set its first password instead.");
        }

        var session = Session(sessionId);
        if (session.ExpectedSerial is { } expected && !string.Equals(device.Serial, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(OtherDeviceText(device.Serial, expected));
        }

        int version;
        var key = string.Join('|', device.Route, device.ConnectAddress, device.Scheme, device.Status, false);
        AuthEntry? before;
        lock (session.Gate)
        {
            before = session.Get(device.Serial);
            version = session.NextVersion();
            session.Set(device.Serial, new AuthEntry(key, version, DeviceAuthResult.Pending, null, device, before?.Attempts ?? 0, before?.Tried ?? []));
        }

        session.Notify(device.Serial);
        var user = userName.Trim();
        var credentials = new DeviceCredentials(user, password);
        var outcome = await TryOneAsync(device, user, password, new AxisCheck(), ct).ConfigureAwait(false);
        DeviceAuthResult result;
        if (outcome.Kind == AttemptKind.Ok)
        {
            var credentialId = EnteredCredentialId;
            if (saveToList)
            {
                try
                {
                    var saved = await _credentialList.AddAsync(user, password, ct).ConfigureAwait(false);
                    credentialId = "list:" + saved.Id.ToString("N");
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    LogSaveFailed(device.Serial, ex.Message);
                }
            }

            result = new DeviceAuthResult(DeviceAuthState.Authenticated, user, credentialId);
            Apply(session, device.Serial, version, result, credentials);
        }
        else
        {
            result = outcome.Kind switch
            {
                AttemptKind.Rejected => new DeviceAuthResult(DeviceAuthState.LoginFailed, Detail: "The user name or password is wrong."),
                AttemptKind.BasicOnly or AttemptKind.Blocked => new DeviceAuthResult(DeviceAuthState.LoginFailed, Detail: outcome.Detail),
                _ => new DeviceAuthResult(DeviceAuthState.Unreachable, Detail: outcome.Detail),
            };
            if (outcome.Kind == AttemptKind.NotAxis)
            {
                LogNotAxis(device.Serial, device.ConnectAddress);
            }

            if (outcome.Kind == AttemptKind.Rejected)
            {
                // Typed by the technician: not counted against the automatic attempts, but never tried again automatically.
                RecordRejected(session, device.Serial, version, credentials, countAttempt: false);
            }

            Apply(session, device.Serial, version, result, null);
        }

        LogRetry(device.Serial, result.State);
        if (result.State == DeviceAuthState.Authenticated)
        {
            // A working credential: the other devices of the add page whose login failed get it too.
            var candidate = new Candidate(result.CredentialId ?? EnteredCredentialId, credentials);
            var targets = new List<AuthSession> { session };
            foreach (var related in relatedSessionIds.Where(id => !string.IsNullOrWhiteSpace(id) && id != sessionId).Distinct(StringComparer.Ordinal))
            {
                if (_sessions.TryGetValue(related, out var other))
                {
                    targets.Add(other);
                }
            }

            foreach (var target in targets)
            {
                target.AddEntered(candidate);
                await StartFollowUpsAsync(target).ConfigureAwait(false);
            }
        }

        return result;
    }

    /// <summary>
    /// Credentials for the devices of one session only (a line of an imported device list, "Add manually"
    /// probe): the automatic login tries them first, then the credential list. Server memory only, never
    /// saved to the credential list; a rejected one counts as an automatic attempt.
    /// </summary>
    public void AddSessionCredential(string sessionId, string userName, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrEmpty(password);
        Session(sessionId).AddEntered(new Candidate(EnteredCredentialId, new DeviceCredentials(userName.Trim(), password)));
    }

    /// <summary>
    /// The automatic login of the session may try the credential list (a user with all devices, the server itself). Call it
    /// before the first device of the session is seen; without it the session tries only credentials typed for it.
    /// </summary>
    public void AllowCredentialList(string sessionId, IReadOnlyList<Guid>? chosen = null)
    {
        var session = Session(sessionId);
        session.Chosen = chosen is { Count: > 0 } ? [.. chosen.Select(id => "list:" + id.ToString("N"))] : null;
        session.UsesCredentialList = true;
    }

    /// <summary>Whether the session may try the credential list.</summary>
    public bool UsesCredentialList(string sessionId) => _sessions.TryGetValue(sessionId, out var session) && session.UsesCredentialList;

    /// <summary>
    /// The device a probe session expects (the MAC address of an AXIS Device Manager export line): a device with another
    /// serial is not logged in to at all, so neither the line's password nor the credential list reaches it.
    /// </summary>
    public void SetExpectedSerial(string sessionId, string serial)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        Session(sessionId).ExpectedSerial = serial.Trim().ToUpperInvariant();
    }

    /// <summary>Text of a device that is not the one the session expects (no password was sent).</summary>
    public static string OtherDeviceText(string found, string expected) =>
        $"Another device answers at this address ({found}, expected {expected}). No password was sent.";

    /// <summary>
    /// Starts a login with the credentials not tried yet (credential list, entered ones) on every device
    /// of the session whose login failed and that has attempts left. Claimed devices show Pending.
    /// </summary>
    private async Task StartFollowUpsAsync(AuthSession session)
    {
        IReadOnlyList<Candidate> candidates;
        try
        {
            candidates = await AllCandidatesAsync(session).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return; // server stopping
        }

        var claimed = new List<(DiscoveredDevice Device, int Version)>();
        lock (session.Gate)
        {
            foreach (var (serial, entry) in session.Entries())
            {
                if (entry.Result.State != DeviceAuthState.LoginFailed || entry.Device is null
                    || entry.Attempts >= MaxAttemptsPerDevice || !candidates.Any(c => !entry.Tried.Contains(KeyOf(c.Credentials))))
                {
                    continue;
                }

                var version = session.NextVersion();
                session.Set(serial, entry with { Version = version, Result = DeviceAuthResult.Pending, Credentials = null });
                claimed.Add((entry.Device, version));
            }
        }

        foreach (var (device, version) in claimed)
        {
            session.Notify(device.Serial);
            session.Track(Core.Auth.CallerContext.RunDetached(() => TryKnownCredentialsAsync(session, device, version, session.Token)));
        }

        if (claimed.Count > 0)
        {
            LogFollowUp(claimed.Count);
        }
    }

    /// <summary>Entered credentials first (they just worked on a device of the page), then the known ones.</summary>
    private async Task<IReadOnlyList<Candidate>> AllCandidatesAsync(AuthSession session)
    {
        if (!session.UsesCredentialList)
        {
            return session.Entered(); // a user with a device group: only what was typed for this session
        }

        var known = await session.CandidatesAsync(LoadCandidatesAsync).ConfigureAwait(false);
        // The page's choice in its order, else the first entries of the list: never more than a device gets tried, so
        // the credentials after them never count against the camera's brute force protection.
        IEnumerable<Candidate> tried = session.Chosen is { } chosen
            ? chosen.Select(id => known.FirstOrDefault(c => c.Id == id)).OfType<Candidate>()
            : known.Take(MaxAttemptsPerDevice);
        return [.. session.Entered(), .. tried];
    }

    /// <summary>Identity of a credential for "already tried" checks; the password itself is not kept twice.</summary>
    private static string KeyOf(DeviceCredentials credentials) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credentials.UserName + "\n" + credentials.Password)));

    /// <summary>Marks serials as added (after Commit), so open pages grey them out.</summary>
    public void MarkAdded(string sessionId, IEnumerable<string> serials)
    {
        ArgumentNullException.ThrowIfNull(serials);
        var session = Session(sessionId);
        foreach (var serial in serials)
        {
            lock (session.Gate)
            {
                var old = session.Get(serial);
                session.Set(serial, new AuthEntry((old?.Key ?? string.Empty) + "|added", session.NextVersion(), new DeviceAuthResult(DeviceAuthState.AlreadyAdded), null));
            }

            session.Notify(serial);
        }
    }

    /// <summary>Calls <paramref name="onChanged"/> with the serial whenever a result of the session changes.</summary>
    public IDisposable Subscribe(string sessionId, Action<string> onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        var session = Session(sessionId);
        session.Changed += onChanged;
        return new Unsubscriber(() => session.Changed -= onChanged);
    }

    /// <summary>Completes when no login of the session is running anymore.</summary>
    public async Task WhenIdleAsync(string sessionId, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(sessionId, out var session))
        {
            return;
        }

        while (session.Running() is { Length: > 0 } running)
        {
            await Task.WhenAll(running).WaitAsync(ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _credentialList.Changed -= OnCredentialListChanged;
        foreach (var session in _sessions.Values)
        {
            session.End();
        }

        _stopping.Cancel();
        _stopping.Dispose();
        _parallel.Dispose();
    }

    /// <summary>
    /// Drops sessions unused for <see cref="SessionLifetime"/>, now and then (at most once a minute, or once per lifetime when
    /// shorter), not on every call: a Commit of 30,000 devices looks its session up once per device.
    /// </summary>
    private void PruneSessions(DateTimeOffset now)
    {
        var every = SessionLifetime < TimeSpan.FromMinutes(1) ? SessionLifetime : TimeSpan.FromMinutes(1);
        var last = Interlocked.Read(ref _lastPruneTicks);
        if (now.UtcTicks - last < every.Ticks || Interlocked.CompareExchange(ref _lastPruneTicks, now.UtcTicks, last) != last)
        {
            return;
        }

        foreach (var (id, old) in _sessions)
        {
            // A session that still exists keeps its logins and its settings (credential list, expected device): recreated it
            // would try only typed credentials.
            if (now - old.LastUsed > SessionLifetime && old.Running().Length == 0 && _discovery?.IsActive(id) != true)
            {
                if (_sessions.TryRemove(id, out var gone))
                {
                    gone.End();
                }
            }
        }
    }

    private AuthSession Session(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var now = _time.GetUtcNow();
        PruneSessions(now);
        var session = _sessions.GetOrAdd(sessionId, _ => new AuthSession());
        session.LastUsed = now;
        return session;
    }

    /// <summary>A credential was added to (or removed from) the list: reload it and try new ones on failed devices.</summary>
    private void OnCredentialListChanged(object? sender, EventArgs e)
    {
        foreach (var session in _sessions.Values.Where(s => s.UsesCredentialList))
        {
            session.ResetCandidates();
            session.Track(Core.Auth.CallerContext.RunDetached(() => StartFollowUpsAsync(session)));
        }
    }

    /// <summary>
    /// Tries the credentials the device has not rejected yet, in order (entered ones, then the credential
    /// list), until one works, the device does not answer or it rejected
    /// <see cref="MaxAttemptsPerDevice"/> of them. Candidates are read again before every attempt, so a
    /// credential added meanwhile is tried in the same run.
    /// </summary>
    private async Task TryKnownCredentialsAsync(AuthSession session, DiscoveredDevice device, int version, CancellationToken ct)
    {
        try
        {
            await _parallel.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var axis = new AxisCheck(); // anonymous Axis check, once per scheme and run
                while (true)
                {
                    var entry = session.Get(device.Serial);
                    if (entry is null || entry.Version != version)
                    {
                        return; // superseded by a retry or a new observation
                    }

                    ct.ThrowIfCancellationRequested(); // forgotten: no further credential is sent
                    var candidates = await AllCandidatesAsync(session).ConfigureAwait(false);
                    var candidate = entry.Attempts >= MaxAttemptsPerDevice
                        ? null
                        : candidates.FirstOrDefault(c => !entry.Tried.Contains(KeyOf(c.Credentials)));
                    if (candidate is null)
                    {
                        var detail = entry.Attempts switch
                        {
                            0 when !session.UsesCredentialList => NoTypedCredentialsText,
                            0 => "No known credentials. Log in once, or add credentials on the Credentials page.",
                            1 => "The known credential did not work.",
                            _ => string.Create(CultureInfo.InvariantCulture, $"None of the {entry.Attempts} known credentials worked."),
                        };
                        Apply(session, device.Serial, version, new DeviceAuthResult(DeviceAuthState.LoginFailed, Detail: detail), null);
                        LogLoginFailed(device.Serial, entry.Attempts);
                        return;
                    }

                    var outcome = await TryOneAsync(device, candidate.Credentials.UserName, candidate.Credentials.Password, axis, ct).ConfigureAwait(false);
                    if (outcome.Kind == AttemptKind.Ok)
                    {
                        Apply(session, device.Serial, version, new DeviceAuthResult(DeviceAuthState.Authenticated, candidate.Credentials.UserName, candidate.Id), candidate.Credentials);
                        LogAuthenticated(device.Serial, candidate.Credentials.UserName, candidate.Id);
                        return;
                    }

                    if (outcome.Kind is AttemptKind.BasicOnly or AttemptKind.Blocked)
                    {
                        // Blocked: no further credential (each would keep the block going), this one is not counted.
                        Apply(session, device.Serial, version, new DeviceAuthResult(DeviceAuthState.LoginFailed, Detail: outcome.Detail), null);
                        return;
                    }

                    if (outcome.Kind is AttemptKind.Unreachable or AttemptKind.NotAxis)
                    {
                        if (outcome.Kind == AttemptKind.NotAxis)
                        {
                            LogNotAxis(device.Serial, device.ConnectAddress);
                        }

                        Apply(session, device.Serial, version, new DeviceAuthResult(DeviceAuthState.Unreachable, Detail: outcome.Detail), null);
                        return;
                    }

                    RecordRejected(session, device.Serial, version, candidate.Credentials, countAttempt: true);
                }
            }
            finally
            {
                _parallel.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException)
        {
            // server stopping
        }
        catch (Exception ex)
        {
            LogAuthError(ex, device.Serial);
            Apply(session, device.Serial, version, new DeviceAuthResult(DeviceAuthState.LoginFailed, Detail: "The login could not be checked: " + ex.Message), null);
        }
    }

    private async Task ReadPolicyAsync(AuthSession session, DiscoveredDevice device, int version, CancellationToken ct)
    {
        try
        {
            using var client = _connector.Connect(DeviceConnections.For(device, device.Scheme ?? Uri.UriSchemeHttps, AttemptTimeout));
            var ready = await client.GetSystemReadyAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(ready.PassphrasePolicy))
            {
                Apply(session, device.Serial, version, new DeviceAuthResult(DeviceAuthState.PasswordNotSet, PassphrasePolicy: ready.PassphrasePolicy.Trim()), null);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The hint is optional; the device still enforces its own policy on add.
            LogPolicyFailed(device.Serial, ex.Message);
        }
    }

    /// <summary>The credential list in the order added. Passwords of managed devices are never candidates.</summary>
    private async Task<IReadOnlyList<Candidate>> LoadCandidatesAsync()
    {
        var ct = _stopping.Token;
        var result = new List<Candidate>();
        var seen = new HashSet<(string, string)>();
        foreach (var entry in await _credentialList.GetAllAsync(ct).ConfigureAwait(false))
        {
            if (seen.Add((entry.UserName, entry.Password)))
            {
                result.Add(new Candidate("list:" + entry.Id.ToString("N"), new DeviceCredentials(entry.UserName, entry.Password)));
            }
        }

        return result;
    }

    /// <summary>
    /// One login with one credential: HTTPS first, then HTTP (only the entered scheme for "Add manually" with a
    /// scheme). A scheme gets the credential only after the device passed the anonymous Axis check on it; a
    /// transport failure moves on to the next scheme, a rejection ends the attempt (one rejected credential).
    /// </summary>
    private async Task<Attempt> TryOneAsync(DiscoveredDevice device, string userName, string password, AxisCheck axis, CancellationToken ct)
    {
        string? noAnswer = null;
        foreach (var scheme in LoginSchemes(device))
        {
            var verdict = await axis.GetAsync(scheme, () => CheckAxisAsync(device, scheme, ct)).ConfigureAwait(false);
            if (verdict.Kind == AxisVerdictKind.Blocked)
            {
                return new Attempt(AttemptKind.Blocked, verdict.Detail); // every request is refused for now: nothing else is tried
            }

            if (verdict.Kind != AxisVerdictKind.Verified)
            {
                if (verdict.Kind == AxisVerdictKind.NoAnswer)
                {
                    noAnswer ??= verdict.Detail;
                }

                continue;
            }

            var outcome = await TryOneOnSchemeAsync(device, scheme, userName, password, ct).ConfigureAwait(false);
            if (!outcome.Transport)
            {
                return outcome;
            }

            axis.MarkUnreachable(scheme, outcome.Detail);
            noAnswer ??= outcome.Detail;
        }

        return axis.NotAxisDetail() is { } notAxis
            ? new Attempt(AttemptKind.NotAxis, notAxis)
            : new Attempt(AttemptKind.Unreachable, noAnswer ?? "The device did not answer on HTTPS or HTTP.");
    }

    /// <summary>HTTPS then HTTP; "Add manually" with an entered scheme ("https://cam:8443") uses only that one.</summary>
    internal static IReadOnlyList<string> LoginSchemes(DiscoveredDevice device) =>
        device.EnteredAddress is not null && device.Scheme is not null
            ? [device.Scheme]
            : [Uri.UriSchemeHttps, Uri.UriSchemeHttp];

    /// <summary>
    /// The anonymous Axis check on one scheme: <c>basicdeviceinfo getAllUnrestrictedProperties</c> must answer
    /// with a 12-hex serial number equal to the discovered one and a product number. Never sends a credential.
    /// AXIS OS 8.x does not answer that call without a login (401, verified on an AXIS Q6154-E with 8.40.104); there the
    /// login challenge's realm <c>AXIS_&lt;serial&gt;</c> must name the discovered serial.
    /// </summary>
    private async Task<AxisVerdict> CheckAxisAsync(DiscoveredDevice device, string scheme, CancellationToken ct)
    {
        try
        {
            using var client = _connector.Connect(DeviceConnections.For(device, scheme, AttemptTimeout));
            var properties = await client.GetUnrestrictedPropertiesAsync(ct).ConfigureAwait(false);
            return Judge(properties, device.Serial);
        }
        catch (VapixAuthenticationException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
        {
            // An Axis device answers this call without a login with 200 or 401; 403 is its brute force protection
            // (verified on an AXIS P3735-PLE with AXIS OS 13.0.114 on 2026-11-25: 5 failed logins, then 403 for every request).
            return new AxisVerdict(AxisVerdictKind.Blocked, Oadm.Sdk.Devices.DeviceMessages.BruteForceBlocked);
        }
        catch (VapixAuthenticationException ex) when (ex.RealmSerial is { } realmSerial)
        {
            return JudgeRealm(realmSerial, device.Serial);
        }
        catch (VapixException)
        {
            // It answered, but not like an Axis device (HTTP error, login required, no property list).
            return new AxisVerdict(AxisVerdictKind.NotAxis, NotAxisText);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new AxisVerdict(AxisVerdictKind.NoAnswer, "The device did not answer: " + ex.Message);
        }
    }

    /// <summary>
    /// The anonymous Axis check on the device's login schemes (HTTPS, then HTTP) without any credential: Verified on the
    /// first scheme that passes, else NotAxis when a scheme answered like something else, else NoAnswer. Used by the
    /// automatic add before it decides anything (also for factory-default devices, which get no login).
    /// </summary>
    internal async Task<AxisVerdict> CheckAxisAsync(DiscoveredDevice device, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(device);
        AxisVerdict? notAxis = null;
        AxisVerdict? noAnswer = null;
        foreach (var scheme in LoginSchemes(device))
        {
            var verdict = await CheckAxisAsync(device, scheme, ct).ConfigureAwait(false);
            switch (verdict.Kind)
            {
                case AxisVerdictKind.Verified or AxisVerdictKind.Blocked:
                    return verdict;
                case AxisVerdictKind.NotAxis:
                    notAxis ??= verdict;
                    break;
                default:
                    noAnswer ??= verdict;
                    break;
            }
        }

        return notAxis ?? noAnswer ?? new AxisVerdict(AxisVerdictKind.NoAnswer, "The device did not answer on HTTPS or HTTP.");
    }

    /// <summary>
    /// Forgets a session at once (the automatic add uses one session per device; an add page session stopped for an access
    /// change): its running logins end before their next credential, so none keeps the credential list.
    /// </summary>
    public void Forget(string sessionId)
    {
        if (_sessions.TryRemove(sessionId, out var session))
        {
            session.End();
        }
    }

    /// <summary>Whether anonymous basicdeviceinfo properties are a valid Axis answer for the expected serial.</summary>
    internal static AxisVerdict Judge(IReadOnlyDictionary<string, string> properties, string expectedSerial)
    {
        ArgumentNullException.ThrowIfNull(properties);
        var serial = SerialNumber.Normalize(properties.GetValueOrDefault("SerialNumber"));
        if (serial is null || string.IsNullOrWhiteSpace(properties.GetValueOrDefault("ProdNbr")))
        {
            return new AxisVerdict(AxisVerdictKind.NotAxis, NotAxisText);
        }

        return string.Equals(serial, SerialNumber.Normalize(expectedSerial), StringComparison.Ordinal)
            ? new AxisVerdict(AxisVerdictKind.Verified, null)
            : new AxisVerdict(AxisVerdictKind.NotAxis, $"The address now answers as another device ({serial}). No password was sent.");
    }

    /// <summary>Older AXIS OS: the serial in the login challenge's realm must be the discovered one.</summary>
    internal static AxisVerdict JudgeRealm(string realmSerial, string expectedSerial) =>
        string.Equals(SerialNumber.Normalize(realmSerial), SerialNumber.Normalize(expectedSerial), StringComparison.Ordinal)
            ? new AxisVerdict(AxisVerdictKind.Verified, null)
            : new AxisVerdict(AxisVerdictKind.NotAxis, $"The address now answers as another device ({SerialNumber.Normalize(realmSerial) ?? realmSerial}). No password was sent.");

    /// <summary>One login on one scheme: basicdeviceinfo with the credential, plus network parameters on devices with anonymous access.</summary>
    private async Task<Attempt> TryOneOnSchemeAsync(DiscoveredDevice device, string scheme, string userName, string password, CancellationToken ct)
    {
        try
        {
            // The device passed the Axis check on this scheme: Basic over plain HTTP is allowed (through a site only with the
            // server setting Devices.AllowBasicOverHttp).
            using var client = _connector.Connect(DeviceConnections.For(device, scheme, AttemptTimeout, new NetworkCredential(userName, password), allowBasicOverHttp: true,
                basicOverHttpSetting: _basicOverHttp?.Current ?? false));
            var info = await client.GetBasicDeviceInfoAsync(ct).ConfigureAwait(false);
            if (!string.Equals(info.SerialNumber, device.Serial, StringComparison.OrdinalIgnoreCase))
            {
                return new Attempt(AttemptKind.Unreachable, $"The address now answers as another device ({info.SerialNumber}).");
            }

            if (device.Status == DiscoveredDeviceStatus.AnonymousAccess)
            {
                await client.GetNetworkInfoAsync(ct).ConfigureAwait(false);
            }

            return new Attempt(AttemptKind.Ok, null);
        }
        catch (VapixAuthenticationException ex) when (ex.BasicOnlyOverHttp)
        {
            // Through a site with the setting off: the password was not sent, another credential would not help.
            return new Attempt(AttemptKind.BasicOnly, Oadm.Sdk.Devices.DeviceMessages.BasicOnlyOverHttp);
        }
        catch (VapixAuthenticationException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
        {
            // 403 with a login: no rights, or the brute force protection. Only the second refuses the anonymous check too,
            // and then it is no verdict on this password: the device refuses every login for now.
            return await CheckAxisAsync(device, scheme, ct).ConfigureAwait(false) is { Kind: AxisVerdictKind.Blocked } blocked
                ? new Attempt(AttemptKind.Blocked, blocked.Detail)
                : new Attempt(AttemptKind.Rejected, null);
        }
        catch (VapixAuthenticationException)
        {
            return new Attempt(AttemptKind.Rejected, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return DeviceStatusClassifier.FromException(ex) switch
            {
                SdkDeviceStatus.CredentialsRequired => new Attempt(AttemptKind.Rejected, null),
                SdkDeviceStatus.Unreachable => new Attempt(AttemptKind.Unreachable, "The device did not answer: " + ex.Message, Transport: true),
                // A site problem is never the device's answer: no attempt counted, no credential rejected.
                SdkDeviceStatus.SiteOffline => new Attempt(AttemptKind.Unreachable, Core.Sites.SiteErrors.Find(ex)?.Message ?? ex.Message, Transport: true),
                _ => new Attempt(AttemptKind.Unreachable, "The login failed: " + ex.Message),
            };
        }
    }

    private static void Apply(AuthSession session, string serial, int version, DeviceAuthResult result, DeviceCredentials? credentials)
    {
        AuthEntry? updated = null;
        lock (session.Gate)
        {
            var entry = session.Get(serial);
            if (entry is not null && entry.Version == version)
            {
                updated = entry with { Result = result, Credentials = credentials };
                session.Set(serial, updated);
            }
        }

        if (updated is not null)
        {
            session.Notify(serial);
        }
    }

    /// <summary>Remembers a rejected credential for the serial (and counts it as an automatic attempt).</summary>
    private static void RecordRejected(AuthSession session, string serial, int version, DeviceCredentials credentials, bool countAttempt)
    {
        lock (session.Gate)
        {
            var entry = session.Get(serial);
            if (entry is not null && entry.Version == version)
            {
                session.Set(serial, entry with { Attempts = entry.Attempts + (countAttempt ? 1 : 0), TriedKeys = entry.Tried.Add(KeyOf(credentials)) });
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Discovered device {Serial}: logged in as {UserName} ({CredentialId})")]
    private partial void LogAuthenticated(string serial, string userName, string credentialId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Discovered device {Serial}: none of {Tried} known credential(s) worked")]
    private partial void LogLoginFailed(string serial, int tried);

    [LoggerMessage(Level = LogLevel.Information, Message = "Trying new credentials on {Count} discovered device(s) whose login failed")]
    private partial void LogFollowUp(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Discovered device {Serial}: login with entered credentials: {State}")]
    private partial void LogRetry(string serial, DeviceAuthState state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Discovered device {Serial}: the credential could not be saved to the credential list: {Reason}")]
    private partial void LogSaveFailed(string serial, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Discovered device {Serial}: passphrase policy not read: {Reason}")]
    private partial void LogPolicyFailed(string serial, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Discovered device {Serial}: automatic login failed")]
    private partial void LogAuthError(Exception ex, string serial);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Discovered device {Serial} at {Address} did not pass the Axis check; no credential was sent")]
    private partial void LogNotAxis(string serial, string address);

    /// <summary>A discovered device whose address gave no Axis answer (no answer at all, or not like an Axis device).</summary>
    internal const string NoAxisAnswerText = "The device gave no Axis answer on HTTPS or HTTP.";

    private const string NotAxisText = "The device did not identify itself as an Axis device. No password was sent.";

    /// <summary>A session without the credential list (a user with a device group) and nothing typed yet.</summary>
    public const string NoTypedCredentialsText = "No password was entered yet. Log in once.";

    private enum AttemptKind
    {
        Ok,
        Rejected,
        Unreachable,

        /// <summary>The device offers only Basic login over plain HTTP and OADM may not send it there.</summary>
        BasicOnly,

        /// <summary>The device did not pass the anonymous Axis check: no credential was sent.</summary>
        NotAxis,

        /// <summary>The device's brute force protection refuses every request for now.</summary>
        Blocked,
    }

    /// <param name="Kind">Outcome.</param>
    /// <param name="Detail">User facing reason.</param>
    /// <param name="Transport">The device did not answer on that scheme (the next scheme may).</param>
    private sealed record Attempt(AttemptKind Kind, string? Detail, bool Transport = false);

    internal enum AxisVerdictKind
    {
        Verified,
        NotAxis,
        NoAnswer,

        /// <summary>The device's brute force protection refused the check: an Axis device, but not now.</summary>
        Blocked,
    }

    internal sealed record AxisVerdict(AxisVerdictKind Kind, string? Detail);

    /// <summary>Axis check results of one login run per scheme (checked lazily, at most once per scheme and run).</summary>
    private sealed class AxisCheck
    {
        private readonly Dictionary<string, AxisVerdict> _verdicts = new(StringComparer.Ordinal);

        public async Task<AxisVerdict> GetAsync(string scheme, Func<Task<AxisVerdict>> check)
        {
            if (!_verdicts.TryGetValue(scheme, out var verdict))
            {
                verdict = await check().ConfigureAwait(false);
                _verdicts[scheme] = verdict;
            }

            return verdict;
        }

        public void MarkUnreachable(string scheme, string? detail) => _verdicts[scheme] = new AxisVerdict(AxisVerdictKind.NoAnswer, detail);

        public string? NotAxisDetail() => _verdicts.Values.FirstOrDefault(v => v.Kind == AxisVerdictKind.NotAxis)?.Detail;
    }


    private sealed record Candidate(string Id, DeviceCredentials Credentials);

    /// <param name="Device">The device as last observed (for logins started later).</param>
    /// <param name="Attempts">Credentials the device rejected in automatic logins.</param>
    /// <param name="TriedKeys">Credentials (<see cref="KeyOf"/>) the device rejected, automatic or typed.</param>
    private sealed record AuthEntry(
        string Key,
        int Version,
        DeviceAuthResult Result,
        DeviceCredentials? Credentials,
        DiscoveredDevice? Device = null,
        int Attempts = 0,
        ImmutableHashSet<string>? TriedKeys = null)
    {
        public ImmutableHashSet<string> Tried => TriedKeys ?? [];
    }

    private sealed class AuthSession : IDisposable
    {
        private readonly Dictionary<string, AuthEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationTokenSource _ended = new();
        private int _endedOnce;

        public AuthSession()
        {
            Token = _ended.Token;
        }

        /// <summary>Cancelled when the session is forgotten or the server stops: its logins end.</summary>
        public CancellationToken Token { get; }

        /// <summary>Ends the session's running work (once).</summary>
        public void End()
        {
            if (Interlocked.Exchange(ref _endedOnce, 1) == 0)
            {
                _ended.Cancel();
                _ended.Dispose();
            }
        }

        public void Dispose() => End();
        private readonly List<Task> _running = [];
        private Task<IReadOnlyList<Candidate>>? _candidates;
        private readonly List<Candidate> _entered = [];
        private int _version;

        public Lock Gate { get; } = new();

        public DateTimeOffset LastUsed { get; set; }

        /// <summary>The only device that may get a password in this session (an export line's MAC address); null = any.</summary>
        public string? ExpectedSerial { get; set; }

        /// <summary>The credential list may be tried (a user with all devices, the server); false = only typed credentials.</summary>
        public bool UsesCredentialList { get; set; }

        /// <summary>The candidate ids ("list:&lt;id&gt;") the page chose, in order; null = the first entries of the list.</summary>
        public IReadOnlyList<string>? Chosen { get; set; }

        public event Action<string>? Changed;

        public AuthEntry? Get(string serial)
        {
            lock (Gate)
            {
                return _entries.GetValueOrDefault(serial);
            }
        }

        public void Set(string serial, AuthEntry entry) => _entries[serial] = entry;

        /// <summary>Snapshot of all entries; call under <see cref="Gate"/>.</summary>
        public List<KeyValuePair<string, AuthEntry>> Entries() => [.. _entries];

        /// <summary>Credentials typed on the add page that worked on a device (kept for follow-up logins).</summary>
        public void AddEntered(Candidate candidate)
        {
            lock (Gate)
            {
                if (!_entered.Exists(c => KeyOf(c.Credentials) == KeyOf(candidate.Credentials)))
                {
                    _entered.Add(candidate);
                }
            }
        }

        public Candidate[] Entered()
        {
            lock (Gate)
            {
                return [.. _entered];
            }
        }

        public int NextVersion() => ++_version;

        public bool IsCurrent(string serial, int version)
        {
            lock (Gate)
            {
                return _entries.TryGetValue(serial, out var entry) && entry.Version == version;
            }
        }

        public void Notify(string serial) => Changed?.Invoke(serial);

        public void Track(Task task)
        {
            lock (Gate)
            {
                _running.RemoveAll(t => t.IsCompleted);
                _running.Add(task);
            }
        }

        public Task[] Running()
        {
            lock (Gate)
            {
                _running.RemoveAll(t => t.IsCompleted);
                return [.. _running];
            }
        }

        /// <summary>Loaded once per session (and again after the credential list changed).</summary>
        public Task<IReadOnlyList<Candidate>> CandidatesAsync(Func<Task<IReadOnlyList<Candidate>>> load)
        {
            lock (Gate)
            {
                if (_candidates is null || _candidates.IsFaulted || _candidates.IsCanceled)
                {
                    _candidates = load();
                }

                return _candidates;
            }
        }

        public void ResetCandidates()
        {
            lock (Gate)
            {
                _candidates = null;
            }
        }
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
