using System.ComponentModel;

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;

using NSubstitute;

using Oadm.Client.Devices;
using Oadm.Client.Tests.Perf;
using Oadm.Contracts.V1;

using Xunit.Abstractions;

namespace Oadm.Client.Tests;

/// <summary>Context menu "Copy address" and "Copy MAC address".</summary>
public sealed class DeviceCopyTests
{
    private static DevicesFixture CreateWithDevices()
    {
        var f = new DevicesFixture();
        f.SeedDevices(
            TestSupport.Device("1", "B8A44F631339", "10.0.0.48", "AXIS P3265-V"),
            TestSupport.Device("2", "ACCC8E0A1B2C", "10.0.0.21", "AXIS M3106-L Mk II"),
            TestSupport.Device("3", "B8A44F2E7A90", "cam.example.local", "AXIS P1468-LE"));
        return f;
    }

    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    [Fact]
    public void Both_entries_follow_Open_web_interface_with_the_copy_icon()
    {
        using DevicesFixture f = CreateWithDevices();
        f.Select("1");

        Assert.Equal(["Open web interface", "Copy address", "Copy MAC address", "Refresh"], f.Devices.ContextMenuEntries.Select(e => e.Header).Take(4));
        Assert.Equal(["copy", "copy"], f.Devices.ContextMenuEntries.Skip(1).Take(2).Select(e => e.IconKey));
        Assert.Same(f.Devices.CopyAddressCommand, f.Devices.ContextMenuEntries[1].Command);
        Assert.Same(f.Devices.CopyMacAddressCommand, f.Devices.ContextMenuEntries[2].Command);
    }

    [Fact]
    public async Task One_device_copies_its_address_and_the_MAC_as_the_column_shows_it()
    {
        using DevicesFixture f = CreateWithDevices();
        f.Select("3");

        await f.Devices.CopyAddressCommand.ExecuteAsync(null);
        await f.Devices.CopyMacAddressCommand.ExecuteAsync(null);

        await f.Clipboard.Received(1).SetTextAsync("cam.example.local");
        await f.Clipboard.Received(1).SetTextAsync(f.Store.Find("3")!.Serial);
    }

    [Fact]
    public async Task Several_devices_copy_one_per_line_in_grid_order_not_selection_order()
    {
        using DevicesFixture f = CreateWithDevices();
        f.Select("3", "1");

        await f.Devices.CopyAddressCommand.ExecuteAsync(null);

        await f.Clipboard.Received(1).SetTextAsync(Lines("10.0.0.48", "cam.example.local"));
    }

    [Fact]
    public async Task The_order_of_the_view_wins_and_devices_it_does_not_show_come_last()
    {
        using DevicesFixture f = CreateWithDevices();
        DeviceRowViewModel first = f.Store.Find("1")!;
        DeviceRowViewModel second = f.Store.Find("2")!;

        // Grouped by tag a device shows once per tag; device 3 sits in a collapsed group.
        f.Devices.ShownOrder = () => [second, first, second];
        f.Select("1", "2", "3");

        await f.Devices.CopyAddressCommand.ExecuteAsync(null);

        await f.Clipboard.Received(1).SetTextAsync(Lines("10.0.0.21", "10.0.0.48", "cam.example.local"));
    }

    [Fact]
    public async Task Without_a_selection_nothing_is_copied()
    {
        using DevicesFixture f = CreateWithDevices();

        Assert.False(f.Devices.CopyAddressCommand.CanExecute(null));
        await f.Devices.CopyAddressCommand.ExecuteAsync(null);

        await f.Clipboard.DidNotReceive().SetTextAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task The_sorted_grid_decides_the_order()
    {
        HeadlessUnitTestSession session = HeadlessSession.Shared;
        bool done = await session.Dispatch(async () =>
        {
            using DevicesFixture f = CreateWithDevices();
            var view = new DevicesView { DataContext = f.Devices };
            var window = new Window { Width = 1200, Height = 600, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            DataGrid grid = view.GetVisualDescendants().OfType<DataGrid>().First(g => g.Name == "DeviceGrid");
            grid.Columns.First(c => c.Header as string == "Model").Sort(ListSortDirection.Ascending);
            Dispatcher.UIThread.RunJobs();
            f.Select("1", "2", "3");

            await f.Devices.CopyAddressCommand.ExecuteAsync(null);

            // By model: M3106, P1468, P3265.
            await f.Clipboard.Received(1).SetTextAsync(Lines("10.0.0.21", "cam.example.local", "10.0.0.48"));
            window.Close();
            return true;
        }, CancellationToken.None);
        Assert.True(done);
    }

    [Fact]
    public async Task Every_selected_device_of_100000_is_copied_once()
    {
        using DevicesFixture f = CreateWithAllDevices();
        string? copied = null;
        f.Clipboard.SetTextAsync(Arg.Do<string>(t => copied = t)).Returns(true);
        f.Devices.SelectedDevices.ReplaceAll(f.Store.Devices);

        await f.Devices.CopyMacAddressCommand.ExecuteAsync(null);

        Assert.NotNull(copied);
        string[] lines = copied.Split(Environment.NewLine);
        Assert.Equal(ClientScale.Devices, lines.Length);
        Assert.Equal(ClientScale.Devices, lines.Distinct(StringComparer.Ordinal).Count());
    }

    internal static DevicesFixture CreateWithAllDevices()
    {
        var f = new DevicesFixture();
        f.SeedDevices([.. Enumerable.Range(0, ClientScale.Devices).Select(i => TestSupport.Device(
            i.ToString(System.Globalization.CultureInfo.InvariantCulture),
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"ACCC8E{i:X6}"),
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"10.{i / 65536}.{i / 256 % 256}.{i % 256}"),
            "AXIS P3265-V",
            DeviceStatus.Ok))]);
        return f;
    }
}

/// <summary>Copying 100,000 selected devices stays fast.</summary>
[Trait("Category", "Perf")]
public sealed class DeviceCopyScaleTests(ITestOutputHelper output)
{
    [Fact]
    public void Copy_addresses_of_100000_devices()
    {
        using DevicesFixture f = DeviceCopyTests.CreateWithAllDevices();
        f.Devices.SelectedDevices.ReplaceAll(f.Store.Devices);

        ClientScale.Measure(output, $"Copy {ClientScale.Devices:N0} addresses", TimeSpan.FromSeconds(1), () =>
            f.Devices.CopyAddressCommand.Execute(null));
    }
}
