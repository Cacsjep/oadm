using System.Text.Json;

using Oadm.Plugins.Shared;
using Oadm.Plugins.WebView.Tools;
using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.WebView;

/// <summary>
/// Core plugin "Web View": a rail page that opens the web interface of the managed devices in tabs. The requests of the
/// page go through the host's DeviceWebService, which adds the stored login on the server (passwords never reach the
/// client) and writes "Opened web interface" to the audit log. The server part keeps the saved paths of the page select:
/// shared by all users, each owned by the device group of the user who saved it (docs/spec/device-scope.md, Shared objects).
/// </summary>
public sealed class WebViewPlugin : ICorePlugin, IDisposable
{
    internal const string SettingsKey = "paths";

    private static readonly JsonSerializerOptions Json = PluginJson.CreateOptions();

    private readonly SemaphoreSlim _write = new(1, 1);
    private ICorePluginContext? _ctx;

    public string Id => WebViewPluginInfo.PluginId;

    public string DisplayName => WebViewPluginInfo.DisplayName;

    public string? IconKey => WebViewPluginInfo.IconKey;

    public CorePluginGroup Group => CorePluginGroup.Utilities;

    public IReadOnlyList<ITaskPlugin> TaskPlugins => [];

    /// <summary>
    /// Opening devices (DeviceWebService) is a right of its own and off for operators by default: the relay logs in with the
    /// stored device login, so whoever opens a device can change everything on it.
    /// </summary>
    public IReadOnlyList<PermissionDefinition> Permissions { get; } =
    [
        // The page is of no use without "open": off for operators by default as well.
        new(PermissionKeys.Show, "Show the page", "See the Web View page.") { OperatorDefault = false },
        new("open", "Open devices", "Open the web interface of devices in tabs, logged in with the stored login.") { OperatorDefault = false, FullDeviceControl = true },
        new(WebViewPluginInfo.PathsPermission, "Save paths", "Save and remove paths in the page list."),
    ];

    /// <summary>The tools (docs/spec/mcp.md "Plugins"): the saved paths, save one, remove one.</summary>
    public IReadOnlyList<PluginTool> Tools => WebViewTools.Set.Tools;

    /// <summary>A tool has the right of the page method it wraps.</summary>
    public string? RequiredPermission(string method) => WebViewTools.Set.RulesMethodOf(method) switch
    {
        WebViewMethods.List => PermissionKeys.Show,
        WebViewMethods.Save or WebViewMethods.Remove => WebViewPluginInfo.PathsPermission,
        _ => null,
    };

    /// <summary>Saving and removing a path; a tool's preview never (it writes nothing).</summary>
    public bool IsAudited(string method) =>
        !PluginTool.IsPreviewMethod(method) && WebViewTools.Set.RulesMethodOf(method) is WebViewMethods.Save or WebViewMethods.Remove;

    public Task StartAsync(ICorePluginContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>In-process calls without a user (the host itself, tests): every saved path, owned by all devices.</summary>
    public Task<string?> InvokeAsync(string method, string? payloadJson, CancellationToken ct) =>
        InvokeAsync(new ContextCall(Context), method, payloadJson, ct);

    /// <summary>
    /// The saved paths of the page select. No method reaches a device: the tabs go through the host's DeviceWebService,
    /// which takes the device from the user's view and ends a tab's requests when its device leaves that view.
    /// </summary>
    public async Task<string?> InvokeAsync(ICallContext caller, string method, string? payloadJson, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (WebViewTools.Set.Handles(method))
        {
            return await WebViewTools.Set.InvokeAsync(this, caller, method, payloadJson, ct).ConfigureAwait(false);
        }

        return method switch
        {
            WebViewMethods.List => PluginJson.Serialize(await ListAsync(caller, ct).ConfigureAwait(false), Json),
            WebViewMethods.Save => PluginJson.Serialize(await SaveAsync(caller, PluginJson.Parse<SavePathRequest>(payloadJson, Json).Path, ct).ConfigureAwait(false), Json),
            WebViewMethods.Remove => PluginJson.Serialize(await RemoveAsync(caller, PluginJson.Parse<RemovePathRequest>(payloadJson, Json).Id, ct).ConfigureAwait(false), Json),
            _ => throw new ArgumentException($"Unknown method '{method}'.", nameof(method)),
        };
    }

    public void Dispose() => _write.Dispose();

    /// <summary>The saved paths the caller's device group sees.</summary>
    internal async Task<SavedPathList> ListAsync(ICallContext caller, CancellationToken ct) =>
        ListOf(caller, await LoadAsync(ct).ConfigureAwait(false));

    /// <summary>
    /// Every check of a save, nothing stored (also the save tool's preview): the saved path the caller already sees with
    /// this path, else null.
    /// </summary>
    internal async Task<SavedPath?> CheckSaveAsync(ICallContext caller, string? path, CancellationToken ct) =>
        Check(caller, path, await LoadAsync(ct).ConfigureAwait(false)).Existing;

    /// <summary>Saves a path for the caller's device group. A path the caller already sees gets no second entry.</summary>
    internal async Task<SavedPathList> SaveAsync(ICallContext caller, string? path, CancellationToken ct)
    {
        await _write.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stored = await LoadAsync(ct).ConfigureAwait(false);
            var (clean, owner, existing) = Check(caller, path, stored);
            if (existing is null)
            {
                stored.Add(new StoredPath(Guid.NewGuid().ToString("N"), clean, owner));
                await StoreAsync(stored, ct).ConfigureAwait(false);
            }

            return ListOf(caller, stored);
        }
        finally
        {
            _write.Release();
        }
    }

    /// <summary>Removes a saved path the caller sees; one that is gone (or another group's) changes nothing.</summary>
    internal async Task<SavedPathList> RemoveAsync(ICallContext caller, string? id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        await _write.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stored = await LoadAsync(ct).ConfigureAwait(false);
            if (stored.RemoveAll(p => p.Id == id && OwnerScope.Sees(caller, p.Owner)) > 0)
            {
                await StoreAsync(stored, ct).ConfigureAwait(false);
            }

            return ListOf(caller, stored);
        }
        finally
        {
            _write.Release();
        }
    }

    private ICorePluginContext Context => _ctx ?? throw new InvalidOperationException("The Web View plugin is not running.");

    private (string Path, string Owner, SavedPath? Existing) Check(ICallContext caller, string? path, List<StoredPath> stored)
    {
        // Throws for a user without devices ("Your account has no devices.").
        var owner = OwnerScope.ForSave(Context, caller, null, isNew: true);
        var clean = path?.Trim() ?? string.Empty;
        if (WebViewRules.PathProblem(clean) is { } problem)
        {
            throw new ArgumentException(problem);
        }

        var existing = stored.FirstOrDefault(p => p.Path == clean && OwnerScope.Sees(caller, p.Owner));
        if (existing is null && stored.Count >= WebViewRules.MaxSavedPaths)
        {
            throw new InvalidOperationException(WebViewRules.Full);
        }

        return (clean, owner, existing is null ? null : new SavedPath(existing.Id, existing.Path));
    }

    private static SavedPathList ListOf(ICallContext caller, List<StoredPath> stored) =>
        new([.. stored.Where(p => OwnerScope.Sees(caller, p.Owner)).Select(p => new SavedPath(p.Id, p.Path))], stored.Count >= WebViewRules.MaxSavedPaths);

    private async Task<List<StoredPath>> LoadAsync(CancellationToken ct)
    {
        var json = await Context.Settings.GetAsync(SettingsKey, ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(json) ? [] : PluginJson.Parse<List<StoredPath>>(json, Json);
    }

    private Task StoreAsync(List<StoredPath> paths, CancellationToken ct) =>
        Context.Settings.SetAsync(SettingsKey, PluginJson.Serialize(paths, Json), ct);

    /// <summary>A saved path as stored: with the device scope of the user who saved it.</summary>
    private sealed record StoredPath(string Id, string Path, string? Owner);
}
