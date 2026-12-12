using System.Diagnostics;

using Microsoft.Extensions.Time.Testing;

using Oadm.Plugins.Acap;
using Oadm.Plugins.AppManagement.Client;
using Oadm.Plugins.AppManagement.Reading;
using Oadm.Sdk.Testing;

using Xunit.Abstractions;

namespace Oadm.Plugins.AppManagement.Tests;

/// <summary>The most devices (DeviceLimits.MaxDevices) with ten applications each: the page stays fast.</summary>
public sealed class ScaleTests(ITestOutputHelper output)
{
    private const int Count = Oadm.Sdk.Devices.DeviceLimits.MaxDevices;

    [Fact]
    [Trait("Category", "Perf")]
    public void A_hundred_thousand_devices_with_ten_applications_filter_search_summarize_and_select_all_within_budget()
    {
        var devices = new List<DeviceApps>(Count);
        for (var i = 0; i < Count; i++)
        {
            var apps = Enumerable.Range(0, 10).Select(n => Samples.App(
                "app" + n,
                "Application " + n,
                version: "1." + ((i + n) % 7),
                status: (i + n) % 5 == 0 ? "Stopped" : "Running",
                license: (i + n) % 11 == 0 ? "Missing" : "Valid",
                expires: (i + n) % 13 == 0 ? "2026-10-30" : "2027-09-18",
                bundled: n == 0)).ToArray();
            devices.Add(Samples.Device($"10.{i / 65536}.{i / 256 % 256}.{i % 256}", apps));
        }

        var ctx = new FakePageContext();
        using var vm = new ApplicationsViewModel(ctx, new FakeTimeProvider(new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero)));

        var watch = Stopwatch.StartNew();
        vm.ApplyRows(devices);
        var load = watch.Elapsed;
        Assert.Equal(9 * Count, vm.DeviceRows.Count); // app0 is preinstalled

        watch.Restart();
        vm.HideAxisApps = false;
        Assert.Equal(10 * Count, vm.DeviceRows.Count);
        var unfiltered = watch.Elapsed;

        watch.Restart();
        vm.SelectedStatus = ApplicationsViewModel.StatusChoices.Single(c => c.Value == AppStatusFilter.NotRunning);
        Assert.Equal(2 * Count, vm.DeviceRows.Count); // (i + n) % 5 == 0
        var filter = watch.Elapsed;

        watch.Restart();
        vm.SearchText = "Application 3";
        Assert.Equal(Count / 5, vm.DeviceRows.Count);
        var search = watch.Elapsed;

        vm.SearchText = string.Empty;
        vm.SelectedStatus = ApplicationsViewModel.StatusChoices[0];
        watch.Restart();
        vm.SetSelectedDevices(vm.Devices);
        Assert.Equal(10 * Count, vm.SelectedApps.Count);
        vm.SetDeviceSelection(vm.SelectedApps);
        var items = vm.TargetApplications();
        var targets = vm.TargetDevices();
        var selectAll = watch.Elapsed;
        Assert.Equal(Count, vm.Devices.Count);
        Assert.Equal(10, items.Count);
        Assert.Equal(Count, targets.Count);
        Assert.All(vm.Devices.Take(100), d => Assert.Equal("Not available", d.DeveloperModeText)); // AXIS OS 12: the column is per row, no extra pass
        Assert.True(vm.TurnOnDeveloperModeCommand.CanExecute(null)); // Turn on Developer Mode for every selected device

        output.WriteLine($"load {load.TotalMilliseconds:F0} ms, all rows {unfiltered.TotalMilliseconds:F0} ms, filter {filter.TotalMilliseconds:F0} ms, search {search.TotalMilliseconds:F0} ms, select all {selectAll.TotalMilliseconds:F0} ms");
        Assert.True(load < TimeSpan.FromSeconds(12), $"load took {load.TotalMilliseconds:F0} ms");
        Assert.True(unfiltered < TimeSpan.FromSeconds(3), $"all rows took {unfiltered.TotalMilliseconds:F0} ms");
        Assert.True(filter < TimeSpan.FromSeconds(3), $"filter took {filter.TotalMilliseconds:F0} ms");
        Assert.True(search < TimeSpan.FromSeconds(3), $"search took {search.TotalMilliseconds:F0} ms");
        Assert.True(selectAll < TimeSpan.FromSeconds(3), $"select all took {selectAll.TotalMilliseconds:F0} ms");
    }

    [Fact]
    [Trait("Category", "Perf")]
    public async Task A_hundred_thousand_devices_are_checked_for_an_install_and_matched_to_license_keys_within_budget()
    {
        var devices = new List<DeviceApps>(Count);
        var keys = new List<(string, byte[])>(LicenseKeySet.MaxKeys);
        for (var i = 0; i < Count; i++)
        {
            var app = Samples.App("hello", "Hello World", i % 3 == 0 ? "1.0.0" : "1.2.0", license: "Missing", vendor: "Acme") with { ApplicationId = "415090" };
            var device = Samples.Device($"10.{i / 65536}.{i / 256 % 256}.{i % 256}", app) with
            {
                Mac = "B8A44F" + i.ToString("X6", System.Globalization.CultureInfo.InvariantCulture),
                Architecture = i % 2 == 0 ? "aarch64" : "armv7hf",
            };
            devices.Add(device);
            if (i % 3 == 0 && keys.Count < LicenseKeySet.MaxKeys) // one run takes at most 10,000 keys
            {
                keys.Add(("k" + i, System.Text.Encoding.UTF8.GetBytes($"<LicenseKey><ApplicationID>415090</ApplicationID><ExpirationDate>2027-09-18</ExpirationDate><DeviceID>{device.Mac}</DeviceID><Signature>x</Signature></LicenseKey>")));
            }
        }

        var dir = Path.Combine(Path.GetTempPath(), "oadm-app-scale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var eap = Path.Combine(dir, "hello.eap");
            await File.WriteAllBytesAsync(eap, Oadm.Plugins.Acap.Tests.EapBuilder.FromManifest(Oadm.Plugins.Acap.Tests.EapBuilder.Manifest()));
            var install = new InstallAppsViewModel(new FakePageContext(), devices);

            var watch = Stopwatch.StartNew();
            await install.LoadFilesAsync([eap]);
            var check = watch.Elapsed;
            Assert.Equal(Count / 2, install.FitCount); // aarch64 only

            var rows = devices.SelectMany(d => AppRow.For(d, Samples.Today).Apps).ToList();
            var licenses = new InstallLicensesViewModel(new FakePageContext(), rows, () => Samples.Today);
            watch.Restart();
            licenses.ApplyKeys(LicenseKeySet.Read(keys), keys.Count);
            var request = licenses.BuildRequest();
            var match = watch.Elapsed;
            Assert.Equal(10_000, licenses.FitCount);
            Assert.Equal(10_000, Assert.Single(request.Items).LicenseKeys!.Count);

            output.WriteLine($"install check {check.TotalMilliseconds:F0} ms, license match and request {match.TotalMilliseconds:F0} ms");
            Assert.True(check < TimeSpan.FromSeconds(5), $"install check took {check.TotalMilliseconds:F0} ms");
            Assert.True(match < TimeSpan.FromSeconds(5), $"license match took {match.TotalMilliseconds:F0} ms");
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    [Trait("Category", "Perf")]
    public async Task A_hundred_thousand_rows_load_page_by_page_within_budget()
    {
        var ctx = new FakeCoreContext();
        var repository = new IndexedDevices();
        for (var i = 0; i < Count; i++)
        {
            repository.Add(Samples.ManagedDevice($"10.{i / 65536}.{i / 256 % 256}.{i % 256}", applicationApi: false));
        }

        // The host answers a device by id from its cache; the call over an indexed repository does the same.
        var call = FakeCallContext.Over(repository);
        var jobs = new FakePluginJobs();
        await using var service = new AppReadService(ctx, new AppManagementOptions { Time = new FakeTimeProvider(), EventInterval = TimeSpan.FromHours(1) });
        await service.ReadAsync(call, jobs, new ReadRequest { All = true }, CancellationToken.None);
        await Eventually.TrueAsync(() => !service.GetState(call).Reading, "the read ended");

        var watch = Stopwatch.StartNew();
        var rows = new List<Guid>(repository.Count);
        int? skip = 0;
        var pages = 0;
        while (skip is { } at)
        {
            var page = await service.GetRowsAsync(call, new RowsRequest { Skip = at }, CancellationToken.None);
            rows.AddRange(page.Devices.Select(r => r.DeviceId));
            skip = page.Next;
            pages++;
        }

        var load = watch.Elapsed;
        Assert.Equal(Count / AppManagementInfo.RowsPerPage, pages);
        Assert.Equal(repository.Ids.Order(), rows);
        output.WriteLine($"{rows.Count:N0} rows in {pages} pages: {load.TotalMilliseconds:F0} ms");
        Assert.True(load < TimeSpan.FromSeconds(1), $"the paged load took {load.TotalMilliseconds:F0} ms");
    }

    /// <summary>Devices by id in O(1), like the host's device cache.</summary>
    private sealed class IndexedDevices : Oadm.Sdk.Devices.IDeviceRepository
    {
        private readonly Dictionary<Guid, Oadm.Sdk.Devices.IDeviceInfo> _byId = [];
        private readonly List<Oadm.Sdk.Devices.IDeviceInfo> _all = [];

        public int Count => _all.Count;

        public IEnumerable<Guid> Ids => _byId.Keys;

        public void Add(FakeDevice device)
        {
            _byId.Add(device.Id, device);
            _all.Add(device);
        }

        public Task<IReadOnlyList<Oadm.Sdk.Devices.IDeviceInfo>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Oadm.Sdk.Devices.IDeviceInfo>>([.. _all]);

        public Task<Oadm.Sdk.Devices.IDeviceInfo?> FindAsync(Guid id, CancellationToken ct) => Task.FromResult(_byId.GetValueOrDefault(id));
    }
}
