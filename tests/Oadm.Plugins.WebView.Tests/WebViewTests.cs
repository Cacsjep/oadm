using System.Diagnostics;

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;

using Microsoft.Extensions.Time.Testing;

using Oadm.Plugins.WebView.Client;
using Oadm.Sdk.Client.Controls;
using Oadm.Sdk.Devices;

using Xunit.Abstractions;

namespace Oadm.Plugins.WebView.Tests;

/// <summary>The Web View page: the tag tree, tabs, Close all and Back, the page select with Custom, and its look.</summary>
public sealed class WebViewTests(ITestOutputHelper output)
{
    private static (TestContext Ctx, WebViewPageViewModel Vm, TestDevice A, TestDevice B, TestDevice C) Page(TimeProvider? time = null)
    {
        var a = new TestDevice("10.0.0.48", "P3265-V", "Building A", "PTZ");
        var b = new TestDevice("10.0.0.9", "M3106-L", "Building A") { Status = DeviceStatus.CredentialsRequired };
        var c = new TestDevice("10.0.0.120", "A9210") { Status = DeviceStatus.Unreachable, Category = DeviceCategory.IoModule };
        var ctx = new TestContext([a, b, c]);
        return (ctx, new WebViewPageViewModel(ctx, WebRuntimeState.Available, time), a, b, c);
    }

    [Fact]
    public void The_tree_groups_by_tag_with_No_tag_last_and_devices_by_address()
    {
        var (_, vm, a, b, c) = Page();

        var rows = vm.TreeRows.Select(r => r is DeviceTreeGroup g ? $"[{g.Name}]" : ((DeviceTreeDevice)r).Address).ToList();
        Assert.Equal(["[Building A]", "10.0.0.9", "10.0.0.48", "[PTZ]", "10.0.0.48", "[No tag]", "10.0.0.120"], rows);

        vm.SearchText = "a9210"; // the model is searched, not shown
        Assert.Equal(["[No tag]", "10.0.0.120"], vm.TreeRows.Select(r => r is DeviceTreeGroup g ? $"[{g.Name}]" : ((DeviceTreeDevice)r).Address));
        vm.SearchText = "ptz"; // tags are searched too
        Assert.Contains(vm.TreeRows, r => r is DeviceTreeGroup { Name: "PTZ" });

        vm.SearchText = string.Empty;
        vm.ToggleGroupCommand.Execute(vm.TreeRows.OfType<DeviceTreeGroup>().First());
        Assert.DoesNotContain(vm.TreeRows, r => r is DeviceTreeDevice { GroupKey: "Building A" });
        _ = (a, b, c);
    }

    [Fact]
    public async Task A_click_opens_a_tab_once_per_device_with_the_page_chosen_last()
    {
        var (ctx, vm, a, b, _) = Page();
        var rowA = vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == a.Id);

        vm.OpenDeviceCommand.Execute(rowA);
        await Task.Yield();
        var tab = Assert.Single(vm.Tabs);
        Assert.Same(tab, vm.ActiveTab);
        Assert.Equal("10.0.0.48", tab.Title);
        Assert.Equal(ctx.Web.Sessions[0].StartAddress("/"), tab.Address);
        Assert.True(rowA.IsActive);

        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == b.Id));
        Assert.Equal(2, vm.Tabs.Count);
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().Last(r => r.Device.Id == a.Id)); // under PTZ: same device, its tab
        Assert.Equal(2, vm.Tabs.Count);
        Assert.Same(tab, vm.ActiveTab);
        Assert.Equal("PTZ", tab.GroupKey);

        // The select opens a preset in the active tab; new tabs use it too.
        var opened = new List<Uri>();
        tab.NavigateRequested += (_, page) => opened.Add(page);
        vm.SelectedPreset = WebPagePreset.All.Single(p => p.Name == "Object Analytics");
        Assert.Equal("/local/objectanalytics/index.html#/", tab.Path);
        Assert.Equal([new Uri(ctx.Web.Sessions[0].Origin, "/local/objectanalytics/index.html#/")], opened); // same relay
        vm.ReloadCommand.Execute(null); // Reload opens the same page again
        Assert.Equal(2, opened.Count);
        Assert.Equal(2, ctx.Web.Sessions.Count);

        // The camera's own pages keep their route after the "#".
        vm.SelectedPreset = WebPagePreset.All.Single(p => p.Name == "Privacy masks");
        Assert.Equal(new Uri(ctx.Web.Sessions[0].Origin, "/camera/index.html#/video/privacymasks"), opened[^1]);

        // Switching tabs shows that tab's page in the select without opening anything.
        vm.ActiveTab = vm.Tabs[1];
        Assert.Equal("Web interface", vm.SelectedPreset.Name);
        Assert.Equal("/", vm.Tabs[1].Path);
    }

    [Fact]
    public async Task A_page_of_a_device_another_page_asks_for_opens_in_its_tab()
    {
        var (ctx, vm, a, b, _) = Page();

        // An application's own page (Applications): a new tab on that path, the select on Custom with it.
        ctx.RaiseOpenDevicePage(a.Id, "/local/ax_msf/redirect.html");
        await Task.Yield();
        var tab = Assert.Single(vm.Tabs);
        Assert.Same(tab, vm.ActiveTab);
        Assert.Equal("/local/ax_msf/redirect.html", tab.Path);
        Assert.True(vm.SelectedPreset.IsCustom);
        Assert.Equal("/local/ax_msf/redirect.html", vm.CustomPath);
        Assert.Equal(ctx.Web.Sessions[0].StartAddress("/local/ax_msf/redirect.html"), tab.Address);

        // A path of a preset takes the preset; the device's open tab is reused.
        ctx.RaiseOpenDevicePage(a.Id, "/local/objectanalytics/index.html#/");
        await Task.Yield();
        Assert.Single(vm.Tabs);
        Assert.Equal("Object Analytics", vm.SelectedPreset.Name);

        // Paths that leave the device and unknown devices open nothing.
        ctx.RaiseOpenDevicePage(b.Id, "//evil.example/x");
        ctx.RaiseOpenDevicePage(b.Id, "/local/../../etc");
        ctx.RaiseOpenDevicePage(Guid.NewGuid(), "/local/x.html");
        Assert.Single(vm.Tabs);
        Assert.False(Oadm.Sdk.Client.DevicePageRequest.IsDevicePath("local/x.html"));
        Assert.True(Oadm.Sdk.Client.DevicePageRequest.IsDevicePath("/local/x/index.html#/a?b=c"));
    }

    [Theory]
    [InlineData("/local/../axis-cgi/admin/systemlog.cgi")]
    [InlineData("/local/%2e%2e/axis-cgi/admin/systemlog.cgi")]
    [InlineData("/local/x.html?next=https://evil.example")]
    [InlineData("/local//x.html")]
    [InlineData("/http://evil.example/")]
    public void The_custom_path_uses_the_shared_device_path_check(string path)
    {
        Assert.False(WebViewPageViewModel.IsDevicePath(path));
        Assert.Equal(Oadm.Sdk.Vapix.DevicePaths.IsOnDevice(path), WebViewPageViewModel.IsDevicePath(path));
        Assert.True(WebViewPageViewModel.IsDevicePath("/local/objectanalytics/index.html#/"));
    }

    [Fact]
    public async Task Close_all_closes_every_tab_and_Back_asks_the_active_browser()
    {
        var (ctx, vm, a, b, _) = Page();
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == a.Id));
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == b.Id));
        await Task.Yield();
        var tab = vm.ActiveTab!;

        Assert.False(vm.GoBackCommand.CanExecute(null)); // nothing to go back to yet
        WebTab? asked = null;
        vm.GoBackRequested += (_, t) => asked = t;
        tab.CanGoBack = true; // the browser reports a history
        vm.RefreshGoBack();
        Assert.True(vm.GoBackCommand.CanExecute(null));
        vm.GoBackCommand.Execute(null);
        Assert.Same(tab, asked);

        Assert.True(vm.CloseAllTabsCommand.CanExecute(null));
        vm.CloseAllTabsCommand.Execute(null);
        Assert.Empty(vm.Tabs);
        Assert.Null(vm.ActiveTab);
        Assert.All(ctx.Web.Sessions, s => Assert.True(s.IsDisposed));
        Assert.False(vm.CloseAllTabsCommand.CanExecute(null));
    }

    [Fact]
    public async Task Custom_opens_a_valid_path_and_shows_the_error_below_the_field()
    {
        var (_, vm, a, _, _) = Page();
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == a.Id));
        await Task.Yield();
        var tab = vm.ActiveTab!;

        vm.SelectedPreset = WebPagePreset.All.Single(p => p.IsCustom);
        Assert.True(vm.IsCustom);
        Assert.Equal("/", tab.Path); // nothing opened before a path is given
        vm.CustomPath = "http://other.example.com/";
        vm.ApplyCustomPathCommand.Execute(null);
        Assert.Equal(WebViewTexts.CustomPathInvalid, vm.ErrorOf(nameof(vm.CustomPath)));
        Assert.Equal("/", tab.Path);

        vm.CustomPath = "/local/myapp/index.html";
        vm.ApplyCustomPathCommand.Execute(null);
        Assert.Null(vm.ErrorOf(nameof(vm.CustomPath)));
        Assert.Equal("/local/myapp/index.html", tab.Path);
        Assert.True(tab.Preset.IsCustom);
    }

    [Fact]
    public async Task A_tab_shows_only_its_device_and_other_websites_open_in_the_system_browser()
    {
        var (ctx, vm, a, b, _) = Page();
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == a.Id));
        await Task.Yield();
        var tab = vm.ActiveTab!;
        var relay = ctx.Web.Sessions[0].Origin; // http://127.0.0.1:50001/

        // The device's pages, through the tab's relay.
        Assert.Equal(WebLinkTarget.Tab, tab.TargetOf(tab.Address));
        Assert.Equal(WebLinkTarget.Tab, tab.TargetOf(new Uri(relay, "/camera/index.html#/apps")));

        // A link, a script or a redirect of the page to another website: never under the device's tab title.
        Assert.Equal(WebLinkTarget.Outside, tab.TargetOf(new Uri("https://www.axis.com/support")));
        Assert.Equal(WebLinkTarget.Outside, tab.TargetOf(new Uri("http://evil.example.com/login")));
        Assert.Equal(WebLinkTarget.Outside, tab.TargetOf(new Uri("http://10.0.0.48/"))); // the device itself, past the relay
        Assert.Equal(WebLinkTarget.Outside, tab.TargetOf(new Uri("mailto:someone@example.com")));

        // Another tab's relay or a service on this computer: not opened at all.
        Assert.Equal(WebLinkTarget.Nowhere, tab.TargetOf(new Uri($"http://127.0.0.1:{relay.Port + 1}/axis-cgi/restart.cgi")));
        Assert.Equal(WebLinkTarget.Nowhere, tab.TargetOf(new Uri($"https://127.0.0.1:{relay.Port}/")));
        Assert.Equal(WebLinkTarget.Nowhere, tab.TargetOf(new Uri("http://localhost:8080/")));

        // The browser's own pages are left alone.
        Assert.Equal(WebLinkTarget.Browser, tab.TargetOf(new Uri("about:blank")));
        Assert.Equal(WebLinkTarget.Browser, tab.TargetOf(new Uri("blob:http://127.0.0.1:50001/1a2b")));
        Assert.Equal(WebLinkTarget.Browser, tab.TargetOf(null));

        // A tab without a relay (refused device) opens no web address.
        ctx.Web.Refused[b.Id] = DeviceMessages.CredentialsRequired;
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == b.Id));
        await Task.Yield();
        Assert.Equal(WebLinkTarget.Nowhere, vm.ActiveTab!.TargetOf(new Uri(relay, "/")));
        Assert.Equal(WebLinkTarget.Outside, vm.ActiveTab.TargetOf(new Uri("https://www.axis.com/")));
    }

    [Fact]
    public async Task A_page_that_asks_for_websites_again_and_again_opens_one_in_the_system_browser_every_few_seconds()
    {
        var time = new FakeTimeProvider();
        var (ctx, vm, a, b, _) = Page(time);
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == a.Id));
        await Task.Yield();
        var tab = vm.ActiveTab!;
        var relay = ctx.Web.Sessions[0].Origin;
        var website = new Uri("https://www.axis.com/support");

        // A script of the page needs no click to leave the tab: the first address opens, a loop opens nothing more.
        Assert.Equal(WebLinkTarget.Outside, tab.Open(website));
        Assert.Equal(WebLinkTarget.Nowhere, tab.Open(website));
        Assert.Equal(WebLinkTarget.Nowhere, tab.Open(new Uri("http://evil.example.com/login")));
        Assert.Equal(WebLinkTarget.Nowhere, tab.Open(new Uri("mailto:someone@example.com")));
        time.Advance(WebTab.OutsidePause - TimeSpan.FromMilliseconds(1));
        Assert.Equal(WebLinkTarget.Nowhere, tab.Open(website));

        // The device's own pages and the browser's are never held back.
        Assert.Equal(WebLinkTarget.Tab, tab.Open(new Uri(relay, "/camera/index.html#/apps")));
        Assert.Equal(WebLinkTarget.Browser, tab.Open(new Uri("about:blank")));
        Assert.Equal(WebLinkTarget.Nowhere, tab.Open(new Uri("http://localhost:8080/")));

        // After the pause the next one opens; what was dropped meanwhile did not make it longer.
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(WebLinkTarget.Outside, tab.Open(website));
        Assert.Equal(WebLinkTarget.Nowhere, tab.Open(website));

        // Every tab has its own pause.
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == b.Id));
        await Task.Yield();
        Assert.NotSame(tab, vm.ActiveTab);
        Assert.Equal(WebLinkTarget.Outside, vm.ActiveTab!.Open(website));
    }

    [Fact]
    public async Task A_refused_device_shows_the_reason_and_a_removed_device_closes_its_tab()
    {
        var (ctx, vm, a, b, _) = Page();
        ctx.Web.Refused[b.Id] = DeviceMessages.CredentialsRequired;
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == b.Id));
        await Task.Yield();
        Assert.Equal(DeviceMessages.CredentialsRequired, vm.ActiveTab!.Error);
        Assert.Null(vm.ActiveTab.Address);

        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == a.Id));
        await Task.Yield();
        ctx.Items.Remove(a);
        ctx.RaiseDevicesChanged();
        Assert.Single(vm.Tabs);
        Assert.True(ctx.Web.Sessions.Single(s => s.DeviceId == a.Id).IsDisposed);

        vm.Tabs[0].CloseCommand.Execute(null);
        Assert.Empty(vm.Tabs);
        Assert.Null(vm.ActiveTab);
        Assert.True(vm.ShowNoTabs);
    }

    [Fact]
    public void Without_the_web_runtime_the_page_says_what_to_install_and_opens_nothing()
    {
        var a = new TestDevice("10.0.0.48", "P3265-V");
        var ctx = new TestContext([a]);
        var vm = new WebViewPageViewModel(ctx, new WebRuntimeState(false, Oadm.Sdk.Client.EmbeddedBrowserTexts.WindowsMissing));
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().Single());
        Assert.True(vm.IsRuntimeMissing);
        Assert.Empty(vm.Tabs);
        Assert.Empty(ctx.Web.Sessions);
        Assert.False(vm.ShowNoTabs);
    }

    /// <summary>A page over the real server part, as a user with all devices, with these paths saved already.</summary>
    private static async Task<(TestContext Ctx, WebViewPageViewModel Vm, TestDevice A, TestDevice B)> PageWithServer(HashSet<string>? rights = null, params string[] paths)
    {
        var core = new Oadm.Sdk.Testing.FakeCoreContext();
        var plugin = new WebViewPlugin();
        await plugin.StartAsync(core, CancellationToken.None);
        var call = core.CallAsAllDevices();
        foreach (var path in paths)
        {
            await plugin.SaveAsync(call, path, CancellationToken.None);
        }

        var a = new TestDevice("10.0.0.48", "P3265-V");
        var b = new TestDevice("10.0.0.9", "M3106-L");
        var ctx = new TestContext([a, b])
        {
            Server = (method, payload) => plugin.InvokeAsync(call, method, payload, CancellationToken.None),
            Rights = rights,
        };
        return (ctx, new WebViewPageViewModel(ctx, WebRuntimeState.Available), a, b);
    }

    private static string[] Below(WebViewPageViewModel vm) => [.. vm.Choices.Skip(WebPagePreset.All.Count).Select(c => c.IsDivider ? "-" : c.Name)];

    [Fact]
    public async Task The_select_lists_the_presets_then_a_divider_and_the_saved_paths()
    {
        var (_, none, _, _) = await PageWithServer();
        Assert.Equal(WebPagePreset.All, none.Choices); // no divider without saved paths

        var (ctx, vm, a, b) = await PageWithServer(null, "/local/a.html", "/local/b.html");
        Assert.Equal(WebPagePreset.All, vm.Choices.Take(WebPagePreset.All.Count));
        Assert.Equal(["-", "/local/a.html", "/local/b.html"], Below(vm));
        Assert.All(vm.Choices.Where(c => c.IsSaved), c => Assert.NotNull(c.RemoveCommand));
        Assert.False(vm.Choices[WebPagePreset.All.Count].IsSelectable);

        // A saved path opens like a typed one, in the active tab and in new tabs.
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == a.Id));
        await Task.Yield();
        var saved = vm.Choices.Single(c => c.Name == "/local/b.html");
        vm.SelectedPreset = saved;
        Assert.Equal("/local/b.html", vm.ActiveTab!.Path);
        Assert.False(vm.IsCustom);
        Assert.False(vm.ShowSave);
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == b.Id));
        await Task.Yield();
        Assert.Equal("/local/b.html", vm.ActiveTab.Path);
        Assert.Equal(ctx.Web.Sessions[1].StartAddress("/local/b.html"), vm.ActiveTab.Address);

        // The divider cannot be chosen.
        vm.SelectedPreset = vm.Choices[WebPagePreset.All.Count];
        Assert.False(vm.SelectedPreset.IsDivider);
    }

    [Fact]
    public async Task Save_is_enabled_for_a_valid_path_not_saved_yet()
    {
        var (_, vm, _, _) = await PageWithServer();
        Assert.False(vm.SaveCommand.CanExecute(null)); // a preset
        vm.SelectedPreset = WebPagePreset.All.Single(p => p.IsCustom);
        Assert.True(vm.ShowSave);
        Assert.False(vm.SaveCommand.CanExecute(null));

        vm.CustomPath = "local/a.html";
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Equal(WebViewTexts.CustomPathInvalid, vm.ErrorOf(nameof(vm.CustomPath)));

        vm.CustomPath = "/" + new string('a', WebViewRules.MaxPathLength);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Equal(WebViewRules.TooLong, vm.ErrorOf(nameof(vm.CustomPath)));

        vm.CustomPath = "/local/a.html";
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.Null(vm.SaveTip);
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(["-", "/local/a.html"], Below(vm));
        Assert.True(vm.SelectedPreset.IsCustom);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Equal(WebViewTexts.AlreadySaved, vm.SaveTip);
    }

    [Fact]
    public async Task Removing_the_chosen_path_keeps_it_in_the_custom_field_and_opens_nothing()
    {
        var (_, vm, a, _) = await PageWithServer(null, "/local/a.html", "/local/b.html");
        vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == a.Id));
        await Task.Yield();
        vm.SelectedPreset = vm.Choices.Single(c => c.Name == "/local/a.html");
        var tab = vm.ActiveTab!;
        var opened = 0;
        tab.NavigateRequested += (_, _) => opened++;

        await vm.RemoveSavedCommand.ExecuteAsync(vm.Choices.Single(c => c.Name == "/local/b.html"));
        Assert.Equal(["-", "/local/a.html"], Below(vm));
        Assert.Equal("/local/a.html", vm.SelectedPreset.Name);

        await vm.RemoveSavedCommand.ExecuteAsync(vm.SelectedPreset);
        Assert.Empty(Below(vm));
        Assert.True(vm.SelectedPreset.IsCustom);
        Assert.Equal("/local/a.html", vm.CustomPath);
        Assert.True(tab.Preset.IsCustom);
        Assert.Equal(0, opened);
        Assert.True(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Without_the_right_the_saved_paths_show_without_Save_and_Remove()
    {
        var (ctx, vm, _, _) = await PageWithServer(["oadm.web-view:open"], "/local/a.html");
        vm.SelectedPreset = WebPagePreset.All.Single(p => p.IsCustom);
        vm.CustomPath = "/local/b.html";

        Assert.False(vm.MaySave);
        Assert.False(vm.ShowSave);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Equal(["-", "/local/a.html"], Below(vm));
        Assert.Null(vm.Choices[^1].RemoveCommand);

        ctx.Rights = null;
        ctx.RaisePermissionsChanged();
        Assert.True(vm.ShowSave);
        Assert.NotNull(vm.Choices[^1].RemoveCommand);
    }

    [Fact]
    public async Task A_full_list_says_so_below_the_field()
    {
        var (_, vm, _, _) = await PageWithServer(null, [.. Enumerable.Range(0, WebViewRules.MaxSavedPaths).Select(i => $"/local/{i}.html")]);
        vm.SelectedPreset = WebPagePreset.All.Single(p => p.IsCustom);
        vm.CustomPath = "/local/more.html";

        Assert.Equal(WebViewRules.Full, vm.ErrorOf(nameof(vm.CustomPath)));
        Assert.False(vm.SaveCommand.CanExecute(null));

        await vm.RemoveSavedCommand.ExecuteAsync(vm.Choices[^1]);
        Assert.Null(vm.ErrorOf(nameof(vm.CustomPath)));
        Assert.True(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_select_shows_saved_paths_with_remove_buttons()
    {
        var session = HeadlessEntry.Session;
        var done = await session.Dispatch(async () =>
        {
            var (_, vm, _, _) = await PageWithServer(null, "/local/vmd/index.html", "/local/objectanalytics/index.html#/settings");
            var view = new WebViewPageView { DataContext = vm };
            var window = Headless.Host(view);
            window.Show();
            vm.SelectedPreset = WebPagePreset.All.Single(p => p.IsCustom);
            vm.CustomPath = "/local/myapp/index.html";
            Headless.Pump();
            Headless.Capture(window, "web-view-save-path.png");

            var select = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "PageSelect");
            select.MaxDropDownHeight = 640;
            select.IsDropDownOpen = true;
            Headless.Pump();
            var content = select.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single().Child!;
            var list = TopLevel.GetTopLevel(content)!;
            Assert.Equal(2, content.GetVisualDescendants().OfType<Button>().Count(x => x.IsEffectivelyVisible && ToolTip.GetTip(x) as string == "Remove"));
            Assert.Single(content.GetVisualDescendants().OfType<ComboBoxItem>(), x => !x.IsEnabled); // the divider
            Headless.Capture(list, "web-view-saved-paths.png");

            select.IsDropDownOpen = false;
            window.Close();
            vm.Dispose();
            return true;
        }, CancellationToken.None);
        Assert.True(done);
    }

    [Fact]
    public void A_hundred_thousand_devices_build_and_search() => BuildAndSearchTheMost();

    [Fact]
    [Trait("Category", "Perf")]
    public void A_hundred_thousand_devices_build_and_search_fast()
    {
        var (build, search) = BuildAndSearchTheMost();
        output.WriteLine($"build {build} ms, search + clear {search} ms");
        Assert.True(build < 2000, $"build took {build} ms");
        Assert.True(search < 2000, $"search took {search} ms");
    }

    private static (long Build, long Search) BuildAndSearchTheMost()
    {
        var devices = Enumerable.Range(0, Oadm.Sdk.Devices.DeviceLimits.MaxDevices)
            .Select(i => (IDeviceInfo)new TestDevice($"10.{i / 65536}.{i / 256 % 256}.{i % 256}", "P3265-V", i % 3 == 0 ? ["Building A", "PTZ"] : i % 3 == 1 ? ["Building B"] : []))
            .ToList();
        var ctx = new TestContext(devices);
        var watch = Stopwatch.StartNew();
        var vm = new WebViewPageViewModel(ctx, WebRuntimeState.Available);
        var build = watch.ElapsedMilliseconds;
        watch.Restart();
        vm.SearchText = "10.0.19";
        vm.SearchText = string.Empty;
        var search = watch.ElapsedMilliseconds;
        Assert.Equal(devices.Count + ((devices.Count + 2) / 3) + 4, vm.TreeRows.Count); // every third twice (two tags), 4 headers
        return (build, search);
    }

    [Fact]
    public async Task The_page_keeps_working_after_another_rail_page_was_shown()
    {
        var session = HeadlessEntry.Session;
        var done = await session.Dispatch(async () =>
        {
            var factory = WebViewPageView.BrowserFactory;
            var check = WebViewPage.RuntimeCheck;
            WebViewPageView.BrowserFactory = tab => new Border { DataContext = tab };
            WebViewPage.RuntimeCheck = () => WebRuntimeState.Available;
            try
            {
                var a = new TestDevice("10.0.0.48", "P3265-V");
                var b = new TestDevice("10.0.0.9", "M3106-L");
                var ctx = new TestContext([a, b]);
                var view = (WebViewPageView)new WebViewPage().CreateView(ctx);
                var vm = (WebViewPageViewModel)view.DataContext!;
                var window = Headless.Host(view);
                window.Show();
                vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == a.Id));
                await Task.Yield();
                Headless.Pump();

                // Another rail page: the host takes the view off the screen, then shows the same view again.
                var host = (Border)window.Content!;
                var page = host.Child;
                host.Child = new TextBlock { Text = "Devices" };
                Headless.Pump();
                host.Child = page;
                Headless.Pump();

                vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == b.Id));
                await Task.Yield();
                Headless.Pump();
                Assert.Equal(2, vm.Tabs.Count);
                Assert.All(vm.Tabs, t => Assert.NotNull(t.Address));
                Assert.Equal(2, view.GetVisualDescendants().OfType<Border>().Count(x => x.DataContext is WebTab && x.Parent is Panel { Name: "Pages" }));
                window.Close();
                vm.Dispose(); // the host does this when the page is removed
                return true;
            }
            finally
            {
                WebViewPageView.BrowserFactory = factory;
                WebViewPage.RuntimeCheck = check;
            }
        }, CancellationToken.None);
        Assert.True(done);
    }

    [Fact]
    public async Task The_page_renders_the_tree_tabs_and_the_toolbar()
    {
        var session = HeadlessEntry.Session;
        var done = await session.Dispatch(async () =>
        {
            var factory = WebViewPageView.BrowserFactory;
            // The native browser needs a real window: a stand-in shows where the page goes.
            WebViewPageView.BrowserFactory = tab => new Border
            {
                DataContext = tab,
                Background = Avalonia.Media.Brushes.WhiteSmoke,
                [!Avalonia.Visual.IsVisibleProperty] = new Avalonia.Data.Binding(nameof(WebTab.IsActive)),
                Child = new TextBlock { Text = "Web interface of " + tab.Title, Foreground = Avalonia.Media.Brushes.Black, Margin = new Avalonia.Thickness(24) },
            };
            try
            {
                var (_, vm, a, b, _) = Page();
                var window = Headless.Host(new WebViewPageView { DataContext = vm });
                window.Show();
                vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == b.Id));
                vm.OpenDeviceCommand.Execute(vm.TreeRows.OfType<DeviceTreeDevice>().First(r => r.Device.Id == a.Id));
                await Task.Yield();
                Headless.Pump();
                Headless.Capture(window, "web-view-page.png");

                vm.SelectedPreset = WebPagePreset.All.Single(p => p.IsCustom);
                vm.CustomPath = "local/app";
                vm.ApplyCustomPathCommand.Execute(null);
                Headless.Pump();
                Headless.Capture(window, "web-view-custom-error.png");
                window.Close();

                var missing = new WebViewPageViewModel(new TestContext([a, b]), new WebRuntimeState(false, Oadm.Sdk.Client.EmbeddedBrowserTexts.LinuxMissing));
                var missingWindow = Headless.Host(new WebViewPageView { DataContext = missing });
                missingWindow.Show();
                Headless.Pump();
                Headless.Capture(missingWindow, "web-view-runtime-missing.png");
                missingWindow.Close();
                return true;
            }
            finally
            {
                WebViewPageView.BrowserFactory = factory;
            }
        }, CancellationToken.None);
        Assert.True(done);
    }
}

/// <summary>The shared device icon: category icon, status color and the hover text.</summary>
public sealed class DeviceIconTests
{
    [Theory]
    [InlineData(DeviceStatus.Ok, false, null)]
    [InlineData(DeviceStatus.Unreachable, false, "Unreachable")]
    [InlineData(DeviceStatus.CredentialsRequired, true, DeviceMessages.CredentialsRequired)]
    [InlineData(DeviceStatus.PasswordNotSet, true, DeviceMessages.PasswordNotSet)]
    [InlineData(DeviceStatus.CertificateChanged, true, DeviceMessages.CertificateChanged)]
    public void The_status_decides_color_and_hover_text(DeviceStatus status, bool warning, string? message)
    {
        Assert.Equal(warning, Oadm.Sdk.Client.Controls.DeviceIcon.IsWarning(status));
        Assert.Equal(message, Oadm.Sdk.Client.Controls.DeviceIcon.StatusMessage(status));
    }

    [Fact]
    public void Every_category_has_an_icon_and_a_text()
    {
        Assert.Equal("device.camera", Oadm.Sdk.Client.Controls.DeviceIcon.IconKey(DeviceCategory.Camera));
        Assert.Equal("device.io", Oadm.Sdk.Client.Controls.DeviceIcon.IconKey(DeviceCategory.IoModule));
        Assert.Equal("device.generic", Oadm.Sdk.Client.Controls.DeviceIcon.IconKey(DeviceCategory.Unknown));
        Assert.Equal("I/O module", Oadm.Sdk.Client.Controls.DeviceIcon.CategoryText(DeviceCategory.IoModule));
    }
}
