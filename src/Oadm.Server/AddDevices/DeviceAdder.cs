using System.Net;

using Oadm.Core.Devices;
using Oadm.Core.Discovery;
using Oadm.Core.Security;
using Oadm.Core.Vapix;
using Oadm.Sdk.Devices;
using Oadm.Server.Discovery;
using Oadm.Server.Mapping;
using Oadm.Sdk.Vapix;

using SdkDeviceStatus = Oadm.Sdk.Devices.DeviceStatus;

namespace Oadm.Server.AddDevices;

/// <summary>
/// Stores one discovered device as a managed device, shared by the add page (<see cref="AddDevicesGrpcService.Commit"/>)
/// and the automatic add of core plugins (<see cref="DeviceAutoAddService"/>): serial unique, address per
/// <see cref="ChooseAddress"/>, certificate pin from the probe, first root password on a factory-default device when one
/// is given (HTTPS when offered, POST body only), else the credential that worked, verified with one authenticated call
/// (wrong credentials still add the device, status Credentials required). The caller queues the first full refresh. A device
/// stored as Password not set is reported to <see cref="FactoryNewDeviceNotices"/> (Provisioning).
/// </summary>
public sealed partial class DeviceAdder(
    DeviceRepository devices,
    CredentialStore credentials,
    VapixClientFactory clients,
    IVapixConnector connector,
    VapixProbe probe,
    ILogger<DeviceAdder> logger,
    FactoryNewDeviceNotices? factoryNew = null)
{
    /// <summary>True when OADM manages the serial already (any user's device: "already added" is an accepted existence leak).</summary>
    public async Task<bool> IsManagedAsync(string serial, CancellationToken ct) =>
        await devices.FindBySerialAsync(serial, ct).ConfigureAwait(false) is not null;

    /// <summary>
    /// The managed device with the serial, or null. For the add page's "already added" only: the caller checks it against the
    /// user's view before it shows anything of it.
    /// </summary>
    public Task<Device?> FindManagedAsync(string serial, CancellationToken ct) => devices.FindBySerialAsync(serial, ct);

    /// <summary>True when adding the serials that OADM does not manage yet would go over the device limit.</summary>
    public async Task<bool> WouldExceedLimitAsync(IEnumerable<string> serials, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(serials);
        var managed = await devices.ListSerialsAsync(ct).ConfigureAwait(false);
        return WouldExceedLimit(managed, serials);
    }

    /// <summary>The serials of every managed device, read once (a large add checks "managed already" and the limit with it).</summary>
    public Task<IReadOnlySet<string>> ManagedSerialsAsync(CancellationToken ct) => devices.ListSerialsAsync(ct);

    /// <summary><see cref="WouldExceedLimitAsync"/> with the serials of <see cref="ManagedSerialsAsync"/>.</summary>
    public bool WouldExceedLimit(IReadOnlySet<string> managed, IEnumerable<string> serials)
    {
        ArgumentNullException.ThrowIfNull(managed);
        ArgumentNullException.ThrowIfNull(serials);
        var newOnes = serials.Select(DeviceSerial.Normalize).Distinct(StringComparer.Ordinal).Count(serial => !managed.Contains(serial));
        return managed.Count + newOnes > devices.MaxDevices;
    }

    /// <summary>
    /// Adds the device. <paramref name="probed"/> is the anonymous probe the caller already ran (null: probed here).
    /// <paramref name="addedBy"/> is who adds it (docs/spec/device-scope.md, Model "On the device"): all devices (a user with
    /// all devices, the server itself) or the user's device group; never none. Returns null when the serial is managed already.
    /// </summary>
    public async Task<(Guid Id, SdkDeviceStatus Status)?> AddAsync(
        DiscoveredDevice found,
        bool useHostName,
        string? initialPassword,
        DeviceCredentials? deviceCredentials,
        string serverName,
        Oadm.Core.Auth.DeviceScope addedBy,
        CancellationToken ct,
        VapixProbeResult? probed = null,
        string? initialUserName = null)
    {
        ArgumentNullException.ThrowIfNull(found);
        if (addedBy.IsNone)
        {
            throw new InvalidOperationException("A device is added by a user with all devices or with a device group.");
        }

        var addedByAll = addedBy.AllDevices;
        var addedByGroup = addedBy.EffectiveGroupId;
        if (await devices.FindBySerialAsync(found.Serial, ct).ConfigureAwait(false) is not null)
        {
            LogSkippedManaged(found.Serial);
            return null;
        }

        probed ??= await TryProbeAsync(found, ct).ConfigureAwait(false);
        var (address, hostName) = ChooseAddress(found, useHostName);
        var scheme = probed?.Scheme ?? found.Scheme ?? Uri.UriSchemeHttps;
        var factoryDefault = IsFactoryDefault(found, probed);

        Device device;
        try
        {
            device = await devices.AddAsync(
                new Device
                {
                    Serial = found.Serial,
                    Address = address,
                    SiteId = found.Route.SiteId,
                    UseHostName = !IPAddress.TryParse(EnteredAddress.TryParse(address, out var parsed, out _) ? parsed!.Host : address, out _),
                    HostName = hostName,
                    Model = probed?.Model ?? found.Model,
                    FirmwareVersion = probed?.FirmwareVersion ?? found.FirmwareVersion,
                    ProductType = probed?.ProductType ?? found.ProductType,
                    Category = DeviceCategoryMapper.Map(probed?.ProductType ?? found.ProductType),
                    Scheme = Mappers.ToDeviceScheme(scheme),
                    CertFingerprintSha256 = scheme == Uri.UriSchemeHttps ? probed?.CertificateFingerprint : null,
                    ServerName = serverName,
                    Status = probed is null ? SdkDeviceStatus.Unreachable : SdkDeviceStatus.Unknown,
                    AddedByAllDevices = addedByAll,
                    AddedByGroupId = addedByGroup,
                },
                ct).ConfigureAwait(false);
        }
        catch (DuplicateDeviceException)
        {
            LogSkippedManaged(found.Serial);
            return null;
        }

        SdkDeviceStatus status;
        BasicDeviceInfo? info = null;
        if (factoryDefault)
        {
            (status, info) = initialPassword is null
                ? (SdkDeviceStatus.PasswordNotSet, null)
                : await SetInitialPasswordAsync(device, initialUserName ?? DeviceFirstUser.Root, initialPassword, probed?.FirmwareVersion, ct).ConfigureAwait(false);
        }
        else if (deviceCredentials is not null)
        {
            await credentials.SetAsync(device.Id, deviceCredentials.UserName.Trim(), deviceCredentials.Password, ct).ConfigureAwait(false);
            (status, info) = await VerifyAsync(device.Id, ct).ConfigureAwait(false);
        }
        else
        {
            status = probed is null ? SdkDeviceStatus.Unreachable : SdkDeviceStatus.CredentialsRequired;
        }

        // The verified login read the device information: model, firmware and category at once, not only after the
        // queued refresh (a device that tells nothing anonymously, e.g. 401 with the realm only, is Unknown until then and
        // would be offered live video).
        var stored = await devices.UpdateAsync(device.Id, d => Apply(d, status, info), ct).ConfigureAwait(false);
        LogAdded(device.Serial, device.Address, status);
        if (status == SdkDeviceStatus.PasswordNotSet && stored is not null)
        {
            factoryNew?.Report(stored, added: true); // Provisioning starts its task for it
        }

        return (device.Id, status);
    }

    /// <summary>The anonymous probe of a discovered device; null when it does not answer or another serial answers.</summary>
    public async Task<VapixProbeResult?> TryProbeAsync(DiscoveredDevice found, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(found);
        try
        {
            string[]? schemes = found.EnteredAddress is not null && found.Scheme is not null ? [found.Scheme] : null;
            var result = await probe.ProbeAsync(found.ConnectAddress, ct, schemes, route: found.Route).ConfigureAwait(false);
            if (result is not null && !string.Equals(result.Serial, found.Serial, StringComparison.OrdinalIgnoreCase))
            {
                LogSerialMismatch(found.ConnectAddress, found.Serial, result.Serial);
                return null;
            }

            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogProbeFailed(found.ConnectAddress, ex.Message);
            return null;
        }
    }

    public static bool IsFactoryDefault(DiscoveredDevice found, VapixProbeResult? probed)
    {
        ArgumentNullException.ThrowIfNull(found);
        return probed?.IsFactoryDefault ?? found.Status == DiscoveredDeviceStatus.PasswordNotSet;
    }

    /// <summary>
    /// The connection address and the DNS name kept with the device: the entered address of "Add manually" or an imported line
    /// as typed; otherwise the verified DNS name (<see cref="DiscoveredDevice.DnsName"/>) when the page asks for DNS names
    /// (<paramref name="useDnsName"/>) and the device has one, else the IP address. mDNS ".local" names are never used.
    /// </summary>
    public static (string Address, string? HostName) ChooseAddress(DiscoveredDevice found, bool useDnsName)
    {
        ArgumentNullException.ThrowIfNull(found);
        if (!string.IsNullOrWhiteSpace(found.EnteredAddress))
        {
            var host = EnteredAddress.TryParse(found.EnteredAddress, out var entered, out _) ? entered!.Host : null;
            var isName = host is not null && !IPAddress.TryParse(host, out _);
            return (found.EnteredAddress, isName ? host : null);
        }

        var dnsName = Oadm.Core.Discovery.SystemDnsNameLookup.Normalize(found.DnsName);
        return (useDnsName && dnsName is not null ? dnsName : found.Address.ToString(), dnsName);
    }

    private async Task<(SdkDeviceStatus Status, BasicDeviceInfo? Info)> SetInitialPasswordAsync(Device device, string userName, string password, string? firmwareVersion,
        CancellationToken ct)
    {
        // firmwareVersion is what the camera itself answered; unknown refuses a user other than root before any write.
        if (!DeviceFirstUser.IsAllowedOn(userName, firmwareVersion))
        {
            LogInitialPasswordFailed(device.Serial, DeviceFirstUser.NeedsRoot);
            return (SdkDeviceStatus.PasswordNotSet, null);
        }

        var scheme = Mappers.ToSchemeString(device.Scheme);
        try
        {
            using (var anonymous = connector.Connect(Oadm.Core.Sites.DeviceConnections.For(device)))
            {
                // HTTPS when the device offers it (the probe tries it first); plain HTTP only as a fallback.
                await anonymous.SetInitialPasswordAsync(userName, password, ct, allowPlainHttp: scheme == Uri.UriSchemeHttp).ConfigureAwait(false);
            }

            await credentials.SetAsync(device.Id, userName, password, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogInitialPasswordFailed(device.Serial, ex.Message);
            var status = DeviceStatusClassifier.FromException(ex);
            return (status is SdkDeviceStatus.Unreachable or SdkDeviceStatus.CertificateChanged or SdkDeviceStatus.SiteOffline ? status : SdkDeviceStatus.PasswordNotSet, null);
        }

        return await VerifyAsync(device.Id, ct).ConfigureAwait(false);
    }

    /// <summary>One authenticated call with the stored credentials; its device information when it worked.</summary>
    private async Task<(SdkDeviceStatus Status, BasicDeviceInfo? Info)> VerifyAsync(Guid deviceId, CancellationToken ct)
    {
        try
        {
            var client = await clients.GetClientAsync(deviceId, ct).ConfigureAwait(false);
            return (SdkDeviceStatus.Ok, await client.GetBasicDeviceInfoAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (DeviceStatusClassifier.FromException(ex), null);
        }
    }

    /// <summary>The status after the add, and what the verified login read (like the poll: empty values change nothing).</summary>
    private static void Apply(Device device, SdkDeviceStatus status, BasicDeviceInfo? info)
    {
        device.Status = status;
        if (info is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(info.ProdNbr))
        {
            device.Model = info.ProdNbr.Trim();
        }

        if (!string.IsNullOrWhiteSpace(info.Version))
        {
            device.FirmwareVersion = info.Version.Trim();
        }

        if (!string.IsNullOrWhiteSpace(info.ProdType))
        {
            device.ProductType = info.ProdType.Trim();
            device.Category = DeviceCategoryMapper.Map(device.ProductType);
        }

        if (!string.IsNullOrWhiteSpace(info.Soc))
        {
            device.Soc = info.Soc.Trim();
        }

        if (!string.IsNullOrWhiteSpace(info.Architecture))
        {
            device.Architecture = info.Architecture.Trim();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Added device {Serial} at {Address}: {Status}")]
    private partial void LogAdded(string serial, string address, SdkDeviceStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Serial} is already managed, skipped")]
    private partial void LogSkippedManaged(string serial);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Setting the initial password on {Serial} failed: {Reason}")]
    private partial void LogInitialPasswordFailed(string serial, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Probe of {Address} failed: {Reason}")]
    private partial void LogProbeFailed(string address, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Address {Address} now answers as {Actual}, expected {Expected}")]
    private partial void LogSerialMismatch(string address, string expected, string actual);
}
