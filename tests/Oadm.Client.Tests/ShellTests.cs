using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Oadm.Client.Infrastructure;
using Oadm.Client.Logging;
using Oadm.Client.Settings;
using Oadm.Client.Shell;
using Oadm.Contracts.V1;

namespace Oadm.Client.Tests;

public sealed class ShellNavigationTests
{
    private static MainWindowViewModel CreateShell(DevicesFixture f, ServerConnection connection, UserSession? session = null) =>
        f.CreateShell(connection, session);

    private static UserSession SignedIn(UserRole role)
    {
        var session = new UserSession();
        session.SignIn(new UserInfo { UserName = role == UserRole.Admin ? "anna" : "otto", Role = role }, "https://localhost:5080");
        return session;
    }

    [Fact]
    public void Rail_has_devices_on_top_and_the_operator_pages_pinned_at_the_bottom()
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        MainWindowViewModel vm = CreateShell(f, connection, SignedIn(UserRole.Operator));

        NavItemViewModel devices = Assert.Single(vm.NavItems);
        Assert.Equal("Devices", devices.Title);
        Assert.Equal(["logs", "settings", "about"], vm.BottomNavItems.Select(n => n.Key).ToArray());
        Assert.DoesNotContain(vm.NavItems.Concat(vm.BottomNavItems), n => n.Key is "tasks");
        Assert.Same(f.Devices, vm.CurrentPage);
        Assert.True(devices.IsSelected);

        vm.NavigateCommand.Execute(vm.BottomNavItems[0]);
        Assert.IsType<LogsViewModel>(vm.CurrentPage);
        Assert.False(devices.IsSelected);
    }

    [Fact]
    public void The_role_start_page_opens_after_the_login_and_a_plugin_page_once_it_arrives()
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        var session = new UserSession();
        session.SignIn(new UserInfo { UserName = "otto", Role = UserRole.Operator, StartPage = "logs" }, "https://localhost:5080");
        MainWindowViewModel vm = CreateShell(f, connection, session);

        vm.Start();
        Assert.Equal("logs", vm.CurrentItem?.Key);
        vm.Stop();

        // A plugin page comes with the connect: it opens when its rail entry is there.
        session.SignOut();
        session.SignIn(new UserInfo { UserName = "otto", Role = UserRole.Operator, StartPage = "plugin:test.monitor" }, "https://localhost:5080");
        vm.Start();
        Assert.Equal("devices", vm.CurrentItem?.Key);
        vm.SyncCorePluginPages([new CorePluginInfo { Id = "test.monitor", DisplayName = "Monitor", Group = "Monitoring" }]);
        Assert.Equal("plugin:test.monitor", vm.CurrentItem?.Key);
        vm.Stop();
    }

    [Fact]
    public void A_page_the_user_opens_first_wins_over_a_start_page_that_is_still_loading()
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        var session = new UserSession();
        session.SignIn(new UserInfo { UserName = "otto", Role = UserRole.Operator, StartPage = "plugin:test.monitor" }, "https://localhost:5080");
        MainWindowViewModel vm = CreateShell(f, connection, session);

        vm.Start();
        vm.NavigateCommand.Execute(vm.BottomNavItems.Single(n => n.Key == "settings"));
        vm.SyncCorePluginPages([new CorePluginInfo { Id = "test.monitor", DisplayName = "Monitor", Group = "Monitoring" }]);
        Assert.Equal("settings", vm.CurrentItem?.Key);
        vm.Stop();
    }

    [Fact]
    public void Administrators_see_plugins_first_then_users_and_credentials_above_logs()
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        MainWindowViewModel vm = CreateShell(f, connection, SignedIn(UserRole.Admin));

        Assert.Equal(["plugins", "users", "credentials", "logs", "settings", "about"], vm.BottomNavItems.Select(n => n.Key).ToArray());
        Assert.Equal(["Plugins", "Permissions", "Credentials", "Logs", "Settings", "About"], vm.BottomNavItems.Select(n => n.Title).ToArray());
        Assert.Equal(["plugin", "users", "key", "logs", "settings", "info"], vm.BottomNavItems.Select(n => n.IconKey).ToArray());
        Assert.IsType<PluginsViewModel>(vm.BottomNavItems[0].Page);
        Assert.True(vm.BottomNavItems[0].HasSeparatorAfter); // a divider below Plugins
        Assert.IsType<UsersViewModel>(vm.BottomNavItems[1].Page);
        Assert.IsType<CredentialsViewModel>(vm.BottomNavItems[2].Page);
        Assert.IsType<SettingsViewModel>(vm.BottomNavItems[4].Page);
        Assert.IsType<AboutViewModel>(vm.BottomNavItems[5].Page);
    }

    [Fact]
    public async Task Admin_entries_follow_the_session_role_live()
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        UserSession session = SignedIn(UserRole.Admin);
        MainWindowViewModel vm = CreateShell(f, connection, session);
        vm.NavigateCommand.Execute(vm.BottomNavItems.Single(n => n.Key == "credentials"));
        Assert.IsType<CredentialsViewModel>(vm.CurrentPage);

        // Another user logs in as operator: the admin pages disappear and the open one falls back to Devices.
        session.SignIn(new UserInfo { UserName = "otto", Role = UserRole.Operator }, "https://localhost:5080");
        Assert.Equal(["logs", "settings", "about"], vm.BottomNavItems.Select(n => n.Key).ToArray());
        Assert.Same(f.Devices, vm.CurrentPage);

        // An operator cannot open them by key either.
        await f.Devices.ToolbarContext.OpenAsync(Oadm.Sdk.Client.HostPages.Users);
        Assert.Same(f.Devices, vm.CurrentPage);

        // Back to an administrator: the entries come back, the current page stays.
        vm.NavigateCommand.Execute(vm.BottomNavItems.Single(n => n.Key == "about"));
        session.SignIn(new UserInfo { UserName = "anna", Role = UserRole.Admin }, "https://localhost:5080");
        Assert.Equal(["plugins", "users", "credentials", "logs", "settings", "about"], vm.BottomNavItems.Select(n => n.Key).ToArray());
        Assert.IsType<AboutViewModel>(vm.CurrentPage);
        Assert.True(vm.BottomNavItems[5].IsSelected);
    }

    [Fact]
    public async Task Credentials_page_reads_the_list_again_when_it_opens()
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        MainWindowViewModel vm = CreateShell(f, connection, SignedIn(UserRole.Admin));
        NavItemViewModel item = vm.BottomNavItems.Single(n => n.Key == "credentials");
        var page = (CredentialsViewModel)item.Page;
        f.Api.ListCredentialsAsync(Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<IReadOnlyList<CredentialEntry>>([]),
            Task.FromResult<IReadOnlyList<CredentialEntry>>([new CredentialEntry { Id = "1", UserName = "service" }]));
        await page.LoadAsync();
        Assert.Empty(page.Credentials);

        // The add page saved a login to the list meanwhile: opening the page shows it.
        vm.NavigateCommand.Execute(item);
        await TestSupport.WaitUntilAsync(() => page.Credentials.Count == 1);
        Assert.Equal("service", page.Credentials[0].UserName);
    }

    [Theory]
    [InlineData("users", typeof(UsersViewModel))]
    [InlineData("credentials", typeof(CredentialsViewModel))]
    [InlineData("plugins", typeof(PluginsViewModel))]
    [InlineData("logs", typeof(LogsViewModel))]
    [InlineData("settings", typeof(SettingsViewModel))]
    [InlineData("about", typeof(AboutViewModel))]
    public async Task Host_pages_open_by_key(string key, Type page)
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        MainWindowViewModel vm = CreateShell(f, connection, SignedIn(UserRole.Admin));

        await f.Devices.ToolbarContext.OpenAsync(key);

        Assert.IsType(page, vm.CurrentPage);
        Assert.True(vm.CurrentItem!.IsSelected);
    }

    [Fact]
    public void Core_plugin_pages_go_below_devices()
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        MainWindowViewModel vm = CreateShell(f, connection);

        // A core plugin without a page (toolbar only, e.g. System report) gets no rail entry.
        vm.SyncCorePluginPages([new CorePluginInfo { Id = "oadm.ntp", DisplayName = "NTP server" }, new CorePluginInfo { Id = "oadm.system-report", DisplayName = "System report", NoPage = true }]);

        Assert.Equal(["devices", "plugin:oadm.ntp"], vm.NavItems.Select(n => n.Key).ToArray());
        Assert.True(vm.NavItems[1].HasSeparatorBefore);
        Assert.Equal(["logs", "settings", "about"], vm.BottomNavItems.Select(n => n.Key).ToArray());
    }

    [Fact]
    public void Scheduled_tasks_sits_with_the_built_in_entries_not_in_its_group()
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        MainWindowViewModel vm = CreateShell(f, connection);

        vm.SyncCorePluginPages(
        [
            new CorePluginInfo { Id = "oadm.vapix-commander", DisplayName = "VAPIX Commander", Group = "Automation" },
            new CorePluginInfo { Id = "oadm.schedules", DisplayName = "Scheduled tasks", Group = "Automation" },
        ]);

        Assert.Equal(["devices", "plugin:oadm.schedules", "plugin:oadm.vapix-commander"], vm.NavItems.Select(n => n.Key).ToArray());
        Assert.Null(vm.NavItems[1].GroupTitle);
        Assert.False(vm.NavItems[1].HasSeparatorBefore);
        Assert.True(vm.NavItems[2].ShowGroupHeader); // Automation starts below it

        // A second sync (a plugin list change) keeps it in place.
        vm.SyncCorePluginPages(
        [
            new CorePluginInfo { Id = "oadm.ntp", DisplayName = "NTP server", Group = "Servers" },
            new CorePluginInfo { Id = "oadm.vapix-commander", DisplayName = "VAPIX Commander", Group = "Automation" },
            new CorePluginInfo { Id = "oadm.schedules", DisplayName = "Scheduled tasks", Group = "Automation" },
            new CorePluginInfo { Id = "oadm.pki", DisplayName = "PKI", Group = "Security" }, // always on too: above Scheduled tasks
        ]);
        Assert.Equal(["devices", "plugin:oadm.pki", "plugin:oadm.schedules", "plugin:oadm.ntp", "plugin:oadm.vapix-commander"], vm.NavItems.Select(n => n.Key).ToArray());
    }

    [Fact]
    public void Core_plugin_pages_are_grouped_with_a_header_and_empty_groups_are_left_out()
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        MainWindowViewModel vm = CreateShell(f, connection);

        vm.SyncCorePluginPages(
        [
            new CorePluginInfo { Id = "oadm.snapshot-report", DisplayName = "Snapshot report", Group = "Reporting" },
            new CorePluginInfo { Id = "oadm.vpn-fleet", DisplayName = "VPN Fleet", Group = "Security" },
            new CorePluginInfo { Id = "oadm.ntp", DisplayName = "NTP server", Group = "Servers" },
            new CorePluginInfo { Id = "third.party", DisplayName = "Something", Group = "NoSuchGroup" },
            new CorePluginInfo { Id = "oadm.dhcp", DisplayName = "DHCP server", Group = "Servers" },
            new CorePluginInfo { Id = "oadm.hardening", DisplayName = "Hardening scan", Group = "Security" },
        ]);

        NavItemViewModel[] pages = [.. vm.NavItems.Skip(1)];
        Assert.Equal(["NTP server", "DHCP server", "VPN Fleet", "Hardening scan", "Snapshot report", "Something"], pages.Select(p => p.Title).ToArray());
        Assert.Equal(["Servers", "Security", "Reporting", "Extensions"], pages.Where(p => p.ShowGroupHeader).Select(p => p.GroupTitle!).ToArray());
        Assert.Equal([true, false, false, false, false, false], pages.Select(p => p.HasSeparatorBefore).ToArray()); // expanded: headers

        vm.IsNavExpanded = false; // collapsed: a separator at every group start, no headers
        Assert.Equal([true, false, true, false, true, true], pages.Select(p => p.HasSeparatorBefore).ToArray());
        Assert.All(pages, p => Assert.False(p.ShowGroupHeader));
    }

    [Fact]
    public void Rail_is_expanded_by_default_and_the_toggle_is_persisted()
    {
        using var f = new DevicesFixture();
        using var connection = new ServerConnection(f.Api, f.Store, f.Tasks, f.Ui, NullLogger<ServerConnection>.Instance);
        MainWindowViewModel vm = CreateShell(f, connection);

        Assert.True(vm.IsNavExpanded);
        Assert.Equal("Collapse", vm.NavToggleText);

        vm.ToggleNavCommand.Execute(null);

        Assert.False(vm.IsNavExpanded);
        Assert.Equal("Expand", vm.NavToggleText);
        Assert.False(f.Settings.Current.NavRailExpanded);
        Assert.False(CreateShell(f, connection).IsNavExpanded);
    }
}

public sealed class LogsViewModelTests
{
    [Fact]
    public void Level_filter_and_search_narrow_the_live_list()
    {
        var store = new LogStore(new ImmediateUiDispatcher());
        store.Add(new LogEntry(DateTime.Now, "Information", "Connected to server"));
        store.Add(new LogEntry(DateTime.Now, "Warning", "Could not list core plugins"));
        var vm = new LogsViewModel(store);
        store.Add(new LogEntry(DateTime.Now, "Error", "Restart failed on 10.0.0.30"));

        Assert.Equal(3, vm.Entries.Count);
        Assert.Equal("Restart failed on 10.0.0.30", vm.Entries[0].Message);
        // Information is the blue info icon, warnings amber, errors red.
        Assert.Equal([false, false, true], vm.Entries.Select(e => e.IsInfo).ToArray());
        Assert.True(vm.Entries[0].IsError);
        Assert.True(vm.Entries[1].IsWarning);

        vm.SelectedLevel = LogsViewModel.Levels.Single(l => l.Title == "Warnings and errors");
        Assert.Equal(["Error", "Warning"], vm.Entries.Select(e => e.Level).ToArray());
        Assert.Equal("2 of 3 entries", vm.StatusLine);

        vm.SearchText = "core";
        Assert.Equal("Could not list core plugins", Assert.Single(vm.Entries).Message);

        store.Add(new LogEntry(DateTime.Now, "Information", "core plugin page opened"));
        Assert.Single(vm.Entries); // below the level filter

        vm.ClearSearchCommand.Execute(null);
        vm.SelectedLevel = LogsViewModel.Levels[0];
        Assert.Equal(4, vm.Entries.Count);
    }
}
