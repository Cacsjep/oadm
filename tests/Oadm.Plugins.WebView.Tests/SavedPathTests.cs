using System.Text.Json.Nodes;

using Oadm.Sdk.Plugins;
using Oadm.Sdk.Testing;

namespace Oadm.Plugins.WebView.Tests;

/// <summary>The saved paths of the page select: the server's rules, device groups, rights, audit and the tools.</summary>
public sealed class SavedPathTests
{
    private static async Task<(FakeCoreContext Core, WebViewPlugin Plugin)> Start()
    {
        var core = new FakeCoreContext();
        core.Add(new FakeDevice());
        var plugin = new WebViewPlugin();
        await plugin.StartAsync(core, CancellationToken.None);
        return (core, plugin);
    }

    private static string[] Paths(SavedPathList list) => [.. list.Paths.Select(p => p.Path)];

    private static JsonNode Answer(string? json) => JsonNode.Parse(json!)!;

    private static (string Field, string Error) ErrorOf(JsonNode answer) =>
        (answer["errors"]![0]!["field"]!.GetValue<string>(), answer["errors"]![0]!["error"]!.GetValue<string>());

    [Fact]
    public async Task Paths_are_kept_in_order_once_and_removed_by_id()
    {
        var (core, plugin) = await Start();
        var call = core.CallAsAllDevices();
        await plugin.SaveAsync(call, "/local/b.html", CancellationToken.None);
        await plugin.SaveAsync(call, " /local/a.html ", CancellationToken.None);
        var list = await plugin.SaveAsync(call, "/local/b.html", CancellationToken.None);
        Assert.Equal(["/local/b.html", "/local/a.html"], Paths(list));
        Assert.False(list.Full);

        // Another instance reads what is stored.
        var other = new WebViewPlugin();
        await other.StartAsync(core, CancellationToken.None);
        Assert.Equal(Paths(list), Paths(await other.ListAsync(call, CancellationToken.None)));

        list = await plugin.RemoveAsync(call, list.Paths[0].Id, CancellationToken.None);
        Assert.Equal(["/local/a.html"], Paths(list));
        Assert.Equal(["/local/a.html"], Paths(await plugin.RemoveAsync(call, "gone", CancellationToken.None)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("local/a.html")]
    [InlineData("//evil.example/x")]
    [InlineData("http://evil.example/")]
    [InlineData("/local/../x")]
    public async Task A_path_that_leaves_the_device_is_refused(string path)
    {
        var (core, plugin) = await Start();
        var refused = await Assert.ThrowsAsync<ArgumentException>(() => plugin.SaveAsync(core.CallAsAllDevices(), path, CancellationToken.None));
        Assert.Equal(WebViewRules.PathInvalid, refused.Message);
    }

    [Fact]
    public async Task Length_and_number_of_paths_are_limited()
    {
        var (core, plugin) = await Start();
        var call = core.CallAsAllDevices();
        var longest = "/" + new string('a', WebViewRules.MaxPathLength - 1);
        await plugin.SaveAsync(call, longest, CancellationToken.None);
        var tooLong = await Assert.ThrowsAsync<ArgumentException>(() => plugin.SaveAsync(call, longest + "a", CancellationToken.None));
        Assert.Equal(WebViewRules.TooLong, tooLong.Message);

        for (var i = 1; i < WebViewRules.MaxSavedPaths; i++)
        {
            await plugin.SaveAsync(call, $"/local/{i}.html", CancellationToken.None);
        }

        var full = await Assert.ThrowsAsync<InvalidOperationException>(() => plugin.SaveAsync(call, "/local/more.html", CancellationToken.None));
        Assert.Equal(WebViewRules.Full, full.Message);
        var list = await plugin.SaveAsync(call, longest, CancellationToken.None); // saved already: no error
        Assert.Equal(WebViewRules.MaxSavedPaths, list.Paths.Count);
        Assert.True(list.Full);
    }

    [Fact]
    public async Task A_path_belongs_to_the_device_group_of_the_user_who_saved_it()
    {
        var (core, plugin) = await Start();
        var device = core.DeviceList[0].Id;
        var admin = core.CallAsAllDevices();
        var group = core.CallAsGroup([device]);
        var other = core.CallAsGroup([device]);
        await plugin.SaveAsync(admin, "/local/admin.html", CancellationToken.None);
        var mine = await plugin.SaveAsync(group, "/local/group.html", CancellationToken.None);

        Assert.Equal(["/local/group.html"], Paths(mine));
        Assert.Empty((await plugin.ListAsync(other, CancellationToken.None)).Paths);
        Assert.Equal(["/local/admin.html", "/local/group.html"], Paths(await plugin.ListAsync(admin, CancellationToken.None)));

        await plugin.RemoveAsync(other, mine.Paths[0].Id, CancellationToken.None); // not theirs: nothing changes
        Assert.Single((await plugin.ListAsync(group, CancellationToken.None)).Paths);

        var nobody = FakeCallContext.WithGroup(core, [], groupId: "none");
        Assert.Empty((await plugin.ListAsync(nobody, CancellationToken.None)).Paths);
        await Assert.ThrowsAsync<DeviceAccessRefusedException>(() => plugin.SaveAsync(nobody, "/local/x.html", CancellationToken.None));
    }

    [Fact]
    public void Saving_and_removing_have_their_own_right_and_are_audited()
    {
        ICorePlugin plugin = new WebViewPlugin();
        var right = Assert.Single(plugin.Permissions, p => p.Key == WebViewPluginInfo.PathsPermission);
        Assert.True(right.OperatorDefault);
        Assert.False(right.ViewerDefault);
        Assert.False(right.FullDeviceControl);

        Assert.Equal(PermissionKeys.Show, plugin.RequiredPermission("list"));
        Assert.False(plugin.IsAudited("list"));
        foreach (var method in new[] { "save", "remove", "tool.path_save", "tool.path_save.preview", "tool.path_remove" })
        {
            Assert.Equal(WebViewPluginInfo.PathsPermission, plugin.RequiredPermission(method));
        }

        Assert.True(plugin.IsAudited("save"));
        Assert.True(plugin.IsAudited("remove"));
        Assert.True(plugin.IsAudited("tool.path_save"));
        Assert.False(plugin.IsAudited("tool.path_save.preview"));
        Assert.Equal(PermissionKeys.Show, plugin.RequiredPermission("tool.paths"));
    }

    [Fact]
    public async Task The_tools_preview_without_saving_then_save_list_and_remove()
    {
        var (_, plugin) = await Start();
        ICorePlugin core = plugin;
        Assert.Equal(["paths", "path_save", "path_remove"], core.Tools.Select(t => t.Name));

        const string Args = """{"path":"/local/a.html"}""";
        var plan = Answer(await plugin.InvokeAsync("tool.path_save.preview", Args, CancellationToken.None));
        Assert.Equal(1, plan["will_change"]!.GetValue<int>());
        Assert.Equal(0, Answer(await plugin.InvokeAsync("tool.paths", null, CancellationToken.None))["total"]!.GetValue<int>());

        var saved = Answer(await plugin.InvokeAsync("tool.path_save", Args, CancellationToken.None));
        var id = saved["path_id"]!.GetValue<string>();
        var list = Answer(await plugin.InvokeAsync("tool.paths", null, CancellationToken.None));
        Assert.Equal("/local/a.html", list["paths"]![0]!["path"]!.GetValue<string>());
        Assert.Equal(0, Answer(await plugin.InvokeAsync("tool.path_save.preview", Args, CancellationToken.None))["will_change"]!.GetValue<int>());
        Assert.Equal(("path", WebViewRules.PathInvalid), ErrorOf(Answer(await plugin.InvokeAsync("tool.path_save.preview", """{"path":"x"}""", CancellationToken.None))));

        var remove = $$"""{"path_id":"{{id}}"}""";
        var removal = Answer(await plugin.InvokeAsync("tool.path_remove.preview", remove, CancellationToken.None));
        Assert.Equal("/local/a.html", removal["path"]!.GetValue<string>());
        Assert.Equal(1, Answer(await plugin.InvokeAsync("tool.paths", null, CancellationToken.None))["total"]!.GetValue<int>());
        await plugin.InvokeAsync("tool.path_remove", remove, CancellationToken.None);
        Assert.Equal(0, Answer(await plugin.InvokeAsync("tool.paths", null, CancellationToken.None))["total"]!.GetValue<int>());
        Assert.Equal(("path_id", "This saved path does not exist."), ErrorOf(Answer(await plugin.InvokeAsync("tool.path_remove.preview", remove, CancellationToken.None))));
    }
}
