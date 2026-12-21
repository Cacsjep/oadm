using System.Text.Json;

using Microsoft.Extensions.Logging;

using Oadm.Core.Plugins;
using Oadm.Core.Settings;

namespace Oadm.Server.Plugins;

/// <summary>
/// Which plugin packages are on (Settings page, Plugins). The administrator's choices are stored in the server
/// setting <see cref="SettingKey"/> (JSON object package id -> on); packages without a choice use their manifest's
/// <c>enabledByDefault</c> (the Hardening scan is off by default). A change applies at once: the core plugins of a
/// package that was turned off stop, its tasks leave the context menu, and turning it on starts them again.
/// A package added while the server runs (an add-on installed, <see cref="FollowAddedPackages"/>) is followed the same
/// way: its permissions join the roles, its license is checked and its core plugins start if it is on.
/// </summary>
public sealed partial class PluginActivation(
    PluginRegistry registry,
    CorePluginHost host,
    ServerSettingsStore settings,
    ILogger<PluginActivation> logger,
    Core.Auth.RoleStore roles,
    PluginLicenses licenses) : IDisposable
{
    public const string SettingKey = "Plugins.Enabled";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _followSync = new();
    private bool _following;
    private Task _lastFollow = Task.CompletedTask;

    /// <summary>
    /// The follow of the packages added so far (<see cref="FollowAddedPackages"/>): completes once the roles, the license
    /// and the core plugins of the last added package follow it. Never faults (a failure is logged).
    /// </summary>
    public Task AddedPackagesFollowed
    {
        get
        {
            lock (_followSync)
            {
                return _lastFollow;
            }
        }
    }

    /// <summary>
    /// From now on a package added to the registry while the server runs (<see cref="PluginRegistry.PackageAdded"/>) is
    /// followed like Turn on: the roles take its permissions (<see cref="Core.Auth.RoleStore.SyncCatalogAsync"/>, the
    /// defaults of a new permission once), its license and trial are checked, and its core plugins start when it is on
    /// (an add-on is off). The catalogues of events, actions and compliance types follow the registry's
    /// <see cref="PluginRegistry.EnabledChanged"/> by themselves. Once per server (server start); later calls do nothing.
    /// </summary>
    public void FollowAddedPackages()
    {
        lock (_followSync)
        {
            if (_following)
            {
                return;
            }

            _following = true;
        }

        registry.PackageAdded += (_, e) =>
        {
            lock (_followSync)
            {
                _lastFollow = FollowAsync(e.PackageId);
            }
        };
    }

    private async Task FollowAsync(string packageId)
    {
        var entered = false;
        try
        {
            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            entered = true;
            using (Core.Auth.CallerContext.Suppress())
            {
                await licenses.PackageAddedAsync(packageId, CancellationToken.None).ConfigureAwait(false);
                await roles.SyncCatalogAsync(Core.Auth.PermissionCatalog.Build(registry), CancellationToken.None).ConfigureAwait(false);
                await host.SyncEnabledAsync(CancellationToken.None).ConfigureAwait(false);
            }

            LogAdded(logger, packageId, registry.IsEnabled(packageId) ? "on" : "off");
        }
        catch (ObjectDisposedException)
        {
            LogAddStopped(logger, packageId); // the server stops: the next start reads the package like any other
        }
#pragma warning disable CA1031 // A failed follow is logged; the next start reads the package like any other.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogAddFailed(logger, ex, packageId);
        }
        finally
        {
            if (entered)
            {
                ReleaseQuietly();
            }
        }
    }

    /// <summary>Releases the gate, which a stopping server may have disposed already.</summary>
    private void ReleaseQuietly()
    {
        try
        {
            _gate.Release();
        }
        catch (ObjectDisposedException)
        {
            // The server stops.
        }
    }

    /// <summary>Set once <see cref="KeepEarlierDefaultsAsync"/> ran (a new server: nothing to keep).</summary>
    public const string DefaultsKeptKey = "Plugins.DefaultsKept";

    /// <summary>On by default up to 5.5.2, off on a new server since.</summary>
    private static readonly string[] EarlierOnByDefault = ["oadm.dhcp-server", "oadm.ntp-server", "oadm.overlays"];

    /// <summary>
    /// Once per server, before <see cref="LoadAsync"/>: a server from before a default changed to off keeps those plugins as
    /// they were (a DHCP server that runs must not stop with an update): without a choice, On is stored as the choice.
    /// </summary>
    /// <param name="existingServer">The server had users before this start; false: a new installation, the new defaults hold.</param>
    public async Task KeepEarlierDefaultsAsync(bool existingServer, CancellationToken ct)
    {
        if (await settings.GetJsonAsync(DefaultsKeptKey, ct).ConfigureAwait(false) is not null)
        {
            return;
        }

        if (existingServer)
        {
            Dictionary<string, bool> states = new(StringComparer.OrdinalIgnoreCase);
            if (await settings.GetJsonAsync(SettingKey, ct).ConfigureAwait(false) is { Length: > 0 } json)
            {
                try
                {
                    states = new(JsonSerializer.Deserialize<Dictionary<string, bool>>(json) ?? [], StringComparer.OrdinalIgnoreCase);
                }
                catch (JsonException ex)
                {
                    LogUnreadable(logger, ex);
                }
            }

            foreach (var id in EarlierOnByDefault)
            {
                states.TryAdd(id, true);
            }

            await settings.SetJsonAsync(SettingKey, JsonSerializer.Serialize(states), ct).ConfigureAwait(false);
        }

        await settings.SetJsonAsync(DefaultsKeptKey, "true", ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the stored choices to the registry (server start, before the core plugins start). The choices of packages
    /// merged into PKI are taken over first (<see cref="MergedPlugins.TakeOverAsync"/>).
    /// </summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        // OADM 4.1 had the EST and 802.1X servers as packages of their own: their choices become the servers' own (once).
        await MergedPlugins.TakeOverAsync(settings, SettingKey, logger, ct).ConfigureAwait(false);
        var json = await settings.GetJsonAsync(SettingKey, ct).ConfigureAwait(false);
        Dictionary<string, bool>? states = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                states = JsonSerializer.Deserialize<Dictionary<string, bool>>(json);
            }
            catch (JsonException ex)
            {
                LogUnreadable(logger, ex);
            }
        }

        registry.ApplyEnabledStates(states ?? []);
        foreach (var package in registry.Packages.Where(p => !p.Enabled))
        {
            LogOff(logger, package.Id);
        }
    }

    /// <summary>
    /// Turns a package on or off, stores the choice and starts or stops its core plugins.
    /// Throws <see cref="KeyNotFoundException"/> for an unknown package, <see cref="InvalidOperationException"/> for one
    /// that is always on. <paramref name="ct"/> only covers the wait for an earlier change: once the registry has the new
    /// state, storing it and starting or stopping the core plugins run to the end, so a cancelled call never leaves the
    /// registry, the stored choice and the running plugins disagreeing. A choice that cannot be stored is undone.
    /// </summary>
    public async Task<PluginPackageState> SetEnabledAsync(string packageId, bool enabled, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        if (!registry.HasPackage(packageId))
        {
            throw new KeyNotFoundException($"Unknown plugin '{packageId}'.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var before = registry.ChoiceOf(packageId); // the stored choice
            var states = registry.SetEnabled(packageId, enabled);
            try
            {
                await settings.SetJsonAsync(SettingKey, JsonSerializer.Serialize(states), CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                registry.RestoreChoice(packageId, before);
                throw;
            }

            using (Core.Auth.CallerContext.Suppress())
            {
                // The background boundary: the started plugins' timers and loops never keep the administrator's caller.
                await host.SyncEnabledAsync(CancellationToken.None).ConfigureAwait(false);
            }

            LogChanged(logger, packageId, enabled ? "on" : "off");
        }
        finally
        {
            _gate.Release();
        }

        return registry.Packages.First(p => string.Equals(p.Id, packageId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Stores Off for a package that is not loaded (an optional plugin removed while it failed to load).</summary>
    public async Task StoreOffAsync(string packageId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var before = registry.ChoiceOf(packageId);
            var states = registry.SetEnabled(packageId, false);
            try
            {
                await settings.SetJsonAsync(SettingKey, JsonSerializer.Serialize(states), CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                registry.RestoreChoice(packageId, before);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Plugin {PackageId} was added while the server runs and is {State}")]
    private static partial void LogAdded(ILogger logger, string packageId, string state);

    [LoggerMessage(Level = LogLevel.Information, Message = "The added plugin {PackageId} is followed at the next start: the server stops")]
    private static partial void LogAddStopped(ILogger logger, string packageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The added plugin {PackageId} could not be followed; it is read again at the next start")]
    private static partial void LogAddFailed(ILogger logger, Exception ex, string packageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored plugin states cannot be read; every plugin uses its default")]
    private static partial void LogUnreadable(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Plugin {PackageId} is turned off")]
    private static partial void LogOff(ILogger logger, string packageId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Plugin {PackageId} turned {State}")]
    private static partial void LogChanged(ILogger logger, string packageId, string state);
}
