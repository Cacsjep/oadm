using Oadm.Core.Auth;
using Oadm.Core.Devices;
using Oadm.Core.MyAxis;
using Oadm.Core.Security;
using Oadm.Sdk.Devices;
using Oadm.Server.AddDevices;
using Oadm.Server.Tests.Support;

using Proto = Oadm.Contracts.V1;
using SdkDeviceStatus = Oadm.Sdk.Devices.DeviceStatus;

namespace Oadm.Server.Tests.MyAxis;

/// <summary>
/// Loan cameras in OADM (docs/spec/development-center.md "Loan cameras in OADM"): added like Add manually at the loan's
/// HTTPS address with the loan's own login (never in the credential list), the tags and the RTSP port; a device at that
/// address or with that serial keeps its record; removed like Remove device, audited with the source.
/// </summary>
public sealed class LoanCameraTests
{
    private const string Host = "195.60.68.14";
    private const string LoanPassword = "Loan-Pass-77";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static LoanCamera Camera(int https = 43108, int rtsp = 33108) => new($"https://{Host}:{https}", "VLTuser", LoanPassword, rtsp);

    private static async Task<TestServerHost> StartAsync(int serial = 1)
    {
        var network = new FakeAxisNetwork();
        var camera = network.Add(Host, FakeSerials.Make(serial), LoanPassword);
        camera.User = "VLTuser";
        camera.ServesHttps = true;
        camera.ServesHttp = false;
        return await TestServerHost.StartAsync(network);
    }

    [Fact]
    public async Task TheLoanCameraIsAddedAtItsHttpsAddressWithItsOwnLoginTagsAndRtspPort()
    {
        await using var host = await StartAsync();
        var adder = host.Get<DeviceAutoAddService>();

        var outcome = await adder.AddLoanCameraAsync(Camera(), ["Virtual Loan"], "Virtual Loan", "anna", Ct);

        Assert.Equal(DeviceAutoAddResult.Added, outcome.Result);
        var device = (await host.Get<DeviceRepository>().GetAsync(outcome.DeviceId!.Value, Ct))!;
        Assert.Equal(Host + ":43108", device.Address);
        Assert.Equal(DeviceScheme.Https, device.Scheme);
        Assert.Equal(SdkDeviceStatus.Ok, device.Status);
        Assert.Contains("Virtual Loan", device.Tags);
        var stored = await host.Get<CredentialStore>().GetAsync(device.Id, Ct);
        Assert.Equal(("VLTuser", LoanPassword), (stored!.UserName, stored.Password));
        Assert.Empty(await host.Get<CredentialListStore>().ListAsync(Ct)); // never in the credential list
        Assert.Equal(33108, await host.Get<IDeviceEventStreams>().GetRtspPortAsync(device.Id, Ct));
        Assert.All(host.Network[Host].CredentialRequests, r => Assert.Equal("https", r.Scheme));

        var entries = (await host.Audit.ListAsync(new Proto.ListAuditRequest())).Entries;
        Assert.Contains(entries, e => e.Action == AuditActions.LoanCameraAdded && e.UserName == "anna");
        Assert.DoesNotContain(entries, e => (e.Target + e.Detail).Contains(LoanPassword, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADeviceAtTheAddressOrWithTheSerialKeepsItsRecord()
    {
        await using var host = await StartAsync();
        var adder = host.Get<DeviceAutoAddService>();
        var first = await adder.AddLoanCameraAsync(Camera(), [], "Virtual Loan", "anna", Ct);

        var sameAddress = await adder.AddLoanCameraAsync(Camera(), ["Other"], "Virtual Loan", "anna", Ct);
        var sameSerial = await adder.AddLoanCameraAsync(Camera(https: 41060, rtsp: 31060), [], "Virtual Loan", "anna", Ct);

        Assert.Equal((DeviceAutoAddResult.AlreadyManaged, first.DeviceId), (sameAddress.Result, sameAddress.DeviceId));
        Assert.Equal((DeviceAutoAddResult.AlreadyManaged, first.DeviceId), (sameSerial.Result, sameSerial.DeviceId));
        Assert.Single(await host.Get<DeviceRepository>().ListDevicesAsync(Ct));
        Assert.DoesNotContain("Other", (await host.Get<DeviceRepository>().GetAsync(first.DeviceId!.Value, Ct))!.Tags);
    }

    [Fact]
    public async Task CorePluginPagesAndTasksGetTheSameLoanCalls()
    {
        await using var host = await TestServerHost.StartAsync();

        var services = host.Get<MyAxisServices>();

        // Without them the Development Center's pages say the server cannot reach the Axis services.
        Assert.Same(services, host.Get<Oadm.Core.Plugins.CorePluginHost>().AxisServices);
        Assert.Same(services, host.Get<Oadm.Core.Tasks.TaskEngineOptions>().AxisServices);
    }

    [Fact]
    public async Task NothingIsAddedWhenNoAxisDeviceAnswers()
    {
        await using var host = await TestServerHost.StartAsync();

        var outcome = await host.Get<DeviceAutoAddService>().AddLoanCameraAsync(Camera(), [], "Virtual Loan", "anna", Ct);

        Assert.Equal(DeviceAutoAddResult.Unreachable, outcome.Result);
        Assert.Empty(await host.Get<DeviceRepository>().ListDevicesAsync(Ct));
    }

    [Theory]
    [InlineData("http://195.60.68.14:11060")]
    [InlineData("195.60.68.14:41060")]
    [InlineData("https://195.60.68.14")]
    [InlineData("https://cam.example.com:41060")]
    public async Task OnlyAnHttpsAddressWithAPortIsTaken(string address)
    {
        await using var host = await StartAsync();

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            host.Get<DeviceAutoAddService>().AddLoanCameraAsync(new LoanCamera(address, "VLTuser", LoanPassword, 33108), [], "Virtual Loan", "anna", Ct));
        Assert.Equal(0, host.Network[Host].Requests);
    }

    [Fact]
    public async Task RemoveTakesTheDeviceAndItsRtspPortAwayAndIsAudited()
    {
        await using var host = await StartAsync();
        IDeviceAutoAdd autoAdd = host.Get<DeviceAutoAddService>();
        var added = await host.Get<DeviceAutoAddService>().AddLoanCameraAsync(Camera(), [], "Virtual Loan", "anna", Ct);
        var id = added.DeviceId!.Value;

        Assert.True(await autoAdd.RemoveAsync(id, "Virtual Loan ended", Ct));

        Assert.Null(await host.Get<DeviceRepository>().GetAsync(id, Ct));
        Assert.Null(await host.Get<IDeviceEventStreams>().GetRtspPortAsync(id, Ct));
        var entries = (await host.Audit.ListAsync(new Proto.ListAuditRequest())).Entries;
        Assert.Contains(entries, e => e.Action == AuditActions.DevicesRemoved && e.Detail.StartsWith("Virtual Loan ended:", StringComparison.Ordinal));
        Assert.False(await autoAdd.RemoveAsync(id, "Virtual Loan ended", Ct));
        Assert.False(await autoAdd.RemoveAsync(Guid.NewGuid(), "Virtual Loan ended", Ct));
    }
}
