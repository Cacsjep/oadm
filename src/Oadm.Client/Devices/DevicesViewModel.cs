using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.Extensions.Logging;

using Oadm.Sdk.Client.Controls;
using Oadm.Client.Api;
using Oadm.Client.Devices.Toolbar;
using Oadm.Client.Dialogs;
using Oadm.Client.Discovery;
using Oadm.Client.Infrastructure;
using Oadm.Client.LiveView;
using Oadm.Client.Plugins;
using Oadm.Client.Tags;
using Oadm.Client.Tasks;
using Oadm.Contracts.V1;
using Oadm.Sdk.Client;
using Oadm.Sdk.Plugins;

namespace Oadm.Client.Devices;

/// <summary>Entry of the device context menu. Header "-" renders as a separator.</summary>
public sealed class MenuEntryViewModel
{
    public required string Header { get; init; }
    public string? IconKey { get; init; }
    public System.Windows.Input.ICommand? Command { get; init; }
    public object? CommandParameter { get; init; }
    public bool IsEnabled { get; init; } = true;

    /// <summary>Tooltip, also shown while the entry is disabled: why a task cannot run on the selection.</summary>
    public string? ToolTip { get; init; }

    /// <summary>Submenu entries (task groups); null for a plain entry.</summary>
    public IReadOnlyList<MenuEntryViewModel>? Items { get; init; }

    public bool IsSeparator => Header == "-";

    public static MenuEntryViewModel Separator() => new() { Header = "-" };
}

/// <summary>
/// The "Manage devices" page: toolbar (toolbar plugins, see <see cref="DeviceToolbar"/>), search,
/// device grid, context menu. Opens the host pages the toolbar asks for (add page, navigation).
/// </summary>
public sealed partial class DevicesViewModel : ObservableObject
{
    private readonly DeviceStore _store;
    private readonly TaskPluginCatalog _catalog;
    private readonly TaskPluginRunner _runner;
    private readonly IOadmApi _api;
    private readonly IDialogService _dialogs;
    private readonly IUrlLauncher _launcher;
    private readonly Func<AddDevicesMode, AddDevicesViewModel> _addPageFactory;
    private readonly ILogger<DevicesViewModel> _logger;
    private readonly Shell.UserSession? _session;
    private readonly IClipboardService? _clipboard;
    private bool _selectionNeedsLogin;
    private bool _selectionOffersChangeLogin;
    private bool _selectionNeedsPassword;
    private bool _selectionNeedsCertificate;
    private bool _selectionHasVulnerabilities;

    public DevicesViewModel(
        DeviceStore store,
        TaskPluginCatalog catalog,
        TaskPluginRunner runner,
        IOadmApi api,
        IDialogService dialogs,
        IUrlLauncher launcher,
        Func<AddDevicesMode, AddDevicesViewModel> addPageFactory,
        DeviceToolbar toolbar,
        ColumnLayoutViewModel columns,
        TasksViewModel tasks,
        LiveViewViewModel liveView,
        ILogger<DevicesViewModel> logger,
        Shell.UserSession? session = null,
        IClipboardService? clipboard = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(catalog);
        _store = store;
        _catalog = catalog;
        _runner = runner;
        _runner.Work = Work;
        _api = api;
        _dialogs = dialogs;
        _launcher = launcher;
        _addPageFactory = addPageFactory;
        _logger = logger;
        _session = session;
        _clipboard = clipboard;
        Toolbar = toolbar;
        ToolbarContext = new ToolbarContext(store, SelectedDevices, catalog, runner, api, dialogs, OpenHostPageAsync, () => tasks.ShowTasksCommand.Execute(null))
        {
            Session = session,
        };
        ToolbarContext.Work = Work;
        ToolbarContext.SelectInGrid = SelectInGrid;
        tasks.UseTaskActions(() => toolbar.TaskActions, ToolbarContext);
        toolbar.TaskActionsChanged += (_, _) => tasks.UpdateActions();
        Columns = columns;
        Tasks = tasks;
        LiveView = liveView;
        if (session is not null)
        {
            LiveView.IsAllowed = session.Has(HostPermissionKeys.DevicesLiveView);
            LiveView.Video.Settings.CanControlOptics = session.Has(HostPermissionKeys.DevicesOpticsControl);
            session.PermissionsChanged += OnPermissionsChanged;
        }

        Filters = new DeviceFilters(CandidatesOf);
        Filters.Changed += (_, _) => OnFiltersChanged();
        store.Devices.CollectionChanged += OnDevicesChanged;
        store.Loaded += (_, _) =>
        {
            OnPropertyChanged(nameof(IsLoading));
            OnPropertyChanged(nameof(IsEmpty));
        };
        store.Changed += (_, e) =>
        {
            catalog.RequestRefresh();
            FollowFilters(e);
            OnSelectedStatusMayHaveChanged();
            if (IsGrouped && (e.IsReset || TagGrouping.GroupsAffected(e.DeviceIds, store.Find)))
            {
                TagGrouping.Rebuild(FilteredDevices);
            }
        };
        store.Vulnerabilities.Changed += (_, _) => OnSelectedStatusMayHaveChanged(); // a new list: the menu entry follows
        store.Tags.Changed += (_, _) =>
        {
            if (ShownGrouping == DeviceGrouping.Tag)
            {
                TagGrouping.OnTagsRenamed();
            }
        };
        catalog.Changed += (_, _) => RebuildPluginActions();
        SelectedDevices.CollectionChanged += (_, _) => OnSelectionChanged();
        SelectedGridItems.CollectionChanged += (_, _) => SelectedDevices.ReplaceAll(DeviceTagGrouping.DistinctDevices(SelectedGridItems));
        FilteredDevices.ReplaceAll(store.Devices);
        FilteredDevices.CollectionChanged += (_, _) =>
        {
            if (IsGrouped)
            {
                TagGrouping.Rebuild(FilteredDevices);
            }
        };
        Grouping = columns.Grouping;
        ExpandCompliance = columns.ExpandCompliance;
        HasCompliance = store.Compliance.IsActive;
        store.Compliance.ChecksChanged += (_, _) => HasCompliance = store.Compliance.IsActive;
        store.Vulnerabilities.Changed += (_, _) =>
        {
            if (Oadm.Contracts.Vulnerabilities.CveId.FromSearch(SearchText) is not null)
            {
                ApplyFilter(); // a search by CVE follows a new list
            }
        };
        OnHasComplianceChanged(HasCompliance);
        HasSites = store.Sites.HasSites;
        store.Sites.PropertyChanged += (_, _) => HasSites = store.Sites.HasSites;
        OnHasSitesChanged(HasSites);
        if (columns.Find(ColumnLayoutViewModel.ComplianceKey) is { } complianceColumn)
        {
            complianceColumn.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GridColumnOption.IsVisible))
                {
                    OnPropertyChanged(nameof(ComplianceColumnOn));
                    OnPropertyChanged(nameof(ShowComplianceToggle));
                }
            };
        }

        RebuildPluginActions();
    }

    /// <summary>Toolbar plugins of the page; the view attaches their controls.</summary>
    public DeviceToolbar Toolbar { get; }

    /// <summary>What toolbar plugins see and can do.</summary>
    public ToolbarContext ToolbarContext { get; }

    /// <summary>A toolbar plugin asked for a navigation page (<see cref="HostPages"/> key); the shell navigates.</summary>
    public event EventHandler<string>? NavigateRequested;

    public ColumnLayoutViewModel Columns { get; }
    public TasksViewModel Tasks { get; }

    /// <summary>Live view side panel, opened from the device icon.</summary>
    public LiveViewViewModel LiveView { get; }

    /// <summary>The filters of the list (the Filter button and its chips); a new start of the client shows every device.</summary>
    public DeviceFilters Filters { get; }

    /// <summary>A filter narrows the list.</summary>
    public bool IsFiltered => Filters.IsSet;

    /// <summary>Rows shown in the grid (search and filters applied). Sorting is done by the grid.</summary>
    public RangeObservableCollection<DeviceRowViewModel> FilteredDevices { get; } = [];

    /// <summary>
    /// The selected devices, each once (in group mode a device selected under two tags counts once). Follows
    /// <see cref="SelectedGridItems"/>; tests and view models may set it directly.
    /// </summary>
    public RangeObservableCollection<DeviceRowViewModel> SelectedDevices { get; } = [];

    /// <summary>Kept in sync with the grid selection by the view: device rows, or (group mode) device x group rows.</summary>
    public RangeObservableCollection<object> SelectedGridItems { get; } = [];

    /// <summary>The (device x group) rows and groups of group mode.</summary>
    public DeviceTagGrouping TagGrouping { get; } = new();

    /// <summary>
    /// "Group by": a group per tag (a device under each of its tags), site or model, the devices without one last. Persisted
    /// per client.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownGrouping))]
    public partial DeviceGrouping Grouping { get; set; }

    /// <summary>What the grid is grouped by now: <see cref="Grouping"/>, but nothing for "Site" while there are no sites.</summary>
    public DeviceGrouping ShownGrouping => DeviceGroupings.Shown(Grouping, HasSites);

    /// <summary>Group mode: the grid shows <see cref="TagGrouping"/>.</summary>
    public bool IsGrouped => ShownGrouping != DeviceGrouping.None;

    partial void OnGroupingChanged(DeviceGrouping value)
    {
        Columns.Grouping = value;
        RebuildGroups();
    }

    private void RebuildGroups()
    {
        if (IsGrouped)
        {
            TagGrouping.Grouping = ShownGrouping;
            TagGrouping.Rebuild(FilteredDevices);
        }
    }

    /// <summary>The compliance checks and results of the grid's Compliance columns.</summary>
    public Compliance.ComplianceStore Compliance => _store.Compliance;

    /// <summary>The client's device mirror (the Assistant's counts, links and exports).</summary>
    public DeviceStore Store => _store;

    /// <summary>The role may use the action (the context menu's checks; true without a session).</summary>
    public bool Allows(string permission) => Can(permission);

    /// <summary>One column per compliance check instead of the Compliance column. Persisted per client.</summary>
    [ObservableProperty]
    public partial bool ExpandCompliance { get; set; }

    partial void OnExpandComplianceChanged(bool value) => Columns.ExpandCompliance = value;

    /// <summary>Why the chooser greys the Compliance column out.</summary>
    public const string ComplianceOffText = "Turn on compliance checks first (Compliance page)";

    partial void OnHasComplianceChanged(bool value)
    {
        if (Columns.Find(ColumnLayoutViewModel.ComplianceKey) is { } option)
        {
            option.IsAvailable = value;
            option.UnavailableReason = value ? null : ComplianceOffText;
        }
    }

    /// <summary>The key of the Site column.</summary>
    public const string SiteColumnKey = "site";

    /// <summary>Why the chooser greys the Site column out.</summary>
    public const string NoSitesText = "Bind a site first (Sites page)";

    /// <summary>The server has sites: the Site column shows (docs/spec/sites.md, Client: one rule for every Site column).</summary>
    [ObservableProperty]
    public partial bool HasSites { get; private set; }

    partial void OnHasSitesChanged(bool value)
    {
        Filters.SetHasSites(value);
        if (Columns.Find(SiteColumnKey) is { } option)
        {
            option.IsAvailable = value;
            option.UnavailableReason = value ? null : NoSitesText;
        }

        if (Grouping == DeviceGrouping.Site)
        {
            RebuildGroups();
            OnPropertyChanged(nameof(ShownGrouping));
        }
    }

    /// <summary>The role may see compliance, the server has it and it is on (the columns can show).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowComplianceToggle))]
    public partial bool HasCompliance { get; private set; }

    /// <summary>The Compliance column is turned on in the column chooser.</summary>
    public bool ComplianceColumnOn => Columns.Find(ColumnLayoutViewModel.ComplianceKey)?.IsVisible == true;

    /// <summary>"Show each compliance check" shows only while the Compliance column is on.</summary>
    public bool ShowComplianceToggle => HasCompliance && ComplianceColumnOn;

    /// <summary>The toolbar's "Show each compliance check" button.</summary>
    [RelayCommand]
    private void ToggleExpandCompliance() => ExpandCompliance = !ExpandCompliance;

    /// <summary>Context menu for the current selection: core actions plus runnable task plugins.</summary>
    public ObservableCollection<MenuEntryViewModel> ContextMenuEntries { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    public string StatusLine => IsFiltered
        ? string.Create(CultureInfo.CurrentCulture, $"{FilteredDevices.Count} of {_store.Devices.Count} devices, {SelectedDevices.Count} selected")
        : string.Create(CultureInfo.CurrentCulture, $"{_store.Devices.Count} devices, {SelectedDevices.Count} selected");

    /// <summary>The server's waiting list of imports: the line "2,412 devices waiting to be added" next to <see cref="StatusLine"/>.</summary>
    public WaitingDevicesState Waiting => _store.Waiting;

    /// <summary>The "Waiting devices" dialog: the devices of imports that did not answer yet.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private async Task OpenWaitingAsync()
    {
        var waiting = new WaitingDevicesViewModel(_api, _dialogs, _store.Waiting, HasSites);
        await _dialogs.ShowWaitingDevicesAsync(waiting).ConfigureAwait(true);
    }

    public bool HasSearch => SearchText.Length > 0;

    /// <summary>The progress row below the toolbar for actions on many devices (remove, start tasks, export).</summary>
    public Oadm.Client.Infrastructure.WorkIndicator Work { get; } = new();

    /// <summary>The context menu's entry while the task list is still on its way.</summary>
    public const string LoadingTasksText = "Loading tasks";

    /// <summary>No device yet: the empty page with Add devices (only once the first device list arrived).</summary>
    public bool IsEmpty => _store.IsLoaded && _store.Devices.Count == 0;

    /// <summary>The first device list is still on its way: the page shows the ring.</summary>
    public bool IsLoading => !_store.IsLoaded;

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearch));
        ApplyFilter();
        if (IsFiltered)
        {
            OnPropertyChanged(nameof(StatusLine)); // it counts the devices shown
        }
    }

    // ------------------------------------------------------------ commands

    /// <summary>Opens the add page in a mode (the Scan, Scan IP range and Add manually toolbar plugins).</summary>
    [RelayCommand]
    private Task OpenAddPageAsync(AddDevicesMode mode) => RunAddPageAsync(mode);

    private bool HasSelection => SelectedDevices.Count > 0;

    /// <summary>The user's role may remove devices (the menu entry, the Del key).</summary>
    internal bool MayRemove => Can(HostPermissionKeys.DevicesAddRemove);

    /// <summary>Context menu "Remove" and the Del key: the same flow as the Remove toolbar plugin.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task RemoveAsync()
    {
        int count = SelectedDevices.Count;
        if (await RemoveToolbarPlugin.ConfirmAndRemoveAsync(ToolbarContext).ConfigureAwait(true))
        {
            LogRemoved(_logger, count);
        }
    }

    /// <summary>Context menu "Refresh": the same flow as the Refresh toolbar plugin (one call for the selection).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task RefreshAsync() => RefreshToolbarPlugin.RefreshSelectionAsync(ToolbarContext);

    /// <summary>
    /// Context menu "Log in": for the devices of the selection whose stored credentials are rejected (status Credentials
    /// required, nothing else). One server call for all of them; "Save to credential list" only for administrators.
    /// </summary>
    [RelayCommand]
    private async Task LogInAsync()
    {
        List<DeviceRowViewModel> devices = LoginTargets();
        if (devices.Count == 0)
        {
            return;
        }

        await ShowLoginDialogAsync(devices, DeviceLoginMode.LogIn).ConfigureAwait(true);
    }

    /// <summary>
    /// Context menu "Change device login": another login for every selected device; OADM stores it only where the device
    /// accepts it, nothing on the device changes. The same dialog and server call as "Log in".
    /// </summary>
    [RelayCommand]
    private async Task ChangeDeviceLoginAsync()
    {
        if (SelectedDevices.Count > 0)
        {
            await ShowLoginDialogAsync([.. SelectedDevices], DeviceLoginMode.ChangeLogin).ConfigureAwait(true);
        }
    }

    private async Task ShowLoginDialogAsync(List<DeviceRowViewModel> devices, DeviceLoginMode mode)
    {
        var login = new DeviceLoginViewModel(_api, devices, _session?.IsAdmin ?? false, mode);
        bool allLoggedIn = await _dialogs.ShowDeviceLoginAsync(login).ConfigureAwait(true);
        if (allLoggedIn && !string.IsNullOrEmpty(login.CredentialListNote))
        {
            await _dialogs.ShowMessageAsync(login.Title, login.CredentialListNote).ConfigureAwait(true);
        }
    }

    public const string CopyAddressMenuHeader = "Copy address";

    public const string CopyMacAddressMenuHeader = "Copy MAC address";

    /// <summary>
    /// The devices of the grid in the order it shows them (sorted, grouped; a device under several tags more than once).
    /// Set by the view; null without one (tests): <see cref="FilteredDevices"/>.
    /// </summary>
    public Func<IEnumerable<DeviceRowViewModel>>? ShownOrder { get; set; }

    /// <summary>Context menu "Copy address": the selected devices' addresses, one per line, in grid order.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task CopyAddressAsync() => CopyAsync(d => d.DisplayAddress);

    /// <summary>Context menu "Copy MAC address": as the MAC address column shows it, one per line, in grid order.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task CopyMacAddressAsync() => CopyAsync(d => d.Serial);

    private async Task CopyAsync(Func<DeviceRowViewModel, string> value)
    {
        if (_clipboard is null || SelectedDevices.Count == 0)
        {
            return;
        }

        await _clipboard.SetTextAsync(string.Join(Environment.NewLine, SelectedInGridOrder().Select(value))).ConfigureAwait(true);
    }

    /// <summary>
    /// The selected devices, each once, in grid order (O(rows)). Selected devices the grid does not show (a collapsed
    /// group) come last.
    /// </summary>
    internal IReadOnlyList<DeviceRowViewModel> SelectedInGridOrder()
    {
        if (SelectedDevices.Count <= 1)
        {
            return [.. SelectedDevices];
        }

        var pending = SelectedDevices.ToHashSet();
        var ordered = new List<DeviceRowViewModel>(pending.Count);
        foreach (DeviceRowViewModel row in ShownOrder?.Invoke() ?? FilteredDevices)
        {
            if (pending.Remove(row))
            {
                ordered.Add(row);
            }
        }

        if (pending.Count > 0)
        {
            ordered.AddRange(SelectedDevices.Where(pending.Contains));
        }

        return ordered;
    }

    /// <summary>
    /// Context menu "Set password": the first root password for the devices of the selection in factory default (status
    /// Password not set, nothing else). One server call for all of them.
    /// </summary>
    [RelayCommand]
    private async Task SetPasswordAsync()
    {
        List<DeviceRowViewModel> devices = SetPasswordTargets();
        if (devices.Count > 0)
        {
            await _dialogs.ShowDeviceSetPasswordAsync(new DeviceSetPasswordViewModel(_api, devices, _session?.IsAdmin ?? false)).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Context menu "Trust new certificate": the certificate the devices of the selection with Certificate changed present
    /// now, trusted after the user saw it, instead of removing and adding them again.
    /// </summary>
    [RelayCommand]
    private async Task TrustCertificateAsync()
    {
        List<DeviceRowViewModel> devices = TrustCertificateTargets();
        if (devices.Count > 0)
        {
            await _dialogs.ShowDeviceTrustCertificateAsync(new DeviceTrustCertificateViewModel(_api, devices)).ConfigureAwait(true);
        }
    }

    /// <summary>The selected devices with Certificate changed (O(selection)).</summary>
    internal List<DeviceRowViewModel> TrustCertificateTargets() =>
        SelectedDevices.Where(d => d.ContractStatus == DeviceStatus.CertificateChanged).ToList();

    /// <summary>The selected devices without a password yet (O(selection)).</summary>
    internal List<DeviceRowViewModel> SetPasswordTargets() =>
        SelectedDevices.Where(d => d.ContractStatus == DeviceStatus.PasswordNotSet).ToList();

    /// <summary>
    /// Context menu "Tags": the Tags dialog for the selection (tag check boxes for all / some / none of the devices, new
    /// tags, and for administrators rename, recolor and delete). OK applies the changes in one server call.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task EditTagsAsync()
    {
        if (SelectedDevices.Count == 0)
        {
            return;
        }

        var dialog = new DeviceTagsViewModel(_api, _store.Tags, [.. SelectedDevices], _store.Devices, Can(HostPermissionKeys.TagsManage) && (_session?.HasAllDevices ?? true), _dialogs.ConfirmAsync);
        await _dialogs.ShowDeviceTagsAsync(dialog).ConfigureAwait(true);
    }

    /// <summary>The context menu entry of a device with known CVEs.</summary>
    public const string VulnerabilitiesMenuHeader = "Vulnerabilities";

    /// <summary>The CVEs of the selected devices, with their descriptions and advisories.</summary>
    [RelayCommand]
    private async Task ShowVulnerabilitiesAsync()
    {
        if (!SelectionHasVulnerabilities())
        {
            return;
        }

        await _dialogs.ShowDeviceVulnerabilitiesAsync(new Vulnerabilities.DeviceVulnerabilitiesViewModel([.. SelectedDevices], _launcher)).ConfigureAwait(true);
    }

    /// <summary>The context menu's submenu of OADM's own settings for the selected devices.</summary>
    public const string OadmMenuHeader = "OADM";

    /// <summary>The context menu entry of devices with Certificate changed.</summary>
    public const string TrustCertificateMenuHeader = "Trust new certificate";

    public const string RtspPortMenuHeader = "RTSP port";

    /// <summary>
    /// Context menu "OADM > RTSP port": the port OADM uses for live view and events of the selected devices with live video (a port
    /// forward); stored in OADM, the devices are not changed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task EditRtspPortAsync()
    {
        var targets = SelectedDevices.Where(d => d.HasLiveVideo).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        bool saved = await _dialogs.ShowRtspPortAsync(new RtspPortViewModel(_api, targets)).ConfigureAwait(true);
        if (saved && LiveView.IsOpen && LiveView.Device is { } shown && targets.Contains(shown))
        {
            LiveView.Open(shown); // the open stream switches to the new port
        }
    }

    /// <summary>The selected devices that reject their stored credentials (O(selection)).</summary>
    internal List<DeviceRowViewModel> LoginTargets() =>
        SelectedDevices.Where(d => d.ContractStatus == DeviceStatus.CredentialsRequired).ToList();

    /// <summary>Host pages for <see cref="IToolbarContext.OpenAsync"/>.</summary>
    internal Task OpenHostPageAsync(string hostPage)
    {
        switch (hostPage)
        {
            case HostPages.AddScan:
                return RunAddPageAsync(AddDevicesMode.Scan);
            case HostPages.AddIpRange:
                return RunAddPageAsync(AddDevicesMode.IpRange);
            case HostPages.AddManually:
                return RunAddPageAsync(AddDevicesMode.Manual);
            case HostPages.ExportDevices:
                return ExportDevicesAsync();
            case HostPages.AddImport:
                return ImportDevicesAsync();
            case HostPages.AddImportAdm:
                return ImportDevicesAsync(fromAdm: true);
            default:
                NavigateRequested?.Invoke(this, hostPage);
                return Task.CompletedTask;
        }
    }

    /// <summary>Whether devices at a site open in Web View: it is on and the role may open devices.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SiteWebInterfaceTip), nameof(IsWebViewOn))]
    public partial SiteWebAccess WebViewAccess { get; set; }

    /// <summary>Devices at a site open in Web View (it is on and the role may open devices).</summary>
    public bool IsWebViewOn => WebViewAccess == SiteWebAccess.Available;

    /// <summary>The tooltip of the address link of a device at a site.</summary>
    public string SiteWebInterfaceTip => SiteWebViewTexts.Tip(WebViewAccess);

    /// <summary>
    /// The devices to select in the grid (the Assistant's tables, docs/spec/assistant.md): the view selects their rows in one
    /// step (<see cref="SelectRequested"/>). A search or filter that hides some of them is cleared first. Without a view (tests) the
    /// selection is set directly. Unknown ids are left out.
    /// </summary>
    public void SelectInGrid(IEnumerable<string> deviceIds)
    {
        ArgumentNullException.ThrowIfNull(deviceIds);
        var rows = deviceIds.Select(_store.Find).OfType<DeviceRowViewModel>().Distinct().ToList();
        if (HasSearch || IsFiltered)
        {
            var shown = FilteredDevices.ToHashSet();
            if (rows.Any(r => !shown.Contains(r)))
            {
                SearchText = "";
                Filters.Clear();
            }
        }

        if (SelectRequested is { } select)
        {
            select(this, rows);
        }
        else
        {
            SelectedDevices.ReplaceAll(rows);
        }
    }

    /// <summary>The rows <see cref="SelectInGrid"/> asks the view to select (all others unselected).</summary>
    public event EventHandler<IReadOnlyList<DeviceRowViewModel>>? SelectRequested;

    /// <summary>A device at a site asks for its web interface: the shell opens it in Web View.</summary>
    public event EventHandler<string>? OpenInWebViewRequested;

    partial void OnWebViewAccessChanged(SiteWebAccess value) => RebuildContextMenu();

    [RelayCommand]
    private async Task OpenWebUiAsync(DeviceRowViewModel? device)
    {
        device ??= SelectedDevices.FirstOrDefault();
        if (device is null)
        {
            return;
        }

        if (device.IsAtSite)
        {
            // The user's computer usually cannot reach the site: Web View goes through the server and the node.
            if (IsWebViewOn)
            {
                OpenInWebViewRequested?.Invoke(this, device.Id);
            }

            return;
        }

        try
        {
            string url = await _api.GetWebUiUrlAsync(device.Id, CancellationToken.None).ConfigureAwait(true);
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                await _launcher.OpenAsync(uri).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            LogActionFailed(_logger, ex, "open web interface");
        }
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    [RelayCommand(CanExecute = nameof(CanRunPlugin))]
    private async Task RunPluginAsync(TaskPluginInfo? plugin)
    {
        if (plugin is null)
        {
            return;
        }

        IReadOnlyList<string>? taskIds = await _runner.RunAsync(plugin, SelectedDevices.ToList(), CancellationToken.None).ConfigureAwait(true);
        if (taskIds is { Count: > 0 })
        {
            Tasks.ShowTasksCommand.Execute(null);
        }
    }

    private bool CanRunPlugin(TaskPluginInfo? plugin) =>
        plugin is not null && TaskPluginCatalog.RunnableFor([plugin], SelectedIds()).Any();

    // ------------------------------------------------------------ internals

    private async Task RunAddPageAsync(AddDevicesMode mode)
    {
        if (await ChooseCredentialsAsync().ConfigureAwait(true) is not { } credentialIds)
        {
            return;
        }

        AddDevicesViewModel page = _addPageFactory(mode);
        page.CredentialIds = credentialIds;
        await using (page.ConfigureAwait(true))
        {
            await _dialogs.ShowAddDevicesAsync(page).ConfigureAwait(true);
        }
    }

    /// <summary>The last Continue of Choose credentials in this client session (pre-ticked next time); UI thread only.</summary>
    private IReadOnlyList<string> _lastCredentialIds = [];

    /// <summary>
    /// Choose credentials before the add page (docs/spec/add-devices.md): only for an Administrator whose credential list
    /// holds more entries than one add tries. Returns the chosen ids in try order, empty when the server takes the first
    /// ones (no dialog), null on Cancel (no add page).
    /// </summary>
    internal async Task<IReadOnlyList<string>?> ChooseCredentialsAsync()
    {
        if (_session?.IsAdmin != true)
        {
            return [];
        }

        IReadOnlyList<CredentialEntry> entries;
        try
        {
            entries = await _api.ListCredentialsAsync(CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCredentialListFailed(_logger, ex.Message); // the server still takes the first ones of the list
            return [];
        }

        if (!CredentialChoiceViewModel.Applies(isAdministrator: true, entries.Count))
        {
            return [];
        }

        var choice = new CredentialChoiceViewModel(_api, entries, _lastCredentialIds);
        if (!await _dialogs.ShowCredentialChoiceAsync(choice).ConfigureAwait(true))
        {
            return null;
        }

        _lastCredentialIds = choice.ChosenIds;
        return _lastCredentialIds;
    }

    /// <summary>CSV files of the export and the import.</summary>
    internal static readonly FileType CsvFile = new("CSV file", "csv", "text/csv");

    /// <summary>The question before importing an ADM export of several servers.</summary>
    internal static string MultiServerText(IReadOnlyList<string> servers) =>
        $"The export comes from {servers.Count} AXIS Device Manager servers ({string.Join(", ", servers)}). OADM manages its "
        + "devices from one server: devices only the other servers reach show Not found.";

    /// <summary>The device export of AXIS Device Manager.</summary>
    internal static readonly FileType AdmFile = new("AXIS Device Manager export", "json", "application/json");

    /// <summary>
    /// Export devices: the selected devices, or every device the search and the filters show when none is selected, as
    /// CSV (<see cref="DeviceListCsv"/>), in the grid's unsorted order. O(n).
    /// </summary>
    internal async Task ExportDevicesAsync()
    {
        IReadOnlyList<DeviceRowViewModel> rows = ExportRows();
        if (rows.Count == 0)
        {
            await _dialogs.ShowMessageAsync("Export devices", "There are no devices to export.").ConfigureAwait(true);
            return;
        }

        try
        {
            // Off the UI thread with the progress row: 30,000 rows are written in a fraction of a second, but never freeze.
            byte[] content = await Work.RunAsync("Preparing the export", () => Task.Run(() => DeviceListCsv.ToBytes(rows))).ConfigureAwait(true);
            string? saved = await _dialogs.SaveFileAsync("Export devices", DeviceListCsv.DefaultFileName(DateTime.Now), CsvFile, content).ConfigureAwait(true);
            if (saved is not null)
            {
                LogExported(_logger, rows.Count, saved);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogActionFailed(_logger, ex, "export");
            await _dialogs.ShowMessageAsync("Export devices", "The file could not be saved: " + ex.Message).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Import devices: shows the columns and an example first (<see cref="ImportHelpViewModel"/>), then asks for a CSV file (<see cref="DeviceImportFile"/>) and opens the add page with
    /// every address of it. A file that cannot be used at all is explained in the message window; problems
    /// of single lines show in their rows.
    /// </summary>
    internal async Task ImportDevicesAsync(bool fromAdm = false)
    {
        var help = fromAdm ? ImportHelpViewModel.ForAdm() : ImportHelpViewModel.ForFile();
        if (!await _dialogs.ShowImportHelpAsync(help).ConfigureAwait(true))
        {
            return;
        }

        DeviceImportFile file;
        try
        {
            PickedFile? picked = await _dialogs.OpenFileAsync(help.Title, fromAdm ? AdmFile : CsvFile, DeviceImportFile.MaxBytes).ConfigureAwait(true);
            if (picked is null)
            {
                return;
            }

            file = fromAdm
                ? AdmDeviceExport.Parse(picked.Name, picked.Content, picked.IsTooLarge)
                : DeviceImportFile.Parse(picked.Name, picked.Content, picked.IsTooLarge);
        }
        catch (DeviceImportException ex)
        {
            await _dialogs.ShowMessageAsync(help.Title, ex.Message).ConfigureAwait(true);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync(help.Title, "The file could not be read: " + ex.Message).ConfigureAwait(true);
            return;
        }

        if (file.AdmServers.Count > 1
            && !await _dialogs.ConfirmAsync(help.Title, MultiServerText(file.AdmServers), "Import").ConfigureAwait(true))
        {
            return;
        }

        if (await ChooseCredentialsAsync().ConfigureAwait(true) is not { } credentialIds)
        {
            return;
        }

        LogImporting(_logger, file.Lines.Count, file.FileName);
        AddDevicesViewModel page = _addPageFactory(AddDevicesMode.Import);
        page.CredentialIds = credentialIds;
        page.SetImport(file);
        await using (page.ConfigureAwait(true))
        {
            await _dialogs.ShowAddDevicesAsync(page).ConfigureAwait(true);
        }
    }

    /// <summary>The devices an export writes: the selection when there is one, else what the search and the filters show.</summary>
    internal IReadOnlyList<DeviceRowViewModel> ExportRows()
    {
        if (SelectedDevices.Count == 0)
        {
            return [.. FilteredDevices];
        }

        var selected = SelectedDevices.ToHashSet();
        return _store.Devices.Where(selected.Contains).ToList();
    }

    private List<string> SelectedIds() => SelectedDevices.Select(d => d.Id).ToList();

    private void OnDevicesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems is not null:
                foreach (DeviceRowViewModel row in e.NewItems.OfType<DeviceRowViewModel>().Where(IsShown))
                {
                    FilteredDevices.Add(row);
                    _shownRows?.Add(row);
                }

                break;
            case NotifyCollectionChangedAction.Remove when e.OldItems is not null:
                foreach (DeviceRowViewModel row in e.OldItems.OfType<DeviceRowViewModel>())
                {
                    FilteredDevices.Remove(row);
                    _shownRows?.Remove(row);
                    SelectedDevices.Remove(row);
                    if (LiveView.Device?.Id == row.Id)
                    {
                        LiveView.CloseCommand.Execute(null);
                    }
                }

                break;
            default:
                // Reset (a snapshot or a batch of several adds/removes): filter again, drop removed rows from the selection.
                ApplyFilter();
                RemoveGoneFromSelection();
                break;
        }

        OnPropertyChanged(nameof(StatusLine));
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>
    /// Search and filters over all devices: O(n) matching and at most one collection notification (Reset), none when
    /// the result did not change. The former version used List.Contains inside loops (O(n^2), 25 million
    /// comparisons for 5,000 devices) and one event per added or removed row.
    /// </summary>
    internal void ApplyFilter()
    {
        bool filtered = IsFiltered;
        IReadOnlyList<DeviceRowViewModel> rows = string.IsNullOrWhiteSpace(SearchText) && !filtered
            ? _store.Devices
            : _store.Devices.Where(IsShown).ToList();
        _shownRows = filtered ? [.. rows] : null;
        FilteredDevices.ReplaceAll(rows);
    }

    /// <summary>The rows shown while a filter is set (<see cref="FilteredDevices"/> as a set); null without a filter.</summary>
    private HashSet<DeviceRowViewModel>? _shownRows;

    /// <summary>Up to this many rows enter or leave a filtered list one by one; more are one change.</summary>
    private const int SingleRowChanges = 20;

    private bool IsShown(DeviceRowViewModel row) => row.Matches(SearchText) && Filters.Matches(row);

    /// <summary>What the editor of <paramref name="filter"/> lists: the devices the search and the other filters show.</summary>
    private IEnumerable<DeviceRowViewModel> CandidatesOf(DeviceValueFilter filter) =>
        _store.Devices.Where(d => d.Matches(SearchText) && Filters.Matches(d, except: filter));

    private void OnFiltersChanged()
    {
        OnPropertyChanged(nameof(IsFiltered));
        ApplyFilter();
        OnPropertyChanged(nameof(StatusLine));
    }

    /// <summary>
    /// A changed device enters or leaves a filtered list (Status: Unreachable, and the device is back). Only the changed
    /// ids are looked at.
    /// </summary>
    private void FollowFilters(DeviceStoreChangedEventArgs e)
    {
        if (_shownRows is not { } shown)
        {
            return;
        }

        var moved = e.IsReset
            ? null
            : e.DeviceIds.Select(_store.Find).OfType<DeviceRowViewModel>().Where(r => IsShown(r) != shown.Contains(r)).ToList();
        if (moved is null || moved.Count > SingleRowChanges)
        {
            ApplyFilter();
        }
        else
        {
            foreach (var row in moved)
            {
                if (shown.Remove(row))
                {
                    FilteredDevices.Remove(row);
                }
                else
                {
                    shown.Add(row);
                    FilteredDevices.Add(row);
                }
            }
        }

        OnPropertyChanged(nameof(StatusLine));
    }

    private void RemoveGoneFromSelection()
    {
        if (SelectedDevices.Count > 0)
        {
            SelectedDevices.RemoveAll(row => _store.Find(row.Id) != row);
        }

        if (LiveView.Device is { } shown && _store.Find(shown.Id) is null)
        {
            LiveView.CloseCommand.Execute(null);
        }
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(StatusLine));
        RemoveCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        EditTagsCommand.NotifyCanExecuteChanged();
        CopyAddressCommand.NotifyCanExecuteChanged();
        CopyMacAddressCommand.NotifyCanExecuteChanged();
        RunPluginCommand.NotifyCanExecuteChanged();
        RebuildContextMenu();
    }

    private void RebuildPluginActions()
    {
        RunPluginCommand.NotifyCanExecuteChanged();
        RebuildContextMenu();
    }

    /// <summary>
    /// Core actions, then every menu task plugin in its group; one that cannot run on the whole selection is disabled
    /// with the reason as tooltip (unsupported tasks stay visible, greyed out).
    /// </summary>
    internal void RebuildContextMenu()
    {
        ContextMenuEntries.Clear();
        int count = SelectedDevices.Count;
        if (count == 0)
        {
            return;
        }

        // Every entry follows the role's permissions (the server checks each call again).
        if (Can(HostPermissionKeys.DevicesWebInterface))
        {
            bool atSite = count == 1 && SelectedDevices[0].IsAtSite;
            ContextMenuEntries.Add(new MenuEntryViewModel
            {
                Header = "Open web interface",
                IconKey = "externalLink",
                Command = OpenWebUiCommand,
                IsEnabled = count == 1 && (!atSite || IsWebViewOn),
                ToolTip = atSite ? SiteWebInterfaceTip : null,
            });
        }

        // Copying is reading what the grid shows: every role.
        ContextMenuEntries.Add(new MenuEntryViewModel { Header = CopyAddressMenuHeader, IconKey = "copy", Command = CopyAddressCommand });
        ContextMenuEntries.Add(new MenuEntryViewModel { Header = CopyMacAddressMenuHeader, IconKey = "copy", Command = CopyMacAddressCommand });

        if (Can(HostPermissionKeys.DevicesRefresh))
        {
            ContextMenuEntries.Add(new MenuEntryViewModel { Header = "Refresh", IconKey = "refresh", Command = RefreshCommand });
        }

        _selectionNeedsLogin = SelectionNeedsLogin();
        if (_selectionNeedsLogin && Can(HostPermissionKeys.DevicesLogin))
        {
            ContextMenuEntries.Add(new MenuEntryViewModel { Header = DeviceLoginViewModel.LogInTitle, IconKey = "key", Command = LogInCommand });
        }

        _selectionOffersChangeLogin = SelectionOffersChangeLogin();
        if (_selectionOffersChangeLogin && Can(HostPermissionKeys.DevicesLogin))
        {
            ContextMenuEntries.Add(new MenuEntryViewModel { Header = DeviceLoginViewModel.ChangeLoginTitle, IconKey = "key", Command = ChangeDeviceLoginCommand });
        }

        _selectionNeedsPassword = SelectionNeedsPassword();
        if (_selectionNeedsPassword && Can(HostPermissionKeys.DevicesLogin))
        {
            ContextMenuEntries.Add(new MenuEntryViewModel { Header = "Set password", IconKey = "lock", Command = SetPasswordCommand });
        }

        _selectionNeedsCertificate = SelectionNeedsCertificate();
        if (_selectionNeedsCertificate && Can(HostPermissionKeys.DevicesAddRemove))
        {
            ContextMenuEntries.Add(new MenuEntryViewModel { Header = TrustCertificateMenuHeader, IconKey = "shield", Command = TrustCertificateCommand });
        }

        if (Can(HostPermissionKeys.TagsAssign))
        {
            ContextMenuEntries.Add(new MenuEntryViewModel { Header = "Tags", IconKey = "tag", Command = EditTagsCommand });
        }

        // Only when a selected device has known CVEs: no entry that opens an empty window.
        _selectionHasVulnerabilities = SelectionHasVulnerabilities();
        if (_selectionHasVulnerabilities)
        {
            ContextMenuEntries.Add(new MenuEntryViewModel { Header = VulnerabilitiesMenuHeader, IconKey = "shieldAlert", Command = ShowVulnerabilitiesCommand });
        }

        IReadOnlyList<TaskPluginInfo> plugins = _catalog.Plugins;
        if (!_catalog.IsLoaded)
        {
            // The task list follows the device list (about 2 s at 30,000 devices): say so instead of a menu without tasks.
            ContextMenuEntries.Add(MenuEntryViewModel.Separator());
            ContextMenuEntries.Add(new MenuEntryViewModel { Header = LoadingTasksText, IconKey = "refresh", IsEnabled = false });
        }
        else if (plugins.Count > 0)
        {
            List<string> ids = SelectedIds();
            ContextMenuEntries.Add(MenuEntryViewModel.Separator());
            foreach (MenuEntryViewModel group in TaskMenuGroups(plugins, RunPluginCommand, p => TaskPluginCatalog.NotRunnableReason(p, ids)))
            {
                ContextMenuEntries.Add(group);
            }
        }

        // OADM: settings of OADM itself for these devices (nothing is written to the devices), rarely needed: a submenu
        // after the task groups. RTSP port: devices with live video only.
        if (Can(HostPermissionKeys.DevicesOpticsControl) && SelectedDevices.Any(d => d.HasLiveVideo))
        {
            if (plugins.Count == 0)
            {
                ContextMenuEntries.Add(MenuEntryViewModel.Separator());
            }

            ContextMenuEntries.Add(new MenuEntryViewModel
            {
                Header = OadmMenuHeader,
                IconKey = "settings",
                Items = [new MenuEntryViewModel { Header = RtspPortMenuHeader, IconKey = "video", Command = EditRtspPortCommand }],
            });
        }

        // Remove last, after its own separator: away from the everyday entries.
        if (MayRemove)
        {
            ContextMenuEntries.Add(MenuEntryViewModel.Separator());
            ContextMenuEntries.Add(new MenuEntryViewModel { Header = "Remove", IconKey = "remove", Command = RemoveCommand });
        }

        // No leading separator when only task groups follow.
        if (ContextMenuEntries.Count > 0 && ContextMenuEntries[0].IsSeparator)
        {
            ContextMenuEntries.RemoveAt(0);
        }
    }

    /// <summary>The role allows <paramref name="permission"/> (without a session, in tests: everything).</summary>
    private bool Can(string permission) => _session?.Has(permission) ?? true;

    /// <summary>A role change: the context menu and the live view follow at once.</summary>
    private void OnPermissionsChanged(object? sender, EventArgs e)
    {
        RebuildContextMenu();
        LiveView.IsAllowed = Can(HostPermissionKeys.DevicesLiveView);
        LiveView.Video.Settings.CanControlOptics = Can(HostPermissionKeys.DevicesOpticsControl);
    }

    private bool SelectionNeedsLogin() => SelectedDevices.Any(d => d.ContractStatus == DeviceStatus.CredentialsRequired);

    /// <summary>A selection of Credentials required devices only has "Log in" alone.</summary>
    private bool SelectionOffersChangeLogin() => SelectedDevices.Any(d => d.ContractStatus != DeviceStatus.CredentialsRequired);

    private bool SelectionNeedsPassword() => SelectedDevices.Any(d => d.ContractStatus == DeviceStatus.PasswordNotSet);

    private bool SelectionNeedsCertificate() => SelectedDevices.Any(d => d.ContractStatus == DeviceStatus.CertificateChanged);

    private bool SelectionHasVulnerabilities() => SelectedDevices.Any(d => d.Vulnerabilities.Any);

    /// <summary>A device changed: the "Log in" and "Change device login" entries follow the status of the selected devices (O(selection), rebuilt only on a change).</summary>
    private void OnSelectedStatusMayHaveChanged()
    {
        if (SelectedDevices.Count > 0 && (SelectionNeedsLogin() != _selectionNeedsLogin || SelectionNeedsPassword() != _selectionNeedsPassword
            || SelectionOffersChangeLogin() != _selectionOffersChangeLogin
            || SelectionNeedsCertificate() != _selectionNeedsCertificate || SelectionHasVulnerabilities() != _selectionHasVulnerabilities))
        {
            RebuildContextMenu();
        }
    }

    /// <summary>
    /// One submenu per task group (sorted by name), even with a single entry; inside, the
    /// tasks sorted by name with their icons. Names never end with "..." (stripped defensively) and are
    /// shortened to <see cref="TaskPluginNames.MaxDisplayNameLength"/> characters. <paramref name="notRunnableReason"/>
    /// gives the reason a task cannot run on the selection (null = it can): such a task is disabled with the reason as
    /// tooltip; a group whose tasks are all disabled stays.
    /// </summary>
    internal static IEnumerable<MenuEntryViewModel> TaskMenuGroups(
        IEnumerable<TaskPluginInfo> plugins,
        System.Windows.Input.ICommand run,
        Func<TaskPluginInfo, string?>? notRunnableReason = null) =>
        plugins
            .Select(p => (Plugin: p, Reason: notRunnableReason?.Invoke(p)))
            .GroupBy(e => TaskPluginNames.NormalizeGroup(e.Plugin.Group), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g =>
            {
                // Destructive entries (ITaskPlugin.IsDestructive) last, after a separator: away from the everyday ones.
                List<MenuEntryViewModel> Entries(bool destructive) => [.. g
                    .Where(e => e.Plugin.Destructive == destructive)
                    .Select(e => new MenuEntryViewModel
                    {
                        Header = TaskPluginNames.Normalize(e.Plugin.DisplayName),
                        IconKey = string.IsNullOrEmpty(e.Plugin.IconKey) ? "plugin" : e.Plugin.IconKey,
                        Command = run,
                        CommandParameter = e.Plugin,
                        IsEnabled = e.Reason is null,
                        ToolTip = e.Reason,
                    })
                    .OrderBy(e => e.Header, StringComparer.CurrentCultureIgnoreCase)];
                var everyday = Entries(false);
                var destructive = Entries(true);
                return new MenuEntryViewModel
                {
                    Header = g.Key,
                    IconKey = GroupIconKey(g.Key),
                    Items = everyday.Count > 0 && destructive.Count > 0 ? [.. everyday, MenuEntryViewModel.Separator(), .. destructive] : [.. everyday, .. destructive],
                };
            });

    /// <summary>Icon of a well-known group; other groups show the plugin icon.</summary>
    internal static string GroupIconKey(string group) => group switch
    {
        TaskGroups.Applications => "app",
        TaskGroups.Maintenance => "settings",
        TaskGroups.Network => "network",
        TaskGroups.Security => "key",
        TaskGroups.Users => "users",
        TaskGroups.Video => "video",
        TaskGroups.Overlays => "text",
        _ => "plugin",
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the credential list before adding devices: {Reason}")]
    private static partial void LogCredentialListFailed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} device(s)")]
    private static partial void LogRemoved(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Importing {Count} address line(s) from {FileName}")]
    private static partial void LogImporting(ILogger logger, int count, string fileName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Exported {Count} device(s) to {FileName}")]
    private static partial void LogExported(ILogger logger, int count, string fileName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not {Action} devices")]
    private static partial void LogActionFailed(ILogger logger, Exception ex, string action);
}
