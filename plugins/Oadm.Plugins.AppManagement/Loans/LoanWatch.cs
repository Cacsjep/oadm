using Microsoft.Extensions.Logging;

using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Tasks;

namespace Oadm.Plugins.AppManagement.Loans;

/// <summary>A loan the watch follows, kept in the plugin's settings (never a password).</summary>
public sealed record WatchedLoan
{
    public int LoanId { get; init; }

    public string Model { get; init; } = string.Empty;

    public string AxisOs { get; init; } = string.Empty;

    public AxisLoanStatus Status { get; init; }

    public DateTimeOffset Start { get; init; }

    public DateTimeOffset End { get; init; }

    /// <summary>The camera in OADM; null until it was added.</summary>
    public Guid? DeviceId { get; init; }

    /// <summary>The plugin added the camera: only then it removes it (a device added by hand is never touched).</summary>
    public bool Owned { get; init; }

    public DeveloperModeState DeveloperMode { get; init; }

    public Guid? DeveloperModeTask { get; init; }

    public string? DeveloperModeMessage { get; init; }
}

/// <summary>A user the watch reads the loans of.</summary>
public sealed record WatchedUser
{
    public string UserName { get; init; } = string.Empty;

    /// <summary>The sign-in expired (or the account is gone): no more reads; removal by end time still happens.</summary>
    public bool Stopped { get; init; }

    public DateTimeOffset? LastRead { get; init; }

    public IReadOnlyList<WatchedLoan> Loans { get; init; } = [];
}

/// <summary>The stored state of the watch.</summary>
public sealed record WatchState
{
    public IReadOnlyList<WatchedUser> Users { get; init; } = [];
}

/// <summary>
/// The loan watch (docs/spec/development-center.md "Loan cameras in OADM"): for each user with a loan that is not ended it
/// reads the user's loans from Axis only when needed (<see cref="IsDue"/>), as that user (<see cref="IUserCalls"/>, their MyAxis
/// sign-in). A ready loan's camera is added (<see cref="IAxisLoans.AddToOadmAsync"/>, tag Virtual Loan) and on AXIS OS 13+,
/// once Ok, gets the Developer Mode task as that user; an ended, returned or vanished loan's camera is removed, but only when
/// this plugin added it (<see cref="IDeviceAutoAdd.RemoveAsync"/>). An expired sign-in stops the reads for that user; the
/// removal by end time still happens. Every time comes from the <see cref="TimeProvider"/>; <see cref="TickAsync"/> is one look.
/// </summary>
public sealed partial class LoanWatch : IAsyncDisposable
{
    private readonly ICorePluginContext _ctx;
    private readonly TimeProvider _time;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _idleInterval;
    private readonly TimeSpan _tick;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private Dictionary<string, WatchedUser> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<AxisLoan>> _pending = new(StringComparer.OrdinalIgnoreCase); // lists pages read, not applied yet
    private readonly HashSet<(string User, int LoanId)> _developerModeOff = []; // new loans whose user turned the switch off
    private readonly Dictionary<string, (DateTimeOffset At, IReadOnlyList<AxisLoan> Loans)> _lists = new(StringComparer.OrdinalIgnoreCase); // the last Axis list per user
    private Task? _loop;

    public LoanWatch(ICorePluginContext ctx, TimeProvider? time = null, TimeSpan? interval = null, TimeSpan? tick = null, TimeSpan? idleInterval = null)
    {
        _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
        _time = time ?? TimeProvider.System;
        _interval = interval ?? LoanInfo.WatchInterval;
        _idleInterval = idleInterval ?? LoanInfo.WatchIdleInterval;
        _tick = tick ?? LoanInfo.WatchTick;
        _logger = ctx.Logger;
    }

    /// <summary>The loans of a user changed (the plugin tells that user's pages).</summary>
    public event Action<string>? Changed;

    /// <summary>The users the watch follows now (tests).</summary>
    public IReadOnlyList<WatchedUser> Users
    {
        get
        {
            lock (_users)
            {
                return [.. _users.Values];
            }
        }
    }

    /// <summary>What the watch knows of one loan of a user; null when it does not follow it.</summary>
    public WatchedLoan? Find(string userName, int loanId)
    {
        lock (_users)
        {
            return _users.TryGetValue(userName, out var user) ? user.Loans.FirstOrDefault(l => l.LoanId == loanId) : null;
        }
    }

    /// <summary>Reads the stored state (the loan cameras added before a restart).</summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        var json = await _ctx.Settings.GetAsync(LoanInfo.WatchSettingsKey, ct).ConfigureAwait(false);
        WatchState state;
        try
        {
            state = string.IsNullOrWhiteSpace(json) ? new WatchState() : AppManagementJson.Deserialize<WatchState>(json);
        }
        catch (ArgumentException ex)
        {
            LogBrokenState(ex);
            state = new WatchState();
        }

        lock (_users)
        {
            _users = state.Users.Where(u => !string.IsNullOrWhiteSpace(u.UserName))
                .GroupBy(u => u.UserName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Starts the look every <see cref="LoanInfo.WatchTick"/>.</summary>
    public void Start()
    {
        using (ExecutionContext.SuppressFlow())
        {
            _loop = Task.Run(() => LoopAsync(_stop.Token));
        }
    }

    /// <summary>
    /// A user's page or tool read the user's loans from Axis (Refresh, a new loan): the list is kept for the page and handed to
    /// the watch, which follows the user from now on while a loan is not ended. The watch's own loop applies it at its next
    /// look (adds a ready camera, starts Developer Mode): never inside the page's call, where a user limited to a device group
    /// may not touch devices.
    /// </summary>
    public Task RememberAsync(ICallContext caller, IReadOnlyList<AxisLoan> loans, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(loans);
        var now = _time.GetUtcNow();
        Keep(caller.UserName, loans, now);
        var open = loans.Any(l => !LoanTexts.IsEnded(l.Status, l.End, now));
        lock (_users)
        {
            if (!open && !_users.ContainsKey(caller.UserName))
            {
                return Task.CompletedTask;
            }

            // A fresh list: it counts as the watch's read; a new sign-in starts a stopped watch again.
            _users[caller.UserName] = _users.TryGetValue(caller.UserName, out var found)
                ? found with { Stopped = false, LastRead = now }
                : new WatchedUser { UserName = caller.UserName, LastRead = now };
            _pending[caller.UserName] = loans;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// The Loan dialog's Developer Mode switch was off (decision 2026-12-13): these new loans get Off and never the task.
    /// Call before the list with them reaches the watch (<see cref="RememberAsync"/>).
    /// </summary>
    public void WithoutDeveloperMode(string userName, IEnumerable<int> loanIds)
    {
        ArgumentNullException.ThrowIfNull(loanIds);
        lock (_users)
        {
            foreach (var id in loanIds)
            {
                _developerModeOff.Add((userName.ToUpperInvariant(), id));
            }
        }
    }

    private DeveloperModeState TakeOff(string userName, int loanId)
    {
        lock (_users)
        {
            return _developerModeOff.Remove((userName.ToUpperInvariant(), loanId)) ? DeveloperModeState.Off : DeveloperModeState.None;
        }
    }

    /// <summary>The last list of a user's loans read from Axis (by the watch or a page), with its time; null when none.</summary>
    public (DateTimeOffset At, IReadOnlyList<AxisLoan> Loans)? KeptList(string userName)
    {
        lock (_users)
        {
            return _lists.TryGetValue(userName, out var kept) ? kept : null;
        }
    }

    private void Keep(string userName, IReadOnlyList<AxisLoan> loans, DateTimeOffset at)
    {
        lock (_users)
        {
            _lists[userName] = (at, loans);
        }
    }

    /// <summary>A loan the user returned: its camera leaves OADM now (only when this plugin added it).</summary>
    public async Task ReturnedAsync(string userName, int loanId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            WatchedUser? user;
            lock (_users)
            {
                user = _users.GetValueOrDefault(userName);

                // Returned: gone from the page's list and from a list still waiting for the next look (else it comes back).
                if (_lists.TryGetValue(userName, out var list))
                {
                    _lists[userName] = (list.At, [.. list.Loans.Where(l => l.Id != loanId)]);
                }

                if (_pending.TryGetValue(userName, out var pending))
                {
                    _pending[userName] = [.. pending.Where(l => l.Id != loanId)];
                }
            }

            if (user?.Loans.FirstOrDefault(l => l.LoanId == loanId) is { } loan)
            {
                var kept = await EndAsync(userName, loan, ct).ConfigureAwait(false);
                user = user with { Loans = [.. user.Loans.Where(l => l.LoanId != loanId), .. kept is null ? [] : new[] { kept }] };
                await StoreAsync(user, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(userName);
    }

    /// <summary>
    /// One look at every user: applies a list a page read, reads Axis for the users due, ends loans whose time is over, follows
    /// Developer Mode. The lock is held per user, so a page call waits for at most one user's look.
    /// </summary>
    public async Task TickAsync(CancellationToken ct)
    {
        List<string> names;
        lock (_users)
        {
            names = [.. _users.Keys];
        }

        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            var changed = false;
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                WatchedUser? user;
                IReadOnlyList<AxisLoan>? pending;
                lock (_users)
                {
                    user = _users.GetValueOrDefault(name);
                    pending = _pending.Remove(name, out var list) ? list : null;
                }

                if (user is null)
                {
                    continue;
                }

                WatchedUser next;
                try
                {
                    next = await LookAsync(user, pending, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogLookFailed(ex, name);
                    continue;
                }

                if (!Same(next, user))
                {
                    await StoreAsync(next, ct).ConfigureAwait(false);
                    changed = Differs(next, user);
                }
            }
            finally
            {
                _gate.Release();
            }

            // Only a real change: a page reads the list after each one.
            if (changed)
            {
                Changed?.Invoke(name);
            }
        }
    }

    /// <summary>Nothing to store: the same loans, read time and stop.</summary>
    private static bool Same(WatchedUser a, WatchedUser b) =>
        a.LastRead == b.LastRead && !Differs(a, b);

    /// <summary>A change a page shows: the loans or the stop (a new read time alone is none).</summary>
    private static bool Differs(WatchedUser a, WatchedUser b) =>
        a.Stopped != b.Stopped || !a.Loans.SequenceEqual(b.Loans);

    /// <summary>
    /// How often Axis is asked for a user's loans (decision 2026-12-12, never more): every <see cref="LoanInfo.WatchInterval"/>
    /// while a loan waits (scheduled, upgrading AXIS OS, ready but its camera not added yet), else every
    /// <see cref="LoanInfo.WatchIdleInterval"/>, and when a scheduled loan's start passed. Ends need no call: the clock ends them.
    /// </summary>
    private bool IsDue(WatchedUser user, DateTimeOffset now)
    {
        if (user.Stopped)
        {
            return false;
        }

        if (user.LastRead is not { } last)
        {
            return true;
        }

        var open = user.Loans.Where(l => l.End > now).ToList();
        if (open.Count == 0)
        {
            return false;
        }

        var waiting = open.Any(l => l.Status is AxisLoanStatus.Scheduled or AxisLoanStatus.UpgradingOs
            || (l.Status == AxisLoanStatus.Active && l.DeviceId is null));
        return now - last >= (waiting ? _interval : _idleInterval) || open.Any(l => l.Start > last && l.Start <= now);
    }

    private async Task<WatchedUser> LookAsync(WatchedUser user, IReadOnlyList<AxisLoan>? pending, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var due = pending is null && IsDue(user, now);
        ICallContext? call = null;
        if (pending is not null || due || user.Loans.Any(NeedsLocalWork))
        {
            call = _ctx.UserCalls is { } calls ? await calls.ForUserAsync(user.UserName, ct).ConfigureAwait(false) : null;
        }

        if (pending is not null)
        {
            return call is null
                ? await EndByTimeAsync(user, now, ct).ConfigureAwait(false)
                : await ApplyListAsync(call, user with { Stopped = false, LastRead = now }, pending, now, ct).ConfigureAwait(false); // a fresh read with a valid sign-in
        }

        if (due)
        {
            if (call?.AxisLoans is not { } loans)
            {
                LogStopped(user.UserName, "the account is gone or this server has no loans");
                return await EndByTimeAsync(user with { Stopped = true, LastRead = now }, now, ct).ConfigureAwait(false);
            }

            IReadOnlyList<AxisLoan> list;
            try
            {
                list = await loans.LoansAsync(ct).ConfigureAwait(false);
            }
            catch (AxisServiceException ex) when (ex.SignInExpired || !loans.HasSession)
            {
                LogStopped(user.UserName, ex.Message);
                return await EndByTimeAsync(user with { Stopped = true, LastRead = now }, now, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AxisServiceException or HttpRequestException)
            {
                // Axis or the network failed: tried again after the interval; loans whose time is over still end.
                LogReadFailed(user.UserName, ex.Message);
                return await EndByTimeAsync(user with { LastRead = now }, now, ct).ConfigureAwait(false);
            }

            Keep(user.UserName, list, now);
            return await ApplyListAsync(call, user with { LastRead = now }, list, now, ct).ConfigureAwait(false);
        }

        var ended = await EndByTimeAsync(user, now, ct).ConfigureAwait(false);
        if (call is null)
        {
            return ended;
        }

        // Without asking Axis: Developer Mode of a ready camera once it is Ok, and the tasks that ran.
        var next = new List<WatchedLoan>(ended.Loans.Count);
        foreach (var loan in ended.Loans)
        {
            next.Add(NeedsLocalWork(loan) ? await ReadyAsync(call, user.UserName, loan, ct).ConfigureAwait(false) : loan);
        }

        return await FollowTasksAsync(call, ended with { Loans = next }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A ready camera the plugin added whose Developer Mode waits for the camera or its task; also "Not available" on
    /// AXIS OS 13 (the camera's API list said so, looked at again: older builds decided before the list was read).
    /// </summary>
    private static bool NeedsLocalWork(WatchedLoan loan) =>
        loan.Owned && loan.DeviceId is not null && loan.Status == AxisLoanStatus.Active
        && (loan.DeveloperMode is DeveloperModeState.None or DeveloperModeState.TurningOn
            || (loan.DeveloperMode == DeveloperModeState.NotAvailable && DeveloperMode.IsAvailableOn(loan.AxisOs)));

    /// <summary>A fresh list of the user's loans: new and changed loans, ready cameras added, ended ones removed.</summary>
    private async Task<WatchedUser> ApplyListAsync(ICallContext call, WatchedUser user, IReadOnlyList<AxisLoan> list, DateTimeOffset now, CancellationToken ct)
    {
        var known = user.Loans.ToDictionary(l => l.LoanId);
        var listed = list.Select(l => l.Id).ToHashSet();
        var next = new List<WatchedLoan>();

        // Gone from the list: returned elsewhere or deleted by Axis.
        foreach (var gone in user.Loans.Where(l => !listed.Contains(l.LoanId)))
        {
            if (await EndAsync(user.UserName, gone, ct).ConfigureAwait(false) is { } kept)
            {
                next.Add(kept);
            }
        }

        foreach (var loan in list)
        {
            var watched = (known.GetValueOrDefault(loan.Id) ?? new WatchedLoan { LoanId = loan.Id, DeveloperMode = TakeOff(user.UserName, loan.Id) }) with
            {
                Model = LoanTexts.Model(loan.Model),
                AxisOs = loan.AxisOs,
                Status = loan.Status,
                Start = loan.Start,
                End = loan.End,
            };
            if (LoanTexts.IsEnded(loan.Status, loan.End, now))
            {
                if (known.ContainsKey(loan.Id) && await EndAsync(user.UserName, watched, ct).ConfigureAwait(false) is { } kept)
                {
                    next.Add(kept);
                }

                continue;
            }

            if (loan.Status == AxisLoanStatus.Active)
            {
                watched = await ReadyAsync(call, user.UserName, watched, ct).ConfigureAwait(false);
            }

            next.Add(watched);
        }

        var result = user with { Loans = next };
        return await FollowTasksAsync(call, result, ct).ConfigureAwait(false);
    }

    /// <summary>Loans whose end time passed end without a read (also for a user whose sign-in expired).</summary>
    private async Task<WatchedUser> EndByTimeAsync(WatchedUser user, DateTimeOffset now, CancellationToken ct)
    {
        if (!user.Loans.Any(l => l.End <= now))
        {
            return user;
        }

        var next = new List<WatchedLoan>();
        foreach (var loan in user.Loans)
        {
            if (loan.End > now)
            {
                next.Add(loan);
            }
            else if (await EndAsync(user.UserName, loan, ct).ConfigureAwait(false) is { } kept)
            {
                next.Add(kept);
            }
        }

        return user with { Loans = next };
    }

    /// <summary>Removes the camera of an ended loan when this plugin added it; the loan to keep when the removal failed (tried again).</summary>
    private async Task<WatchedLoan?> EndAsync(string userName, WatchedLoan loan, CancellationToken ct)
    {
        if (!loan.Owned || loan.DeviceId is not { } deviceId)
        {
            return null;
        }

        if (_ctx.AutoAdd is not { } autoAdd)
        {
            return loan with { Status = AxisLoanStatus.Expired };
        }

        try
        {
            await autoAdd.RemoveAsync(deviceId, LoanInfo.Source, ct).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            return null; // an older host: nothing to remove with
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRemoveFailed(ex, loan.LoanId);
            return loan with { Status = AxisLoanStatus.Expired, End = loan.End < _time.GetUtcNow() ? loan.End : _time.GetUtcNow() };
        }

        if (_ctx.Audit is { } audit)
        {
            await audit.WriteAsync(LoanTexts.Removed(loan.Model, userName), ct).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>A ready loan: its camera added once; on AXIS OS 13+, once the camera is Ok, the Developer Mode task as the user.</summary>
    private async Task<WatchedLoan> ReadyAsync(ICallContext call, string userName, WatchedLoan loan, CancellationToken ct)
    {
        if (loan.DeviceId is null && call.AxisLoans is { } loans)
        {
            DeviceAutoAddOutcome outcome;
            try
            {
                outcome = await loans.AddToOadmAsync(loan.LoanId, [LoanInfo.Tag], LoanInfo.Source, ct).ConfigureAwait(false);
            }
            catch (AxisServiceException ex) when (!ex.SignInExpired)
            {
                // One loan Axis no longer knows (returned meanwhile) never stops the look at the user's other loans.
                LogNotAdded(loan.LoanId, ex.Message);
                return loan;
            }
            if (outcome.IsAdded && outcome.DeviceId is { } added)
            {
                loan = loan with { DeviceId = added, Owned = true };
                if (_ctx.Audit is { } audit)
                {
                    await audit.WriteAsync(LoanTexts.Added(loan.Model, userName), ct).ConfigureAwait(false);
                }
            }
            else if (outcome.Result == DeviceAutoAddResult.AlreadyManaged && outcome.DeviceId is { } managed)
            {
                loan = loan with { DeviceId = managed, Owned = false }; // added by hand: never removed by the watch
            }
            else
            {
                LogNotAdded(loan.LoanId, outcome.Message); // tried again at the next read
                return loan;
            }
        }

        if (loan.DeveloperMode == DeveloperModeState.Off)
        {
            return loan; // the user loaned it without Developer Mode
        }

        if (!DeveloperMode.IsAvailableOn(loan.AxisOs))
        {
            return loan with { DeveloperMode = DeveloperModeState.NotAvailable };
        }

        if (!loan.Owned || loan.DeviceId is not { } deviceId || loan.DeveloperModeTask is not null
            || loan.DeveloperMode is DeveloperModeState.On or DeveloperModeState.Failed)
        {
            return loan;
        }

        var device = await _ctx.System.Devices.FindAsync(deviceId, ct).ConfigureAwait(false);
        if (device is null)
        {
            // Removed by hand: never added again, nothing to turn on.
            return loan with { DeveloperMode = DeveloperModeState.Failed, DeveloperModeMessage = LoanTexts.CameraRemoved };
        }

        if (device.Status != DeviceStatus.Ok || device.Apis.Count == 0)
        {
            // Waits for the camera's first full refresh: the add marks it Ok before its API list is read.
            return loan with { DeveloperMode = DeveloperModeState.TurningOn };
        }

        if (!DeveloperModeTaskPlugin.Fits(device))
        {
            return loan with { DeveloperMode = DeveloperModeState.NotAvailable };
        }

        if (!call.Has(PermissionKeys.Task(DeveloperMode.TaskPluginId, DeveloperMode.RunPermission)))
        {
            return loan with { DeveloperMode = DeveloperModeState.Failed, DeveloperModeMessage = AppManagementInfo.NotAllowed(DeveloperMode.TaskName) };
        }

        try
        {
            var ids = await call.Tasks.RunAsync(DeveloperMode.TaskPluginId, [deviceId], "{}", call.UserName, ct).ConfigureAwait(false);
            return loan with { DeveloperMode = DeveloperModeState.TurningOn, DeveloperModeTask = ids.Count > 0 ? ids[0] : null };
        }
        catch (Exception ex) when (ex is DevicesNotAvailableException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            return loan with { DeveloperMode = DeveloperModeState.Failed, DeveloperModeMessage = ex.Message };
        }
    }

    /// <summary>The Developer Mode tasks that ran: On, or Failed with the task's message.</summary>
    private static async Task<WatchedUser> FollowTasksAsync(ICallContext call, WatchedUser user, CancellationToken ct)
    {
        if (!user.Loans.Any(l => l.DeveloperModeTask is not null && l.DeveloperMode == DeveloperModeState.TurningOn))
        {
            return user;
        }

        var next = new List<WatchedLoan>(user.Loans.Count);
        foreach (var loan in user.Loans)
        {
            if (loan.DeveloperModeTask is { } task && loan.DeveloperMode == DeveloperModeState.TurningOn
                && await call.Tasks.GetOutcomeAsync(task, ct).ConfigureAwait(false) is { } outcome)
            {
                next.Add(outcome.State is TaskEndState.Done or TaskEndState.DoneWithWarnings
                    ? loan with { DeveloperMode = DeveloperModeState.On, DeveloperModeMessage = null }
                    : loan with { DeveloperMode = DeveloperModeState.Failed, DeveloperModeMessage = outcome.Message ?? AppManagementInfo.TaskFailed });
            }
            else
            {
                next.Add(loan);
            }
        }

        return user with { Loans = next };
    }

    /// <summary>Keeps a user (or drops one without loans) and writes the state.</summary>
    private async Task StoreAsync(WatchedUser user, CancellationToken ct)
    {
        WatchState state;
        lock (_users)
        {
            if (user.Loans.Count == 0)
            {
                _users.Remove(user.UserName);
            }
            else
            {
                _users[user.UserName] = user;
            }

            state = new WatchState { Users = [.. _users.Values] };
        }

        await _ctx.Settings.SetAsync(LoanInfo.WatchSettingsKey, state.Users.Count == 0 ? null : AppManagementJson.Serialize(state), ct).ConfigureAwait(false);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_tick, _time);
        try
        {
            do
            {
                try
                {
                    await TickAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
#pragma warning disable CA1031 // A failed look is logged; the next one tries again.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    LogTickFailed(ex);
                }
            }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // stopping
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_stop.IsCancellationRequested)
        {
            await _stop.CancelAsync().ConfigureAwait(false);
        }

        if (_loop is { } loop)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // stopped
            }
        }

        _stop.Dispose();
        _gate.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored loan watch could not be read; it starts empty.")]
    private partial void LogBrokenState(Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The loans of {User} could not be looked at.")]
    private partial void LogLookFailed(Exception ex, string user);

    [LoggerMessage(Level = LogLevel.Information, Message = "The loan watch stopped reading the loans of {User}: {Reason}")]
    private partial void LogStopped(string user, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The loans of {User} could not be read: {Reason}")]
    private partial void LogReadFailed(string user, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The camera of loan {LoanId} could not be removed; tried again later.")]
    private partial void LogRemoveFailed(Exception ex, int loanId);

    [LoggerMessage(Level = LogLevel.Information, Message = "The camera of loan {LoanId} was not added yet: {Reason}")]
    private partial void LogNotAdded(int loanId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A look of the loan watch failed.")]
    private partial void LogTickFailed(Exception ex);
}
