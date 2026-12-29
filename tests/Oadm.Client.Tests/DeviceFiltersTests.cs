using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;

using Oadm.Client.Controls;
using Oadm.Client.Devices;
using Oadm.Client.Tags;
using Oadm.Contracts.V1;
using Oadm.Sdk.Client.Controls;

namespace Oadm.Client.Tests;

/// <summary>The filters of the Devices page (docs/spec/main-window.md "Filter").</summary>
public sealed class DeviceFiltersTests
{
    private static Device Make(string id, string model, string version, DeviceStatus status = DeviceStatus.Ok, string soc = "Axis Artpec-8", params string[] tags)
    {
        Device device = TestSupport.Device(id, "B8A44F00000" + id, "10.0.0." + id, model, status);
        device.FirmwareVersion = version;
        device.Soc = soc;
        device.Architecture = "aarch64";
        device.Tags.AddRange(tags);
        return device;
    }

    private static DevicesFixture Create()
    {
        var f = new DevicesFixture();
        f.SeedDevices(
            Make("1", "AXIS P3265-V", "11.11.73", tags: ["Lobby", "North"]),
            Make("2", "AXIS P3265-V", "12.5.10", DeviceStatus.Unreachable),
            Make("3", "AXIS M3106-L", "9.80.1", soc: "Ambarella CV25", tags: "North"),
            Make("4", "AXIS Q6135-LE", "", DeviceStatus.Unreachable, soc: ""));
        return f;
    }

    /// <summary>Opens the filter's editor (its values are listed then) and ticks these values.</summary>
    private static void Tick(DevicesFixture f, string filter, params string[] values)
    {
        ValueFilter list = Open(f, filter);
        foreach (string value in values)
        {
            list.Items.Single(i => (string)i.Value! == value).Chosen = true;
        }
    }

    private static ValueFilter Open(DevicesFixture f, string filter)
    {
        DeviceValueFilter opened = f.Devices.Filters[filter];
        opened.Fill(f.Store.Devices.Where(d => d.Matches(f.Devices.SearchText) && f.Devices.Filters.Matches(d, opened)));
        return opened.Values;
    }

    private static string[] Shown(DevicesFixture f) => [.. f.Devices.FilteredDevices.Select(d => d.Id).Order()];

    [Theory]
    [InlineData("Status", "Unreachable", new[] { "2", "4" })]
    [InlineData("Model", "AXIS P3265-V", new[] { "1", "2" })]
    [InlineData("AXIS OS", "11", new[] { "1" })]
    [InlineData("AXIS OS", "Unknown", new[] { "4" })]
    [InlineData("SoC", "CV25", new[] { "3" })]
    [InlineData("Tag", "North", new[] { "1", "3" })]
    [InlineData("Tag", "No tag", new[] { "2", "4" })]
    public void A_filter_shows_only_the_devices_with_the_value(string filter, string value, string[] expected)
    {
        using DevicesFixture f = Create();

        Tick(f, filter, value);

        Assert.Equal(expected, Shown(f));
        Assert.Equal($"{expected.Length} of 4 devices, 0 selected", f.Devices.StatusLine);
        Assert.Equal(expected, f.Devices.ExportRows().Select(d => d.Id).Order());
    }

    [Fact]
    public void Values_of_one_filter_are_alternatives_filters_and_search_all_must_match()
    {
        using DevicesFixture f = Create();

        Tick(f, "AXIS OS", "11", "12");
        Assert.Equal(["1", "2"], Shown(f));

        Tick(f, "Status", "Unreachable");
        Assert.Equal(["2"], Shown(f));

        f.Devices.SearchText = "Q6135";
        Assert.Empty(f.Devices.FilteredDevices);

        f.Devices.SearchText = "";
        f.Devices.Filters.Clear();
        Assert.Equal(["1", "2", "3", "4"], Shown(f));
        Assert.False(f.Devices.IsFiltered);
        Assert.Empty(f.Devices.Filters.Chips.Shown);
        Assert.Equal("4 devices, 0 selected", f.Devices.StatusLine);
    }

    [Fact]
    public void An_editor_counts_what_the_other_filters_show_and_keeps_its_own_values()
    {
        using DevicesFixture f = Create();
        Assert.Equal(["12 (1)", "11 (1)", "9 (1)", "Unknown (1)"], Open(f, "AXIS OS").Items.Select(i => i.Name)); // newest first

        Tick(f, "Status", "Unreachable");

        Assert.Equal(["12 (1)", "Unknown (1)"], Open(f, "AXIS OS").Items.Select(i => i.Name));
        Assert.Equal(["OK (2)", "Unreachable (2)"], Open(f, "Status").Items.Select(i => i.Name));
        Assert.Equal("Status: Unreachable", Assert.Single(f.Devices.Filters.Chips.Shown).Text);
    }

    [Fact]
    public void A_device_that_changes_enters_or_leaves_the_filtered_list()
    {
        using DevicesFixture f = Create();
        Tick(f, "Status", "Unreachable");

        f.Store.Apply(new DeviceChanged { Kind = DeviceChanged.Types.Kind.Updated, Device = Make("2", "AXIS P3265-V", "12.5.10") });
        f.Store.Apply(new DeviceChanged { Kind = DeviceChanged.Types.Kind.Updated, Device = Make("3", "AXIS M3106-L", "9.80.1", DeviceStatus.Unreachable) });
        f.Store.Apply(new DeviceChanged { Kind = DeviceChanged.Types.Kind.Added, Device = Make("5", "AXIS M3215-LVE", "12.5.10") });
        f.Store.Apply(new DeviceChanged { Kind = DeviceChanged.Types.Kind.Added, Device = Make("6", "AXIS M3215-LVE", "12.5.10", DeviceStatus.Unreachable) });

        Assert.Equal(["3", "4", "6"], Shown(f));
        Assert.Equal("3 of 6 devices, 0 selected", f.Devices.StatusLine);
    }

    [Fact]
    public void Selecting_devices_a_filter_hides_clears_the_filter()
    {
        using DevicesFixture f = Create();
        Tick(f, "Status", "Unreachable");

        f.Devices.SelectInGrid(["1"]);

        Assert.False(f.Devices.IsFiltered);
        Assert.Equal(4, f.Devices.FilteredDevices.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_selection_never_moves_to_a_device_nobody_chose(bool grouped)
    {
        await HeadlessSession.Shared.Dispatch(() =>
        {
            using var f = new DevicesFixture();
            f.SeedDevices([.. Enumerable.Range(1, 8).Select(i => Make(i.ToString(System.Globalization.CultureInfo.InvariantCulture), "AXIS P3265-V", "11.11.73"))]);
            f.Devices.Grouping = grouped ? DeviceGrouping.Model : DeviceGrouping.None;
            var window = new Window { Width = 1800, Height = 900, Content = new DevicesView { DataContext = f.Devices } };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Tick(f, "Status", "OK");
            Dispatcher.UIThread.RunJobs();
            void Status(string id, DeviceStatus status)
            {
                f.Store.Apply(new DeviceChanged { Kind = DeviceChanged.Types.Kind.Updated, Device = Make(id, "AXIS P3265-V", "11.11.73", status) });
                Dispatcher.UIThread.RunJobs();
            }

            string[] Selected() => [.. f.Devices.SelectedDevices.Select(d => d.Id).Order()];

            f.Devices.SelectInGrid(["3"]);
            Dispatcher.UIThread.RunJobs();
            Status("3", DeviceStatus.Unreachable); // restarted: it leaves the list
            Assert.Empty(Selected());

            f.Devices.SelectInGrid(["4", "6", "7"]);
            Dispatcher.UIThread.RunJobs();
            Status("1", DeviceStatus.Unreachable); // a row above
            Assert.Equal(["4", "6", "7"], Selected());
            Status("1", DeviceStatus.Ok); // and back
            Assert.Equal(["4", "6", "7"], Selected());
            Status("6", DeviceStatus.Unreachable);
            Assert.Equal(["4", "7"], Selected());

            // Without a filter: another user removes a device.
            f.Devices.Filters.Clear();
            Dispatcher.UIThread.RunJobs();
            f.Store.Apply(new DeviceChanged { Kind = DeviceChanged.Types.Kind.Removed, Device = Make("4", "AXIS P3265-V", "11.11.73") });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["7"], Selected());
            f.Store.Apply(new DeviceChanged { Kind = DeviceChanged.Types.Kind.Removed, Device = Make("7", "AXIS P3265-V", "11.11.73") });
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(Selected());

            // Select in the grid clears what hides the device, and its selection stays.
            Tick(f, "Status", "Unreachable");
            f.Devices.SearchText = "nothing";
            Dispatcher.UIThread.RunJobs();
            f.Devices.SelectInGrid(["2", "5"]);
            Dispatcher.UIThread.RunJobs();
            Assert.False(f.Devices.IsFiltered);
            Assert.Equal(["2", "5"], Selected());
            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public void A_batch_of_status_changes_filters_a_grouped_list_once()
    {
        using DevicesFixture f = Create();
        f.Devices.Grouping = DeviceGrouping.Tag;
        Tick(f, "Status", "OK");
        int lists = 0, groups = 0;
        f.Devices.FilteredDevices.CollectionChanged += (_, _) => lists++;
        f.Devices.TagGrouping.Rows.CollectionChanged += (_, _) => groups++;

        f.Store.ApplyBatch(
        [
            new DeviceChanged { Kind = DeviceChanged.Types.Kind.Updated, Device = Make("1", "AXIS P3265-V", "11.11.73", DeviceStatus.Unreachable, tags: ["Lobby", "North"]) },
            new DeviceChanged { Kind = DeviceChanged.Types.Kind.Updated, Device = Make("2", "AXIS P3265-V", "12.5.10") },
        ]);

        Assert.Equal(["2", "3"], Shown(f));
        Assert.Equal((1, 1), (lists, groups));
    }

    [Fact]
    public void Site_is_a_filter_only_while_the_server_has_sites()
    {
        using DevicesFixture f = Create();
        Assert.DoesNotContain(f.Devices.Filters.Chips.Kinds, k => k.Name == "Site");

        f.Devices.Filters.SetHasSites(true);
        Assert.Contains(f.Devices.Filters.Chips.Kinds, k => k.Name == "Site");
        Tick(f, "Site", DeviceFilters.NoSiteText);
        Assert.True(f.Devices.IsFiltered);

        f.Devices.Filters.SetHasSites(false);
        Assert.False(f.Devices.IsFiltered);
        Assert.DoesNotContain(f.Devices.Filters.Chips.Kinds, k => k.Name == "Site");
    }

    [Fact]
    public void A_chip_names_two_values_and_counts_the_rest_and_a_long_list_has_a_search()
    {
        var filter = new ValueFilter();
        filter.SetItems([.. Enumerable.Range(1, ValueFilter.SearchFrom).Select(i => new KeyValuePair<string, int>("Model " + i, i))]);
        Assert.True(filter.HasSearch);

        foreach (CheckChoice item in filter.Items.Take(4).ToList())
        {
            item.Chosen = true;
        }

        Assert.Equal("Model 1, Model 2 +2", filter.Summary);

        filter.SearchText = "model 10";
        Assert.Equal("Model 10 (10)", Assert.Single(filter.Items).Name);
        Assert.True(filter.IsTicked("Model 1")); // hidden by the search, still ticked
    }

    [Fact]
    public async Task Filtering_works_at_the_device_limit()
    {
        await Task.Yield();
        using var f = new DevicesFixture();
        f.SeedDevices([.. Perf.ClientScale.MakeDevices(Oadm.Sdk.Devices.DeviceLimits.MaxDevices, 0)]);
        int resets = 0;
        f.Devices.FilteredDevices.CollectionChanged += (_, _) => resets++;

        ValueFilter models = Open(f, "Model");
        CheckChoice first = models.Items[0];
        first.Chosen = true;

        Assert.Equal(1, resets); // one change for the whole list
        Assert.All(f.Devices.FilteredDevices, d => Assert.Equal((string)first.Value!, d.Model));
    }

    [Fact]
    public async Task The_filter_menu_adds_a_chip_whose_editor_filters_the_grid()
    {
        string? outDir = Environment.GetEnvironmentVariable("OADM_SCREENSHOT_DIR");
        await HeadlessSession.Shared.Dispatch(() =>
        {
            using DevicesFixture f = Create();
            var window = new Window { Width = 1800, Height = 900, Content = new DevicesView { DataContext = f.Devices } };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            FilterButton button = window.GetVisualDescendants().OfType<FilterButton>().Single();
            Assert.Equal(["Status", "Model", "Device type", "AXIS OS", "SoC", "Architecture", "Tag"], button.Entries.Select(e => (string)e.Header!));

            FilterKind kind = f.Devices.Filters.Chips.Kinds.Single(k => k.Name == "AXIS OS");
            f.Devices.Filters.Chips.AddCommand.Execute(kind);
            Dispatcher.UIThread.RunJobs();
            FilterBar bar = window.GetVisualDescendants().OfType<FilterBar>().Single();
            Assert.True(bar.ChipOf(kind)!.Editor.IsOpen);
            ValueFilter values = f.Devices.Filters["AXIS OS"].Values;
            Assert.Equal(4, values.Items.Count); // filled when it opened
            Capture("filter-editor.png");

            values.Items[0].Chosen = true;
            values.Items[1].Chosen = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["1", "2"], Shown(f));
            Assert.Equal("AXIS OS: 12, 11", kind.Text);
            Assert.Empty(f.Devices.SelectedDevices); // the grid never selects a row by itself
            Assert.Equal(["1", "2"], f.Devices.ExportRows().Select(d => d.Id).Order());
            bar.ChipOf(kind)!.Editor.Hide();
            Dispatcher.UIThread.RunJobs();
            Capture("filter-set.png");

            // A selected device a search hides is no longer selected, and no other one takes its place; also grouped by tag.
            foreach (bool grouped in new[] { false, true })
            {
                f.Devices.Filters.Clear();
                f.Devices.Grouping = grouped ? DeviceGrouping.Tag : DeviceGrouping.None;
                Dispatcher.UIThread.RunJobs();
                f.Devices.SelectInGrid(["3"]);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("3", Assert.Single(f.Devices.SelectedDevices).Id);
                Tick(f, "AXIS OS", "11", "12");
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(f.Devices.SelectedDevices);
            }

            window.Close();

            void Capture(string name)
            {
                if (!string.IsNullOrEmpty(outDir))
                {
                    Directory.CreateDirectory(outDir);
                    window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
        }, CancellationToken.None);
    }
}
