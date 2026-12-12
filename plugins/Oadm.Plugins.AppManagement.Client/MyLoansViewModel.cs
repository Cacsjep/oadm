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

    public DeviceCategory Category => LoanCategory.Of(Loan.Type);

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
    private bool _read;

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

    /// <summary>Not signed in, the sign-in expired, a call failed; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    /// <summary>Password copied (the notice next to the list); null otherwise.</summary>
    [ObservableProperty]
    public partial string? Notice { get; private set; }

    public string? EmptyText => Loans.Count > 0 ? null : IsLoading || !_read ? Reading : HasMessage ? null : NoLoans;

    public bool ShowEmpty => Loans.Count == 0 && EmptyText is not null;

    /// <summary>The last read (tests wait for it).</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>The last row action (tests wait for it).</summary>
    public Task Acting { get; private set; } = Task.CompletedTask;

    /// <summary>The tab is shown: the first time it reads.</summary>
    public void Shown()
    {
        if (!_read && !IsLoading)
        {
            Loading = LoadAsync();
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

    public void Dispose() => Deactivate();

    /// <summary>The waits of the event watch; tests pass a fake clock.</summary>
    public PluginEventWatchOptions EventWatch { get; init; } = new();

    /// <summary>A pushed event: the loan watch changed a loan of this user (tests call it directly).</summary>
    public void HandleEvent(PluginEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Topic == AppManagementMethods.LoansTopic && _read && !IsLoading)
        {
            Loading = LoadAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => Loading = LoadAsync();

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
    }

    [RelayCommand]
    private Task OpenInOadmAsync(MyLoanRow? row)
    {
        if (row?.Loan.DeviceId is not { } id)
        {
            return Task.CompletedTask;
        }

        return Acting = _ctx.ShowDevicesAsync([id]);
    }

    [RelayCommand]
    private Task CopyPasswordAsync(MyLoanRow? row) => row is null ? Task.CompletedTask : Acting = CopyCoreAsync(row);

    [RelayCommand]
    private Task ReturnAsync(MyLoanRow? row) => row is null || !row.CanReturn ? Task.CompletedTask : Acting = ReturnCoreAsync(row);

    private async Task CopyCoreAsync(MyLoanRow row)
    {
        Notice = null;
        string? password = null;
        var error = await GuardedRun.RunAsync(async () =>
        {
            var json = await _ctx.InvokeAsync(AppManagementMethods.LoanPassword, AppManagementJson.Serialize(new LoanIdRequest { LoanId = row.Id }), CancellationToken.None).ConfigureAwait(true);
            password = AppManagementJson.Deserialize<LoanPasswordReply>(json).Password;
        }).ConfigureAwait(true);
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

        var error = await GuardedRun.RunAsync(async () =>
        {
            await _ctx.InvokeAsync(AppManagementMethods.LoanReturn, AppManagementJson.Serialize(new LoanIdRequest { LoanId = row.Id }), CancellationToken.None).ConfigureAwait(true);
        }).ConfigureAwait(true);
        Message = error;
        await LoadAsync().ConfigureAwait(true);
    }

    private async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var error = await GuardedRun.RunAsync(async () =>
            {
                var json = await _ctx.InvokeAsync(AppManagementMethods.Loans, "{}", CancellationToken.None).ConfigureAwait(true);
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
    }
}
