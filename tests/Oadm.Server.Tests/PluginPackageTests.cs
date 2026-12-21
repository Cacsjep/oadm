using Grpc.Core;

using Oadm.Core.Auth;
using Oadm.Core.Plugins;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;
using Oadm.Server.Plugins;
using Oadm.Server.Tests.Support;
using Oadm.Sdk.Testing;
using Oadm.Tests.Shared;

using Proto = Oadm.Contracts.V1;

namespace Oadm.Server.Tests;

/// <summary>Plugin packages turned on and off (Plugins page): the default of the manifest, live start / stop, menus, roles, audit, persistence.</summary>
public sealed class PluginPackageTests
{
    [Fact]
    public async Task APackageThatIsOffByDefaultStartsOnlyWhenAnAdministratorTurnsItOn()
    {
        await using var host = await TestServerHost.StartAsync();
        var core = new CountingCorePlugin("test.dashboard");
        var registry = host.Get<PluginRegistry>();
        registry.RegisterCorePlugin(core, new PluginOrigin("test.dashboard", "1.0.0", null) { DisplayName = "Dashboard", EnabledByDefault = false });
        registry.RegisterTaskPlugin(new MenuTask("test.restart"), new PluginOrigin("test.restart", "1.0.0", null) { DisplayName = "Restart" });
        registry.RegisterTaskPlugin(new MenuTask("test.overlays", TaskGroups.Overlays), new PluginOrigin("test.overlays", "1.0.0", null) { DisplayName = "Overlays" });
        await host.Get<PluginActivation>().LoadAsync(CancellationToken.None);
        await host.Get<CorePluginHost>().StartAllAsync(CancellationToken.None);

        Assert.Equal(0, core.Starts);
        Assert.Empty((await host.Plugins.ListCorePluginsAsync(new Proto.Empty())).Plugins);
        var packages = (await host.Plugins.ListPackagesAsync(new Proto.Empty())).Packages;
        var dashboard = packages.Single(p => p.Id == "test.dashboard");
        Assert.Equal(("Dashboard", false, false, true), (dashboard.DisplayName, dashboard.Enabled, dashboard.EnabledByDefault, dashboard.HasPage));
        Assert.Equal(1, packages.Single(p => p.Id == "test.restart").MenuTaskCount);
        Assert.Equal("Extensions", packages.Single(p => p.Id == "test.restart").Group); // no core plugin: Extensions, like the rail
        Assert.Equal("Maintenance", packages.Single(p => p.Id == "test.overlays").Group); // tasks of the Overlays menu: Maintenance
        var invoke = new Proto.InvokeRequest { PluginId = "test.dashboard", Method = "ping" };
        var off = await Assert.ThrowsAsync<RpcException>(async () => await host.Plugins.InvokeAsync(invoke));
        Assert.Equal((StatusCode.FailedPrecondition, "The Dashboard plugin is turned off."), (off.StatusCode, off.Status.Detail));

        // Operators see the list but cannot change it.
        var op = new Proto.PluginService.PluginServiceClient(await host.InvokerForUserAsync("operator1", UserRole.Operator));
        Assert.Equal(3, (await op.ListPackagesAsync(new Proto.Empty())).Packages.Count);
        var denied = await Assert.ThrowsAsync<RpcException>(async () => await op.SetPackageEnabledAsync(new Proto.SetPackageEnabledRequest { Id = "test.dashboard", Enabled = true }));
        Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);

        var reply = await host.Plugins.SetPackageEnabledAsync(new Proto.SetPackageEnabledRequest { Id = "test.dashboard", Enabled = true });
        Assert.True(reply.Packages.Single(p => p.Id == "test.dashboard").Enabled);
        Assert.Equal(1, core.Starts);
        Assert.Equal("test.dashboard", Assert.Single((await host.Plugins.ListCorePluginsAsync(new Proto.Empty())).Plugins).Id);
        Assert.Equal("pong", (await host.Plugins.InvokeAsync(invoke)).PayloadJson);

        var unknown = await Assert.ThrowsAsync<RpcException>(async () => await host.Plugins.SetPackageEnabledAsync(new Proto.SetPackageEnabledRequest { Id = "nope", Enabled = true }));
        Assert.Equal(StatusCode.NotFound, unknown.StatusCode);

        var audit = (await host.Audit.ListAsync(new Proto.ListAuditRequest())).Entries.Single(e => e.Action == AuditActions.PluginTurnedOn);
        Assert.Equal("Dashboard", audit.Target);

        // The choice is stored: a restart (a new registry state from the setting) keeps it on.
        registry.ApplyEnabledStates(new Dictionary<string, bool>());
        Assert.False(registry.IsEnabled("test.dashboard"));
        await host.Get<PluginActivation>().LoadAsync(CancellationToken.None);
        Assert.True(registry.IsEnabled("test.dashboard"));
    }

    [Fact]
    public async Task APackageReportsTheRailGroupOfItsCorePlugin()
    {
        await using var host = await TestServerHost.StartAsync();
        var registry = host.Get<PluginRegistry>();
        registry.RegisterCorePlugin(new CountingCorePlugin("test.ntp") { Group = CorePluginGroup.Servers }, new PluginOrigin("test.ntp", "1.0.0", null) { DisplayName = "NTP" });
        registry.RegisterCorePlugin(new CountingCorePlugin("test.monitor") { Group = CorePluginGroup.Monitoring }, new PluginOrigin("test.monitor", "1.0.0", null) { DisplayName = "Monitor" });

        var packages = (await host.Plugins.ListPackagesAsync(new Proto.Empty())).Packages;

        Assert.Equal("Servers", packages.Single(p => p.Id == "test.ntp").Group);
        Assert.Equal("Monitoring", packages.Single(p => p.Id == "test.monitor").Group);
    }

    [Fact]
    public async Task TurningAPackageOffStopsItsCorePluginAndRemovesItsTasksFromTheMenus()
    {
        await using var host = await TestServerHost.StartAsync();
        var core = new CountingCorePlugin("test.pki", new MenuTask("test.pki.deploy"));
        host.Get<PluginRegistry>().RegisterCorePlugin(core, new PluginOrigin("test.pki", "1.0.0", null) { DisplayName = "PKI" });
        await host.Get<CorePluginHost>().StartAllAsync(CancellationToken.None);
        Assert.Contains((await host.Tasks.ListTaskPluginsAsync(new Proto.ListTaskPluginsRequest())).Plugins, p => p.Id == "test.pki.deploy");

        await host.Plugins.SetPackageEnabledAsync(new Proto.SetPackageEnabledRequest { Id = "test.pki", Enabled = false });

        Assert.Equal(1, core.Stops);
        Assert.DoesNotContain((await host.Tasks.ListTaskPluginsAsync(new Proto.ListTaskPluginsRequest())).Plugins, p => p.Id == "test.pki.deploy");
        Assert.Empty((await host.Plugins.ListCorePluginsAsync(new Proto.Empty())).Plugins);
        Assert.Contains((await host.Audit.ListAsync(new Proto.ListAuditRequest())).Entries, e => e.Action == AuditActions.PluginTurnedOff && e.Target == "PKI");

        await host.Plugins.SetPackageEnabledAsync(new Proto.SetPackageEnabledRequest { Id = "test.pki", Enabled = true });
        Assert.Equal(2, core.Starts);
        Assert.Contains((await host.Tasks.ListTaskPluginsAsync(new Proto.ListTaskPluginsRequest())).Plugins, p => p.Id == "test.pki.deploy");
    }

    [Fact]
    public async Task APackageThatIsAlwaysOnCannotBeTurnedOffAndIgnoresAStoredChoice()
    {
        await using var host = await TestServerHost.StartAsync();
        var core = new CountingCorePlugin("test.pki", new MenuTask("test.pki.deploy"));
        var registry = host.Get<PluginRegistry>();
        registry.RegisterCorePlugin(core, new PluginOrigin("test.pki", "1.0.0", null)
        {
            DisplayName = "PKI",
            AlwaysOn = true,
            Description = "Issues device certificates.",
        });

        // A choice stored before the package became always on (or edited by hand) is ignored.
        registry.ApplyEnabledStates(new Dictionary<string, bool> { ["test.pki"] = false });
        await host.Get<CorePluginHost>().StartAllAsync(CancellationToken.None);
        Assert.Equal(1, core.Starts);
        Assert.True(registry.IsEnabled("test.pki"));

        var package = (await host.Plugins.ListPackagesAsync(new Proto.Empty())).Packages.Single(p => p.Id == "test.pki");
        Assert.Equal((true, true, "Issues device certificates."), (package.Enabled, package.AlwaysOn, package.Description));

        var refused = await Assert.ThrowsAsync<RpcException>(async () =>
            await host.Plugins.SetPackageEnabledAsync(new Proto.SetPackageEnabledRequest { Id = "test.pki", Enabled = false }));
        Assert.Equal((StatusCode.FailedPrecondition, "PKI is always on."), (refused.StatusCode, refused.Status.Detail));
        Assert.Equal(0, core.Stops);
        Assert.Contains((await host.Tasks.ListTaskPluginsAsync(new Proto.ListTaskPluginsRequest())).Plugins, p => p.Id == "test.pki.deploy");
        Assert.DoesNotContain((await host.Audit.ListAsync(new Proto.ListAuditRequest())).Entries, e => e.Action == AuditActions.PluginTurnedOff);
    }

    [Fact]
    public async Task ACallCancelledDuringTheChangeStillStoresItAndStartsThePlugin()
    {
        await using var host = await TestServerHost.StartAsync();
        using var cts = new CancellationTokenSource();
        var core = new CountingCorePlugin("test.dashboard") { OnStart = ct => { cts.Cancel(); ct.ThrowIfCancellationRequested(); } };
        var registry = host.Get<PluginRegistry>();
        registry.RegisterCorePlugin(core, new PluginOrigin("test.dashboard", "1.0.0", null) { DisplayName = "Dashboard", EnabledByDefault = false });
        var activation = host.Get<PluginActivation>();
        await activation.LoadAsync(CancellationToken.None);

        // The caller goes away while the plugin starts: the change still completes everywhere.
        var state = await activation.SetEnabledAsync("test.dashboard", true, cts.Token);

        Assert.True(state.Enabled);
        Assert.Equal(1, core.Starts);
        Assert.Equal("test.dashboard", Assert.Single((await host.Plugins.ListCorePluginsAsync(new Proto.Empty())).Plugins).Id);
        Assert.Equal("pong", (await host.Plugins.InvokeAsync(new Proto.InvokeRequest { PluginId = "test.dashboard", Method = "ping" })).PayloadJson);
        registry.ApplyEnabledStates(new Dictionary<string, bool>());
        await activation.LoadAsync(CancellationToken.None);
        Assert.True(registry.IsEnabled("test.dashboard"));

        // A call cancelled before it got its turn changes nothing.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => activation.SetEnabledAsync("test.dashboard", false, cts.Token));
        Assert.True(registry.IsEnabled("test.dashboard"));
        Assert.Equal(0, core.Stops);
    }

    [Fact]
    public async Task TheFirstStartTakesTheChoiceOfTheEstPluginOverForItsServer()
    {
        // docs/spec/pki.md "One plugin": the 4.1 choice of oadm.est becomes the server's own Turn on choice.
        await using var host = await TestServerHost.StartAsync();
        var settings = host.Get<Oadm.Core.Settings.ServerSettingsStore>();
        await settings.SetJsonAsync(PluginActivation.SettingKey, """{"oadm.est":true,"test.dashboard":true}""", CancellationToken.None);
        var core = new CountingCorePlugin("test.dashboard");
        var registry = host.Get<PluginRegistry>();
        registry.RegisterCorePlugin(core, new PluginOrigin("test.dashboard", "1.0.0", null) { DisplayName = "Dashboard", EnabledByDefault = false });

        await host.Get<PluginActivation>().LoadAsync(CancellationToken.None);
        await host.Get<PluginActivation>().LoadAsync(CancellationToken.None); // every later start: nothing more happens

        Assert.Equal("true", await settings.GetJsonAsync("Plugin:oadm.est:" + MergedPlugins.ServerOnSetting, CancellationToken.None));
        Assert.Null(await settings.GetJsonAsync("Plugin:oadm.radius:" + MergedPlugins.ServerOnSetting, CancellationToken.None));
        Assert.Equal("""{"test.dashboard":true}""", await settings.GetJsonAsync(PluginActivation.SettingKey, CancellationToken.None));
        Assert.True(registry.IsEnabled("test.dashboard")); // the other choices apply as before
    }

    [Theory]
    [InlineData(true, null, true)] // an update never stops a DHCP server that runs by the earlier default
    [InlineData(true, """{"oadm.dhcp-server":false}""", false)] // turned off by the administrator: stays off
    [InlineData(false, null, false)] // a new installation
    public async Task OnlyANewServerStartsWithoutThePluginsThatWereOnByDefault(bool existing, string? stored, bool dhcpOn)
    {
        await using var host = await TestServerHost.StartAsync();
        var registry = host.Get<PluginRegistry>();
        foreach (var id in new[] { "oadm.dhcp-server", "oadm.ntp-server" })
        {
            registry.RegisterCorePlugin(new CountingCorePlugin(id), new PluginOrigin(id, "1.0.0", null) { EnabledByDefault = false });
        }

        var settings = host.Get<Oadm.Core.Settings.ServerSettingsStore>();
        await settings.ResetAsync(PluginActivation.DefaultsKeptKey, CancellationToken.None); // the start of the test host set it
        if (stored is not null)
        {
            await settings.SetJsonAsync(PluginActivation.SettingKey, stored, CancellationToken.None);
        }

        var activation = host.Get<PluginActivation>();
        await activation.KeepEarlierDefaultsAsync(existing, CancellationToken.None);
        await activation.KeepEarlierDefaultsAsync(true, CancellationToken.None); // the next start has users: once per server
        await activation.LoadAsync(CancellationToken.None);

        Assert.Equal((dhcpOn, existing), (registry.IsEnabled("oadm.dhcp-server"), registry.IsEnabled("oadm.ntp-server")));
    }

    [Fact]
    public void TheBundledManifestsTurnTheHardeningScanAndTheImageHealthDashboardOffByDefault()
    {
        var root = TestRepository.Root;
        var manifests = Directory.GetFiles(Path.Combine(root, "plugins"), PluginLoader.ManifestFileName, SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(PluginLoader.ReadManifest)
            .ToList();
        Assert.NotEmpty(manifests);
        Assert.Equal(["oadm.action-rules", "oadm.app-management", "oadm.dashboards", "oadm.device-triggers", "oadm.dhcp-server", "oadm.edge-recording-export", "oadm.edge-storage", "oadm.hardening-scan", "oadm.image-health", "oadm.io-monitor", "oadm.license-plates", "oadm.live-view", "oadm.load-test", "oadm.metadata-monitor", "oadm.ntp-server", "oadm.ocr", "oadm.overlays", "oadm.snapshot-report", "oadm.vision", "oadm.vpn-fleet"], manifests.Where(m => !m.EnabledByDefault).Select(m => m.Id).Order());

        // Core functionality is always on; every bundled plugin has a description.
        Assert.Equal(
            ["oadm.acap", "oadm.autofocus", "oadm.datetime", "oadm.device-config", "oadm.firmware", "oadm.modbus", "oadm.mqtt", "oadm.network", "oadm.notifications", "oadm.opcua", "oadm.outputs", "oadm.pki", "oadm.provisioning", "oadm.restart", "oadm.schedules", "oadm.system-report", "oadm.users"],
            manifests.Where(m => m.AlwaysOn).Select(m => m.Id).Order());
        Assert.All(manifests, m => Assert.False(string.IsNullOrWhiteSpace(m.Description), m.Id));

        // Every bundled plugin is free (OADM PRO was removed in 5.5): no description names it. The EST and 802.1X servers are
        // parts of PKI (docs/spec/pki.md "One plugin").
        Assert.All(manifests, m => Assert.DoesNotContain("OADM PRO", m.Description, StringComparison.Ordinal));
        Assert.DoesNotContain(manifests, m => m.Id is "oadm.est" or "oadm.radius");
    }

    private sealed class CountingCorePlugin(string id, params ITaskPlugin[] tasks) : ICorePlugin
    {
        public int Starts;

        public int Stops;

        /// <summary>Runs inside <see cref="StartAsync"/> with its token.</summary>
        public Action<CancellationToken>? OnStart { get; init; }

        public string Id => id;

        public CorePluginGroup Group { get; init; } = CorePluginGroup.Extensions;

        public string DisplayName => id;

        public string? IconKey => null;

        public IReadOnlyList<ITaskPlugin> TaskPlugins => tasks;

        public Task StartAsync(ICorePluginContext ctx, CancellationToken ct)
        {
            OnStart?.Invoke(ct);
            Starts++;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct)
        {
            Stops++;
            return Task.CompletedTask;
        }

        public Task<string?> InvokeAsync(string method, string? payloadJson, CancellationToken ct) => Task.FromResult<string?>("pong");
    }

    private sealed class MenuTask(string id, string group = TaskGroups.General) : ITaskPlugin
    {
        public string Id => id;

        public string Group => group;

        public string DisplayName => id;

        public string? IconKey => null;

        public bool ShowInToolbar => false;

        public bool RequiresDialog => false;

        public bool CanRun(IDeviceInfo device) => true;

        public Task ExecuteAsync(ITaskExecutionContext ctx, IDeviceInfo device, string? payloadJson, CancellationToken ct) => Task.CompletedTask;
    }
}
