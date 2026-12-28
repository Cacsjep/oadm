using System.Collections.Concurrent;

using Oadm.Core.Auth;
using Oadm.Core.MyAxis;
using Oadm.Core.Persistence;
using Oadm.Core.Plugins;
using Oadm.Core.Tasks;
using Oadm.Core.Tests.DeviceGroups;
using Oadm.Core.Tests.Tasks;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Tasks;
using Oadm.Sdk.Testing;

namespace Oadm.Core.Tests.Plugins;

/// <summary>
/// <see cref="ICallContext.AxisLoans"/>, <see cref="ICallContext.AxisDeveloperMode"/> and
/// <see cref="ITaskExecutionContext.AxisDeveloperMode"/> (docs/spec/development-center.md rule 2): only bundled packages get
/// them, with the caller's own sign-in (page calls, <see cref="IUserCalls"/>, tasks a user started); never other packages,
/// access keys or tasks the system started.
/// </summary>
public sealed class AxisServicesGateTests : DeviceGroupTestBase
{
    private readonly PluginRegistry _registry = new();
    private readonly FakeVapixClientFactory _vapix = new();
    private readonly RecordingSource _source = new();

    private TaskEngine Engine() =>
        new(Db.Get<EfTaskStore>(), _registry, Devices, _vapix, options: new TaskEngineOptions { AxisServices = _source }) { Views = Views };

    private async Task<(CorePluginHost Host, CallPlugin Plugin)> StartAsync(TaskEngine engine, string id, bool bundled)
    {
        var plugin = new CallPlugin(id);
        Assert.True(_registry.RegisterCorePlugin(plugin, new PluginOrigin(id, "1.0.0", "/plugins/" + id) { MinSdkVersion = SdkInfo.Version, Bundled = bundled }));
        var host = new CorePluginHost(_registry, Devices, _vapix, engine, new InMemoryPluginSettingsProvider())
        {
            AxisServices = _source,
            UserCallers = new StoredUserCallers(Users, Db.Get<RoleStore>(), Views, new AccessEpochs()),
        };
        await host.StartAllAsync(Ct);
        return (host, plugin);
    }

    private async Task<PluginCaller> CallerAsync(UserRecord user, bool accessKey = false)
    {
        var caller = CallerOf(user) with { IsAccessKey = accessKey };
        return new PluginCaller(caller, await Views.ForAsync(caller, Ct));
    }

    [Fact]
    public async Task ABundledPackagesCallGetsTheCallersLoansAndDeveloperMode()
    {
        await using var engine = Engine();
        var (host, plugin) = await StartAsync(engine, "test.dev", bundled: true);
        await using var running = host;
        var anna = await Users.AddAsync("anna", "pw", BuiltInRoles.OperatorId, DeviceScope.All, Ct);

        await host.InvokeAsync(await CallerAsync(anna), "test.dev", "read", null, Ct);

        var call = Assert.Single(plugin.Calls);
        Assert.Same(_source.Loans, call.AxisLoans);
        Assert.Same(_source.DeveloperMode, call.AxisDeveloperMode);
        Assert.Equal([(anna.Id, "anna", "local")], _source.Asked);
    }

    [Fact]
    public async Task AnotherPackageAndAnAccessKeyGetNone()
    {
        await using var engine = Engine();
        var (host, plugin) = await StartAsync(engine, "test.other", bundled: false);
        await using var running = host;
        var anna = await Users.AddAsync("anna", "pw", BuiltInRoles.OperatorId, DeviceScope.All, Ct);

        await host.InvokeAsync(await CallerAsync(anna), "test.other", "read", null, Ct);

        var call = Assert.Single(plugin.Calls);
        Assert.Null(call.AxisLoans);
        Assert.Null(call.AxisDeveloperMode);

        var registry = new PluginRegistry();
        var bundled = new CallPlugin("test.bundled");
        Assert.True(registry.RegisterCorePlugin(bundled, new PluginOrigin("test.bundled", "1.0.0", null) { MinSdkVersion = SdkInfo.Version, Bundled = true }));
        await using var keyHost = new CorePluginHost(registry, Devices, _vapix, engine, new InMemoryPluginSettingsProvider()) { AxisServices = _source };
        await keyHost.StartAllAsync(Ct);
        await keyHost.InvokeAsync(await CallerAsync(anna, accessKey: true), "test.bundled", "read", null, Ct);
        Assert.Null(Assert.Single(bundled.Calls).AxisLoans); // an access key has no MyAxis sign-in
        Assert.Empty(_source.Asked);
    }

    [Fact]
    public async Task OnlyABundledPackageRemovesDevices()
    {
        await using var engine = Engine();
        var adder = new RemovingAutoAdd();
        foreach (var (id, bundled) in new[] { ("test.loans", true), ("test.foreign", false) })
        {
            Assert.True(_registry.RegisterCorePlugin(new CallPlugin(id), new PluginOrigin(id, "1.0.0", "/plugins/" + id) { MinSdkVersion = SdkInfo.Version, Bundled = bundled }));
        }

        await using var host = new CorePluginHost(_registry, Devices, _vapix, engine, new InMemoryPluginSettingsProvider(), autoAdd: adder);
        await host.StartAllAsync(Ct);
        var device = Guid.NewGuid();

        Assert.True(_registry.TryGetCorePlugin("test.loans", out var loans));
        Assert.True(_registry.TryGetCorePlugin("test.foreign", out var foreign));
        Assert.True(await ((CallPlugin)loans!.Plugin).Context!.AutoAdd!.RemoveAsync(device, "Virtual Loan", Ct));
        await Assert.ThrowsAsync<NotSupportedException>(() => ((CallPlugin)foreign!.Plugin).Context!.AutoAdd!.RemoveAsync(device, "x", Ct));
        Assert.Equal([device], adder.Removed);

        // A saved credential as a camera user: the same gate.
        var credential = Guid.NewGuid();
        await ((CallPlugin)loans.Plugin).Context!.AutoAdd!.AddUserFromCredentialAsync(device, credential, "viewer", false, "Provisioning", Ct);
        await Assert.ThrowsAsync<NotSupportedException>(() => ((CallPlugin)foreign.Plugin).Context!.AutoAdd!.AddUserFromCredentialAsync(device, credential, "viewer", false, "x", Ct));
        Assert.Equal([credential], adder.Users);
    }

    private sealed class RemovingAutoAdd : Oadm.Sdk.Devices.IDeviceAutoAdd
    {
        public List<Guid> Removed { get; } = [];

        public List<Guid> Users { get; } = [];

        public Task<IReadOnlyList<Guid>> AddUserFromCredentialAsync(Guid deviceId, Guid credentialId, string role, bool ptz, string owner, CancellationToken ct)
        {
            Users.Add(credentialId);
            return Task.FromResult<IReadOnlyList<Guid>>([]);
        }

        public Task<Oadm.Sdk.Devices.DeviceAutoAddOutcome> AddAsync(string address, string expectedSerial, string source, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<Oadm.Sdk.Devices.DeviceFollowResult> FollowAsync(string serial, string address, string source, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> RemoveAsync(Guid deviceId, string source, CancellationToken ct)
        {
            Removed.Add(deviceId);
            return Task.FromResult(true);
        }
    }

    [Fact]
    public async Task AStoredUsersCallOfABundledPackageGetsThem()
    {
        await using var engine = Engine();
        var (host, plugin) = await StartAsync(engine, "test.dev", bundled: true);
        await using var running = host;
        var ben = await Users.AddAsync("ben", "pw", BuiltInRoles.OperatorId, DeviceScope.All, Ct);

        var call = await plugin.Context!.UserCalls!.ForUserAsync("ben", Ct);

        Assert.Same(_source.Loans, call!.AxisLoans);
        Assert.Same(_source.DeveloperMode, call.AxisDeveloperMode);
        Assert.Equal([(ben.Id, "ben", string.Empty)], _source.Asked);
    }

    [Fact]
    public async Task OnlyATaskOfABundledPluginThatAUserStartedGetsDeveloperMode()
    {
        var device = await AddDeviceAsync("ACCC8E000001");
        var seen = new ConcurrentDictionary<string, IAxisDeveloperMode?>();
        foreach (var (id, bundled) in new[] { ("t.bundled", true), ("t.other", false) })
        {
            Assert.True(_registry.RegisterTaskPlugin(
                new DelegateTaskPlugin(id, (task, _, _) =>
                {
                    seen[id + (task.Caller is null ? "/system" : "/user")] = task.AxisDeveloperMode;
                    return Task.CompletedTask;
                }),
                new PluginOrigin("test." + id, "1.0.0", null) { MinSdkVersion = SdkInfo.Version, Bundled = bundled }));
        }

        await using var engine = Engine();
        var anna = await Users.AddAsync("anna", "pw", BuiltInRoles.OperatorId, DeviceScope.All, Ct);
        var caller = CallerOf(anna);
        foreach (var id in new[] { "t.bundled", "t.other" })
        {
            var ids = await engine.RunAsync(id, await (await Views.ForAsync(caller, Ct)).GetAsync([device.Id], Ct), null, TaskCaller.Of(caller), Ct);
            await engine.WaitForCompletionAsync(ids[0], Ct).WaitAsync(TimeSpan.FromSeconds(30));
        }

        var system = await engine.RunAsync("t.bundled", [device.Id], null, "system", Ct);
        await engine.WaitForCompletionAsync(system[0], Ct).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Same(_source.DeveloperMode, seen["t.bundled/user"]);
        Assert.Null(seen["t.other/user"]);
        Assert.Null(seen["t.bundled/system"]);
        Assert.Equal([(anna.Id, "anna", string.Empty)], _source.Asked);
    }

    private sealed class CallPlugin(string id) : ICorePlugin
    {
        public ConcurrentQueue<ICallContext> Calls { get; } = new();

        public string Id => id;

        public string DisplayName => id;

        public string? IconKey => null;

        public IReadOnlyList<ITaskPlugin> TaskPlugins => [];

        public ICorePluginContext? Context { get; private set; }

        public Task StartAsync(ICorePluginContext ctx, CancellationToken ct)
        {
            Context = ctx;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<string?> InvokeAsync(string method, string? payloadJson, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<string?> InvokeAsync(ICallContext caller, string method, string? payloadJson, CancellationToken ct)
        {
            Calls.Enqueue(caller);
            return Task.FromResult<string?>(null);
        }
    }

    private sealed class RecordingSource : IAxisServicesSource
    {
        public IAxisLoans Loans { get; } = new NoLoans();

        public IAxisDeveloperMode DeveloperMode { get; } = new NoDeveloperMode();

        public ConcurrentQueue<(Guid User, string Name, string Address)> Asked { get; } = new();

        public Task<(IAxisLoans Loans, IAxisDeveloperMode DeveloperMode)> ForUserAsync(Guid userId, string userName, string clientAddress, CancellationToken ct)
        {
            Asked.Enqueue((userId, userName, clientAddress));
            return Task.FromResult((Loans, DeveloperMode));
        }
    }

    private sealed class NoLoans : IAxisLoans
    {
        public bool HasSession => false;

        public Task<IReadOnlyList<AxisLoanProduct>> ProductsAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<AxisLoan>> LoansAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<AxisLoan> CreateAsync(AxisLoanRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task ReturnAsync(int loanId, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> PasswordAsync(int loanId, CancellationToken ct) => throw new NotSupportedException();

        public Task<Sdk.Devices.DeviceAutoAddOutcome> AddToOadmAsync(int loanId, IReadOnlyList<string> tags, string source, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class NoDeveloperMode : IAxisDeveloperMode
    {
        public bool HasSession => false;

        public Task<AxisDeveloperModeApp> GetAppAsync(string serial, string oak, CancellationToken ct) => throw new NotSupportedException();

        public Task<string?> VendorIdAsync(CancellationToken ct) => throw new NotSupportedException();
    }
}
