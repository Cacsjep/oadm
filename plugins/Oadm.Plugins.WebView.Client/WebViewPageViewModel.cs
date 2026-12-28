using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Oadm.Sdk.Client;
using Oadm.Sdk.Client.Collections;
using Oadm.Sdk.Client.Controls;
using Oadm.Sdk.Client.Validation;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.WebView.Client;

/// <summary>Whether the embedded browser exists on this computer, and what to install when not.</summary>
public sealed record WebRuntimeState(bool IsAvailable, string? Problem)
{
    public static WebRuntimeState Available { get; } = new(true, null);
}

/// <summary>
/// The Web View page: the devices grouped by tag on the left (a device with several tags under each; "No tag" last),
/// browser tabs on the right, one per device. A click on a device opens its tab or brings it to the front. The page select
/// opens a preset, a custom path or a saved path in the active tab, and new tabs use the page chosen last. Saved paths are
/// kept on the server, read when the page is made and again each time the select opens.
/// </summary>
public sealed partial class WebViewPageViewModel : ValidatingViewModel, IDisposable
{
    private readonly ICorePluginClientContext _ctx;
    private readonly HashSet<WebTab> _closed = [];
    private readonly CancellationTokenSource _life = new();
    private static readonly JsonSerializerOptions Json = PluginJson.CreateOptions();

    private bool _applyingTab;
    private IReadOnlyList<SavedPath> _saved = [];
    private bool _full;
    private bool _loaded;
    private int _changes;

    public WebViewPageViewModel(ICorePluginClientContext ctx, WebRuntimeState runtime, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(runtime);
        _ctx = ctx;
        Runtime = runtime;
        Time = time ?? TimeProvider.System;
        Choices = [.. WebPagePreset.All];
        SelectedPreset = WebPagePreset.All[0];
        Validation.Rule(nameof(CustomPath), CustomPathProblem);
        _ctx.DevicesChanged += OnDevicesChanged;
        _ctx.OpenDeviceRequested += OnOpenDeviceRequested;
        _ctx.OpenDevicePageRequested += OnOpenDevicePageRequested;
        _ctx.PermissionsChanged += (_, _) =>
        {
            if (!MayOpen)
            {
                CloseAllTabs(); // the role lost "Open devices": open pages close too
            }

            ApplySaved(new SavedPathList(_saved, _full)); // the remove buttons follow the right
            OnPropertyChanged(nameof(MaySave));
            OnPropertyChanged(nameof(ShowSave));
            OnPropertyChanged(nameof(MayOpen));
            OnPropertyChanged(nameof(ShowNotAllowed));
            OnPropertyChanged(nameof(ShowNoTabs));
        };
        Rebuild();
        _ = LoadPathsAsync();
    }

    public WebRuntimeState Runtime { get; }

    /// <summary>The clock of the tabs (the pause between two addresses for the system browser); tests pass a fake one.</summary>
    internal TimeProvider Time { get; }

    public bool IsRuntimeMissing => !Runtime.IsAvailable;

    /// <summary>The role may open devices ("oadm.web-view:open": the relay acts with the stored login).</summary>
    public bool MayOpen => _ctx.Has(Oadm.Sdk.Plugins.PermissionKeys.Of(WebViewPluginInfo.PluginId, "open"));

    /// <summary>The page says why nothing opens (the runtime message wins).</summary>
    public bool ShowNotAllowed => !MayOpen && !IsRuntimeMissing;

    internal IDeviceWebAccess? Access => _ctx.DeviceWeb;

    /// <summary>The page select: the presets, Custom, and below a divider the saved paths.</summary>
    public ObservableCollection<WebPagePreset> Choices { get; }

    /// <summary>The role may save and remove paths.</summary>
    public bool MaySave => _ctx.Has(PermissionKeys.Of(WebViewPluginInfo.PluginId, WebViewPluginInfo.PathsPermission));

    /// <summary>Save sits next to the custom path field.</summary>
    public bool ShowSave => IsCustom && MaySave;

    /// <summary>The saved paths are read for the first time.</summary>
    [ObservableProperty]
    public partial bool IsLoadingPaths { get; private set; }

    /// <summary>Why Save is disabled; null when it is not.</summary>
    public string? SaveTip => FormError ?? (IsSaved(CustomPath.Trim()) ? WebViewTexts.AlreadySaved : null);

    /// <summary>The devices grouped by tag (the shared device tree).</summary>
    public DeviceTreeModel Tree { get; } = new();

    /// <summary>The tree as rows: group headers and the devices of expanded groups.</summary>
    public RangeObservableCollection<DeviceTreeRow> TreeRows => Tree.Rows;

    public ObservableCollection<WebTab> Tabs { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTabs), nameof(ShowNoTabs))]
    [NotifyCanExecuteChangedFor(nameof(ReloadCommand), nameof(GoBackCommand), nameof(CloseAllTabsCommand))]
    public partial WebTab? ActiveTab { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustom), nameof(ShowSave), nameof(SaveTip))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial WebPagePreset SelectedPreset { get; set; }

    public bool IsCustom => SelectedPreset.IsCustom;

    /// <summary>The path of Custom; used once it is valid (Enter or leaving the field opens it in the active tab).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveTip))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string CustomPath { get; set; } = string.Empty;

    public bool HasTabs => ActiveTab is not null;

    public bool ShowNoTabs => !HasTabs && Runtime.IsAvailable && MayOpen;

    public bool HasDevices => _ctx.Devices.Count > 0;

    /// <summary>The native browser of a tab goes back one page (the view owns the browsers).</summary>
    public event EventHandler<WebTab>? GoBackRequested;

    /// <summary>The page the next tab opens: the preset chosen last (Custom with its path).</summary>
    private string CurrentPath => SelectedPreset.IsCustom ? CustomPath.Trim() : SelectedPreset.Path;

    private bool CanUseCurrentPath => !SelectedPreset.IsCustom || IsDevicePath(CustomPath.Trim());

    /// <summary>Whether the path stays on the device (<see cref="Oadm.Sdk.Vapix.DevicePaths.IsOnDevice"/>).</summary>
    public static bool IsDevicePath(string path) => Oadm.Sdk.Vapix.DevicePaths.IsOnDevice(path);

    partial void OnSearchTextChanged(string value) => Rebuild();

    partial void OnActiveTabChanged(WebTab? oldValue, WebTab? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsActive = false;
        }

        if (newValue is not null)
        {
            newValue.IsActive = true;
            _applyingTab = true;
            try
            {
                if (newValue.Preset.IsCustom)
                {
                    CustomPath = newValue.Path;
                }

                SelectedPreset = newValue.Preset;
            }
            finally
            {
                _applyingTab = false;
            }
        }

        MarkTree();
    }

    partial void OnSelectedPresetChanged(WebPagePreset? oldValue, WebPagePreset newValue)
    {
        if (newValue is null || newValue.IsDivider)
        {
            // The divider can be reached with the arrow keys: step over it.
            SelectedPreset = oldValue is { IsSaved: true }
                ? WebPagePreset.All.First(p => p.IsCustom)
                : Choices.FirstOrDefault(p => p.IsSaved) ?? oldValue ?? WebPagePreset.All[0];
            return;
        }

        if (_applyingTab || newValue.IsCustom)
        {
            return;
        }

        OpenPathInActiveTab();
    }

    /// <summary>Opens the custom path in the active tab (Enter in the field, or leaving it).</summary>
    [RelayCommand]
    private void ApplyCustomPath()
    {
        if (SelectedPreset.IsCustom && CanUseCurrentPath && ActiveTab is { } tab && (tab.Path != CurrentPath || !tab.Preset.IsCustom))
        {
            OpenPathInActiveTab();
        }
    }

    protected override void OnValidationChanged()
    {
        SaveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SaveTip));
    }

    /// <summary>The error below the custom path field: the path, and for Save its length and the limit.</summary>
    private string? CustomPathProblem()
    {
        if (!IsCustom)
        {
            return null;
        }

        var path = CustomPath.Trim();
        if (!IsDevicePath(path))
        {
            return WebViewTexts.CustomPathInvalid;
        }

        if (!MaySave)
        {
            return null;
        }

        return WebViewRules.PathProblem(path) ?? (_full && !IsSaved(path) ? WebViewRules.Full : null);
    }

    private bool IsSaved(string path) => _saved.Any(p => p.Path == path);

    private bool CanSave() => ShowSave && IsFormValid && !IsSaved(CustomPath.Trim());

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync() => ChangeAsync(WebViewMethods.Save, PluginJson.Serialize(new SavePathRequest(CustomPath.Trim()), Json));

    [RelayCommand]
    private Task RemoveSavedAsync(WebPagePreset? entry) =>
        entry?.SavedId is { } id && MaySave
            ? ChangeAsync(WebViewMethods.Remove, PluginJson.Serialize(new RemovePathRequest(id), Json))
            : Task.CompletedTask;

    private async Task ChangeAsync(string method, string payload)
    {
        var problem = await GuardedRun.RunAsync(
            async () =>
            {
                var json = await _ctx.InvokeAsync(method, payload, _life.Token).ConfigureAwait(true);
                _changes++;
                ApplySaved(ListOf(json));
            },
            GuardedCancel.Ignore,
            _life.Token).ConfigureAwait(true);
        if (problem is not null)
        {
            await _ctx.ShowMessageAsync(WebViewPluginInfo.DisplayName, problem).ConfigureAwait(true);
        }
    }

    /// <summary>Reads the saved paths (others save and remove them too). A failed read keeps the list as it is.</summary>
    internal async Task LoadPathsAsync()
    {
        if (IsLoadingPaths)
        {
            return;
        }

        IsLoadingPaths = !_loaded;
        var changes = _changes;
        await GuardedRun.RunAsync(
            async () =>
            {
                var json = await _ctx.InvokeAsync(WebViewMethods.List, null, _life.Token).ConfigureAwait(true);
                if (changes == _changes) // a save or remove meanwhile answered with a newer list
                {
                    ApplySaved(ListOf(json));
                    _loaded = true;
                }
            },
            GuardedCancel.Ignore,
            _life.Token).ConfigureAwait(true);
        IsLoadingPaths = false;
    }

    private static SavedPathList ListOf(string? json) =>
        string.IsNullOrWhiteSpace(json) ? SavedPathList.Empty : PluginJson.Parse<SavedPathList>(json, Json);

    /// <summary>Changes only the entries below the presets that differ, so the select keeps its choice.</summary>
    private void ApplySaved(SavedPathList list)
    {
        _saved = list.Paths;
        _full = list.Full;
        ICommand? remove = MaySave ? RemoveSavedCommand : null;
        var entries = list.Paths
            .Select(p => new WebPagePreset(p.Path, p.Path) { Kind = WebPageKind.Saved, SavedId = p.Id, RemoveCommand = remove })
            .ToList();
        var custom = WebPagePreset.All.First(p => p.IsCustom);
        WebPagePreset Follow(WebPagePreset preset) =>
            preset.IsSaved ? entries.FirstOrDefault(e => e.SavedId == preset.SavedId) ?? custom : preset;

        foreach (var tab in Tabs)
        {
            tab.Preset = Follow(tab.Preset);
        }

        var selected = SelectedPreset;
        var next = Follow(selected);
        _applyingTab = true; // the same page as before: nothing to open
        try
        {
            if (!ReferenceEquals(next, selected) && !next.Equals(selected))
            {
                if (next.IsCustom)
                {
                    CustomPath = selected.Path;
                }

                SelectedPreset = custom; // a fixed entry while the saved ones change
            }

            List<WebPagePreset> wanted = entries.Count == 0 ? [] : [WebPagePreset.Divider, .. entries];
            var first = WebPagePreset.All.Count;
            for (var i = Choices.Count - 1; i >= first; i--)
            {
                if (!wanted.Contains(Choices[i]))
                {
                    Choices.RemoveAt(i);
                }
            }

            for (var i = 0; i < wanted.Count; i++)
            {
                if (first + i >= Choices.Count || !Choices[first + i].Equals(wanted[i]))
                {
                    Choices.Insert(first + i, wanted[i]);
                }
            }

            while (Choices.Count > first + wanted.Count)
            {
                Choices.RemoveAt(Choices.Count - 1);
            }

            if (next.IsSaved)
            {
                SelectedPreset = Choices.First(c => c.Equals(next));
            }
        }
        finally
        {
            _applyingTab = false;
        }

        Validation.Validate();
        SaveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SaveTip));
    }

    private void OpenPathInActiveTab()
    {
        if (ActiveTab is not { } tab || !CanUseCurrentPath)
        {
            return;
        }

        tab.Preset = SelectedPreset;
        tab.Path = CurrentPath;
        _ = tab.LoadAsync(tab.Device, _life.Token);
    }

    /// <summary>A click on a device: its tab to the front, or a new tab with the page chosen last.</summary>
    [RelayCommand]
    private void OpenDevice(DeviceTreeDevice? row)
    {
        if (row is null || !Runtime.IsAvailable || !MayOpen || _life.IsCancellationRequested)
        {
            return;
        }

        if (Tabs.FirstOrDefault(t => t.Device.Id == row.Device.Id) is { } open)
        {
            open.GroupKey = row.GroupKey;
            ActiveTab = open;
            return;
        }

        var tab = new WebTab(this, row.Device, row.GroupKey, CanUseCurrentPath ? SelectedPreset : WebPagePreset.All[0], CanUseCurrentPath ? CurrentPath : "/");
        Tabs.Add(tab);
        ActiveTab = tab;
        _ = tab.LoadAsync(row.Device, _life.Token);
    }

    /// <summary>
    /// The host asks to open a device (the address link or "Open web interface" of a device at a site on the Devices
    /// page): its tab, under its first tag (or "No tag").
    /// </summary>
    public void OpenDeviceById(string deviceId)
    {
        if (_ctx.Devices.FirstOrDefault(d => string.Equals(d.Id.ToString(), deviceId, StringComparison.OrdinalIgnoreCase)) is not { } device)
        {
            return;
        }

        var group = device.Tags.Count > 0 ? device.Tags.Order(StringComparer.OrdinalIgnoreCase).First() : string.Empty;
        OpenDevice(new DeviceTreeDevice(device, group));
    }

    private void OnOpenDeviceRequested(object? sender, string deviceId) => OpenDeviceById(deviceId);

    /// <summary>
    /// Another page asks for a page of a device (SDK 0.7.0, e.g. an application's own page from Applications): the device's
    /// tab, or a new one, on that path (its preset when one has the path, else Custom).
    /// </summary>
    public void OpenDevicePage(DevicePageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!DevicePageRequest.IsDevicePath(request.Path) || !Runtime.IsAvailable || !MayOpen || _life.IsCancellationRequested
            || _ctx.Devices.FirstOrDefault(d => d.Id == request.DeviceId) is not { } device)
        {
            return;
        }

        var preset = Choices.FirstOrDefault(p => !p.IsCustom && !p.IsDivider && string.Equals(p.Path, request.Path, StringComparison.Ordinal))
            ?? WebPagePreset.All.First(p => p.IsCustom);
        if (Tabs.FirstOrDefault(t => t.Device.Id == device.Id) is not { } tab)
        {
            var group = device.Tags.Count > 0 ? device.Tags.Order(StringComparer.OrdinalIgnoreCase).First() : string.Empty;
            tab = new WebTab(this, device, group, preset, request.Path);
            Tabs.Add(tab);
        }
        else
        {
            tab.Preset = preset;
            tab.Path = request.Path;
        }

        ActiveTab = tab;
        _applyingTab = true; // the select shows the page; the load below opens it once
        try
        {
            if (preset.IsCustom)
            {
                CustomPath = request.Path;
            }

            SelectedPreset = preset;
        }
        finally
        {
            _applyingTab = false;
        }

        _ = tab.LoadAsync(device, _life.Token);
    }

    private void OnOpenDevicePageRequested(object? sender, DevicePageRequest request) => OpenDevicePage(request);

    [RelayCommand]
    private void ToggleGroup(DeviceTreeGroup? group)
    {
        if (group is null)
        {
            return;
        }

        Tree.Toggle(group);
        MarkTree();
    }

    [RelayCommand(CanExecute = nameof(HasTabs))]
    private void Reload()
    {
        if (ActiveTab is { } tab)
        {
            _ = tab.LoadAsync(tab.Device, _life.Token);
        }
    }

    /// <summary>The classic browser Back of the active tab.</summary>
    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack()
    {
        if (ActiveTab is { } tab)
        {
            GoBackRequested?.Invoke(this, tab);
        }
    }

    private bool CanGoBack() => ActiveTab is { CanGoBack: true };

    /// <summary>The active tab's history changed (the view reports it).</summary>
    internal void RefreshGoBack() => GoBackCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(HasTabs))]
    private void CloseAllTabs()
    {
        foreach (var tab in Tabs.ToList())
        {
            CloseTab(tab);
        }
    }

    internal void CloseTab(WebTab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        _closed.Add(tab);
        tab.Dispose();
        Tabs.RemoveAt(index);
        if (ActiveTab == tab)
        {
            ActiveTab = Tabs.Count == 0 ? null : Tabs[Math.Min(index, Tabs.Count - 1)];
        }

        MarkTree();
    }

    internal bool IsClosed(WebTab tab) => _closed.Contains(tab);

    private void OnDevicesChanged(object? sender, EventArgs e)
    {
        // Devices removed from OADM close their tabs; changed ones keep theirs with the new address in the title.
        var byId = _ctx.Devices.ToDictionary(d => d.Id);
        foreach (var tab in Tabs.ToList())
        {
            if (byId.TryGetValue(tab.Device.Id, out var device))
            {
                tab.Update(device);
            }
            else
            {
                CloseTab(tab);
            }
        }

        Rebuild();
        OnPropertyChanged(nameof(HasDevices));
    }

    /// <summary>Builds the tree rows in one reset: O(devices x tags).</summary>
    private void Rebuild()
    {
        Tree.Rebuild(_ctx.Devices, SearchText);
        MarkTree();
    }

    /// <summary>Marks the rows of open devices and the active one (O(rows)).</summary>
    private void MarkTree()
    {
        var open = Tabs.Select(t => t.Device.Id).ToHashSet();
        var active = ActiveTab;
        foreach (var row in Tree.DeviceRows)
        {
            row.IsOpen = open.Contains(row.Device.Id);
            row.IsActive = active is not null && row.Device.Id == active.Device.Id && row.GroupKey == active.GroupKey;
        }
    }


    public void Dispose()
    {
        _ctx.DevicesChanged -= OnDevicesChanged;
        _ctx.OpenDeviceRequested -= OnOpenDeviceRequested;
        _ctx.OpenDevicePageRequested -= OnOpenDevicePageRequested;
        _life.Cancel();
        foreach (var tab in Tabs)
        {
            tab.Dispose();
        }

        Tabs.Clear();
    }
}
