using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Oadm.Sdk.Client;
using Oadm.Sdk.Client.Collections;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.AppManagement.Client;

/// <summary>One loan of My loans.</summary>
public sealed class MyLoanRow
{
    public MyLoanRow(LoanRow loan, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(loan);
        Loan = loan;
        Model = LoanTexts.Model(loan.Model);
        Status = LoanTexts.StatusText(loan.Status, loan.End, now);
        IsEnded = LoanTexts.IsEnded(loan.Status, loan.End, now);
        IsReady = Status == LoanTexts.Ready;
        StartText = loan.Start.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        EndText = loan.End.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        TimeLeft = IsEnded ? string.Empty : LoanTexts.TimeLeft(loan.End, now);
        DeveloperMode = LoanTexts.DeveloperModeText(loan.DeveloperMode, loan.DeveloperModeMessage);
        IsDeveloperModeFailed = loan.DeveloperMode == DeveloperModeState.Failed;
        IsDeveloperModeOn = loan.DeveloperMode == DeveloperModeState.On;
        IsDeveloperModeTurningOn = loan.DeveloperMode == DeveloperModeState.TurningOn;
    }

    public LoanRow Loan { get; }

    public DeviceKind Kind => DeviceKinds.Of(Loan.Type, Loan.Model);

    public int Id => Loan.Id;

    public string Model { get; }

    public string AxisOs => Loan.AxisOs;

    /// <summary>Scheduled, Upgrading AXIS OS, Ready or Ended.</summary>
    public string Status { get; }

    public bool IsReady { get; }

    public bool IsEnded { get; }

    public bool IsWaiting => !IsReady && !IsEnded;

    public string StartText { get; }

    public string EndText { get; }

    /// <summary>"1 h 20 min left"; empty once ended.</summary>
    public string TimeLeft { get; }

    public bool HasTimeLeft => TimeLeft.Length > 0;

    /// <summary>"195.60.68.14:41060".</summary>
    public string Address => Loan.Address;

    public string UserName => Loan.UserName;

    /// <summary>On, Turning on, Failed: reason, Not available.</summary>
    public string DeveloperMode { get; }

    public bool IsDeveloperModeFailed { get; }

    public bool IsDeveloperModeOn { get; }

    public bool IsDeveloperModeTurningOn { get; }

    /// <summary>The loan camera is in OADM: Open in OADM.</summary>
    public bool IsInOadm => Loan.DeviceId is not null && !IsEnded;

    public bool CanReturn => !IsEnded;
}

/// <summary>
/// The My loans tab (docs/spec/development-center.md "My loans tab"): the user's own loans, read when the tab is first shown,
/// on Refresh and when the server's loan watch reports a change (plugin event "loans", only to this user). Open in OADM shows
/// the loan camera in the device grid, Copy password puts the loan's password on the clipboard (the server audits it), Return
/// asks first and ends the loan (the camera leaves OADM). Without a sign-in the tab says so and keeps what the watch knows.
/// </summary>
public sealed partial class MyLoansViewModel : ObservableObject, IDisposable
{
    public const string NoLoans = "No loans. Loan devices on the Virtual Loan tab.";
    public const string Reading = "Reading your loans.";
    public const string ReturnTitle = "Return loan";
    public const string ReturnText = "Return";
    public const string PasswordCopied = "Password copied.";

    private readonly ICorePluginClientContext _ctx;
    private readonly TimeProvider _time;
    private CancellationTokenSource? _active;
    private CancellationTokenSource? _polling; // while the tab is shown
    private bool _read;
    private bool _stale; // the watch reported a change while the tab was hidden
    private bool _again; // the watch reported a change during a read: read once more after it

    public MyLoansViewModel(ICorePluginClientContext ctx, TimeProvider? time = null)
    {
        _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
        _time = time ?? TimeProvider.System;
    }

    public RangeObservableCollection<MyLoanRow> Loans { get; } = [];

    /// <summary>The clipboard (the view).</summary>
    public ILoanDialogs? Dialogs { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyPropertyChangedFor(nameof(EmptyText), nameof(ShowEmpty))]
    public partial bool IsLoading { get; private set; }

    partial void OnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowOverlay));
        OnPropertyChanged(nameof(IsRefreshing));
        OnPropertyChanged(nameof(ShowRing));
    }

    /// <summary>A row action waits for Axis (Copy password, Return): the ring shows, other row actions wait.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRing))]
    public partial bool IsActing { get; private set; }

    /// <summary>The ring next to Refresh: a background read or a row action.</summary>
    public bool ShowRing => IsRefreshing || IsActing;

    /// <summary>The first read covers the tab; later reads run in the background with a ring next to Refresh.</summary>
    public bool ShowOverlay => IsLoading && !_read;

    /// <summary>A read after the first one (in the background).</summary>
    public bool IsRefreshing => IsLoading && _read;

    /// <summary>Not signed in, the sign-in expired, a call failed; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    /// <summary>Password copied (the notice next to the list); null otherwise.</summary>
    [ObservableProperty]
    public partial string? Notice { get; private set; }

    public string? EmptyText => Loans.Count > 0 ? null : !_read ? Reading : HasMessage ? null : NoLoans;

    public bool ShowEmpty => Loans.Count == 0 && EmptyText is not null;

    /// <summary>The last read (tests wait for it).</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>The last row action (tests wait for it).</summary>
    public Task Acting { get; private set; } = Task.CompletedTask;

    /// <summary>How often the shown tab reads the list in the background.</summary>
    public static TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The tab is shown: it reads (the first time, or after a change while hidden), then every <see cref="PollInterval"/>.</summary>
    public void Shown()
    {
        if ((!_read || _stale) && !IsLoading)
        {
            Loading = LoadAsync();
        }

        if (_polling is null)
        {
            _polling = new CancellationTokenSource();
            _ = PollAsync(_polling.Token);
        }
    }

    /// <summary>The tab is hidden: no more reads until it is shown again.</summary>
    public void Hidden()
    {
        if (_polling is { } polling)
        {
            _polling = null;
            polling.Cancel();
            polling.Dispose();
        }
    }

    /// <summary>
    /// Another tab needs the loan cameras (Applications): one read in the background, only after the watch reported a change
    /// while this tab was hidden.
    /// </summary>
    public void ReadIfChanged()
    {
        if (_read && _stale && !IsLoading)
        {
            Loading = LoadAsync();
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(PollInterval, _time, ct).ConfigureAwait(true);
                if (!IsLoading)
                {
                    Loading = LoadAsync();
                    await Loading.ConfigureAwait(true);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>The page is shown: the watch's changes read the list again.</summary>
    public void Activate()
    {
        if (_active is not null)
        {
            return;
        }

        _active = new CancellationTokenSource();
        _ = _ctx.RunAsync(null, HandleEvent, EventWatch, _active.Token);
    }

    public void Deactivate()
    {
        if (_active is { } active)
        {
            _active = null;
            active.Cancel();
            active.Dispose();
        }
    }

    public void Dispose()
    {
        Hidden();
        Deactivate();
    }

    /// <summary>The waits of the event watch; tests pass a fake clock.</summary>
    public PluginEventWatchOptions EventWatch { get; init; } = new();

    /// <summary>A pushed event: the loan watch changed a loan of this user (tests call it directly).</summary>
    public void HandleEvent(PluginEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Topic != AppManagementMethods.LoansTopic)
        {
            return;
        }

        if (_polling is null)
        {
            if (!_read)
            {
                return; // never read: the tab reads when it is shown
            }

            _stale = true; // hidden: read when shown
            ChangedWhileHidden?.Invoke(this, EventArgs.Empty);
        }
        else if (IsLoading)
        {
            _again = true; // the running read may have missed it
        }
        else
        {
            Loading = LoadAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => Loading = LoadAsync(refresh: true);

    private bool CanRefresh => !IsLoading;

    /// <summary>Takes the server's answer (tests call it directly).</summary>
    public void Apply(LoansReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        _read = true;
        Message = reply.Message;
        var now = _time.GetUtcNow();
        Loans.ReplaceAll(reply.Loans.Select(l => new MyLoanRow(l, now)).OrderBy(r => r.IsEnded).ThenBy(r => r.Loan.End));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(ShowEmpty));
        if (reply.Message is null)
        {
            LoanDevicesChanged?.Invoke(this, [.. Loans.Where(r => r.IsInOadm).Select(r => r.Loan.DeviceId!.Value)]);
        }
    }

    /// <summary>The watch reported a change while the tab was hidden (the Applications tab may want the loan cameras).</summary>
    public event EventHandler? ChangedWhileHidden;

    /// <summary>After each list without an error: the loan cameras in OADM now (the Applications tab takes them into its choice).</summary>
    public event EventHandler<IReadOnlyCollection<Guid>>? LoanDevicesChanged;

    [RelayCommand]
    private Task OpenInOadmAsync(MyLoanRow? row)
    {
        if (row?.Loan.DeviceId is not { } id)
        {
            return Task.CompletedTask;
        }

        return Acting = _ctx.ShowDevicesAsync([id]);
    }

    /// <summary>Web View is on: a loan camera in OADM can open its web interface there (over HTTPS, its address in OADM).</summary>
    public bool CanOpenWebInterface => _ctx.IsPluginOn(AppSettingsViewModel.WebViewId) == true;

    /// <summary>The loan camera's web interface in its Web View tab.</summary>
    [RelayCommand]
    private void OpenWebInterface(MyLoanRow? row)
    {
        if (row?.Loan.DeviceId is not { } id || !row.IsInOadm)
        {
            return;
        }

        if (!_ctx.OpenDevicePage(id, "/"))
        {
            Message = AppSettingsViewModel.AppPageNotOpened;
        }
    }

    [RelayCommand]
    private Task CopyPasswordAsync(MyLoanRow? row) => row is null || IsActing ? Task.CompletedTask : Acting = CopyCoreAsync(row);

    [RelayCommand]
    private Task ReturnAsync(MyLoanRow? row) => row is null || !row.CanReturn || IsActing ? Task.CompletedTask : Acting = ReturnCoreAsync(row);

    private async Task CopyCoreAsync(MyLoanRow row)
    {
        Notice = null;
        string? password = null;
        IsActing = true;
        string? error;
        try
        {
            error = await GuardedRun.RunAsync(async () =>
            {
                var json = await _ctx.InvokeAsync(AppManagementMethods.LoanPassword, AppManagementJson.Serialize(new LoanIdRequest { LoanId = row.Id }), CancellationToken.None).ConfigureAwait(true);
                password = AppManagementJson.Deserialize<LoanPasswordReply>(json).Password;
            }).ConfigureAwait(true);
        }
        finally
        {
            IsActing = false;
        }

        if (error is not null)
        {
            Message = error;
            return;
        }

        if (!string.IsNullOrEmpty(password) && Dialogs is { } dialogs)
        {
            await dialogs.CopyAsync(password).ConfigureAwait(true);
            Notice = PasswordCopied;
        }
    }

    private async Task ReturnCoreAsync(MyLoanRow row)
    {
        if (!await _ctx.ConfirmAsync(ReturnTitle, LoanTexts.ReturnQuestion(row.Model), ReturnText).ConfigureAwait(true))
        {
            return;
        }

        IsActing = true;
        string? error;
        try
        {
            error = await GuardedRun.RunAsync(async () =>
            {
                await _ctx.InvokeAsync(AppManagementMethods.LoanReturn, AppManagementJson.Serialize(new LoanIdRequest { LoanId = row.Id }), CancellationToken.None).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }
        finally
        {
            IsActing = false;
        }

        Message = error;
        if (IsLoading)
        {
            _again = true; // read once more after the running read
            await Loading.ConfigureAwait(true);
        }
        else
        {
            await (Loading = LoadAsync()).ConfigureAwait(true);
        }
    }

    /// <summary>Reads the list: the server's copy (no call to Axis), or with <paramref name="refresh"/> Axis's (at most once a minute).</summary>
    private async Task LoadAsync(bool refresh = false)
    {
        IsLoading = true;
        _stale = false;
        try
        {
            var error = await GuardedRun.RunAsync(async () =>
            {
                var json = await _ctx.InvokeAsync(AppManagementMethods.Loans, AppManagementJson.Serialize(new LoansRequest { Refresh = refresh }), CancellationToken.None).ConfigureAwait(true);
                Apply(AppManagementJson.Deserialize<LoansReply>(json));
            }).ConfigureAwait(true);
            if (error is not null)
            {
                _read = true;
                Message = error;
            }
        }
        finally
        {
            IsLoading = false;
        }

        if (_again)
        {
            _again = false;
            if (_polling is not null)
            {
                Loading = LoadAsync();
            }
        }
    }
}
