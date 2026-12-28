using Oadm.Sdk.Testing;

namespace Oadm.Plugins.WebView.Tests;

/// <summary>Device groups (docs/spec/device-scope.md): no page method or tool of the plugin reaches a device.</summary>
public sealed class CanaryTests
{
    [Fact]
    public async Task No_method_reaches_a_device_outside_the_users_group()
    {
        var ctx = new FakeCoreContext();
        var inside = ctx.Add(new FakeDevice());
        var outside = ctx.Add(new FakeDevice());
        var plugin = new WebViewPlugin();
        await plugin.StartAsync(ctx, CancellationToken.None);
        const string Reason = "saved paths name no device; the tabs go through the host's DeviceWebService and the user's view";
        await new PluginCanary(ctx, plugin, inside, outside)
            .WithoutDevices("list", Reason)
            .WithoutDevices("save", Reason, """{"path":"/local/a.html"}""")
            .WithoutDevices("remove", Reason, """{"id":"1"}""")
            .WithoutDevices("tool.paths", Reason)
            .WithoutDevices("tool.path_save.preview", Reason, """{"path":"/local/b.html"}""")
            .WithoutDevices("tool.path_save", Reason, """{"path":"/local/b.html"}""")
            .WithoutDevices("tool.path_remove.preview", Reason, """{"path_id":"1"}""")
            .WithoutDevices("tool.path_remove", Reason, """{"path_id":"1"}""")
            .RunAsync();
    }
}
