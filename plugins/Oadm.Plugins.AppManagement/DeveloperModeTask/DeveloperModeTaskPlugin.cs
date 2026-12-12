using Oadm.Plugins.Acap;
using Oadm.Plugins.AppManagement.DeveloperModeTask;
using Oadm.Plugins.Shared;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Tasks;
using Oadm.Sdk.Vapix;

namespace Oadm.Plugins.AppManagement;

/// <summary>
/// Task "Turn on Developer Mode" (docs/spec/development-center.md "Developer Mode"): AXIS OS 13+ cameras with <c>oak</c> 1.x
/// and <c>application</c> 1.x. Reads the owner authentication key on the camera, gets the Developer Mode app signed for that
/// one camera from Axis with the MyAxis sign-in of the user who started the task (<see cref="ITaskExecutionContext.AxisDeveloperMode"/>),
/// installs it with the Applications plugin's own reader, checks and upload (linked source: <see cref="EapReader"/>,
/// <see cref="AcapCompatibility"/>, <see cref="ApplicationApiClient"/>) and checks that it is listed and running. Nothing is
/// written before step 3; a refusal of Axis or the camera changes nothing. No dialog, no settings.
/// </summary>
public sealed class DeveloperModeTaskPlugin : ITaskPlugin
{
    public const string StepReadKey = "Read the owner authentication key";
    public const string StepGetApp = "Get the Developer Mode app from Axis";
    public const string StepInstall = "Install the Developer Mode app";
    public const string StepCheck = "Check that Developer Mode is on";

    public const string NotRunning = "The Developer Mode app is installed but does not run.";
    public const string NotListed = "The camera reported success but the Developer Mode app is not in its application list.";

    /// <summary>The vendor ID line of the log.</summary>
    public static string VendorLine(string id) => "Vendor ID for your apps: " + id;

    private static readonly Version Oak = new(1, 0);
    private static readonly Version Application = new(1, 0);

    private readonly TimeProvider _time;
    private readonly TimeSpan _verifyInterval;
    private readonly TimeSpan _verifyTimeout;

    public DeveloperModeTaskPlugin()
        : this(TimeProvider.System, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(60))
    {
    }

    /// <summary>Tests pass a fake clock and short waits for the running check.</summary>
    public DeveloperModeTaskPlugin(TimeProvider time, TimeSpan verifyInterval, TimeSpan verifyTimeout)
    {
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _verifyInterval = verifyInterval;
        _verifyTimeout = verifyTimeout;
    }

    public string Id => DeveloperMode.TaskPluginId;

    public string DisplayName => DeveloperMode.TaskName;

    public string? IconKey => "app";

    public string Group => TaskGroups.Applications;

    public bool ShowInToolbar => false;

    /// <summary>No dialog and no warning (decision 2026-12-12).</summary>
    public bool RequiresDialog => false;

    public string GetTaskName(string? payloadJson) => DeveloperMode.TaskName;

    /// <summary>No settings: an empty object, so agents run it through the task tools.</summary>
    public Type? PayloadType => typeof(DeveloperModePayload);

    public IReadOnlyList<PermissionDefinition> Permissions { get; } =
    [
        new(DeveloperMode.RunPermission, DeveloperMode.TaskName, "Install Axis's Developer Mode app on cameras with AXIS OS 13 or later."),
    ];

    public IReadOnlyList<string>? RequiredPermissions(string? payloadJson) => [DeveloperMode.RunPermission];

    /// <summary>AXIS OS 13 or later with the key and Application APIs in the cached list.</summary>
    public static bool Fits(IDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return DeveloperMode.IsAvailableOn(device.FirmwareVersion)
            && CachedApiCheck.Supports(device.Apis, DeveloperMode.OakApiId, Oak)
            && CachedApiCheck.Supports(device.Apis, AcapPlugin.ApplicationApiId, Application);
    }

    public bool CanRun(IDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.Status is DeviceStatus.Ok or DeviceStatus.Unknown && Fits(device);
    }

    public string? NotSupportedReason(IDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return TaskSupportReasons.ForStatus(device)
            ?? (!DeveloperMode.IsAvailableOn(device.FirmwareVersion) ? TaskSupportReasons.NeedsFirmware(DeveloperMode.MinAxisOs, device)
                : TaskSupportReasons.NeedsApi("the owner authentication key and the Application API", device));
    }

    public async Task ExecuteAsync(ITaskExecutionContext ctx, IDeviceInfo device, string? payloadJson, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(device);
        ctx.PlanSteps(StepReadKey, StepGetApp, StepInstall, StepCheck);
        var axis = ctx.AxisDeveloperMode;

        string oak;
        BasicDeviceInfo info;
        using (var step = ctx.BeginStep(StepReadKey))
        {
            // Device safety: the APIs and AXIS OS fresh from the camera before anything else.
            var apis = await ctx.Vapix.GetApiListAsync(ct).ConfigureAwait(false);
            apis.Require(DeveloperMode.OakApiId, DeveloperMode.OakApiMinVersion);
            apis.Require(AcapPlugin.ApplicationApiId, AcapPlugin.ApplicationApiMinVersion);
            info = await ctx.Vapix.GetBasicDeviceInfoAsync(ct).ConfigureAwait(false);
            if (!DeveloperMode.IsAvailableOn(info.Version))
            {
                throw new DeviceNotCompatibleException($"Developer Mode needs AXIS OS {DeveloperMode.MinAxisOs} or later (this camera has {info.Version}). Nothing was changed.");
            }

            if (axis is null)
            {
                throw new InvalidOperationException(AxisServiceTexts.NotSupported + " Nothing was changed.");
            }

            if (!axis.HasSession)
            {
                throw new InvalidOperationException(DeveloperMode.SignIn);
            }

            oak = await OakClient.GetOakAsync(ctx.Vapix, ct).ConfigureAwait(false);
            step.Complete("Read from the camera"); // the key itself is never shown or logged
        }

        AxisDeveloperModeApp app;
        using (var step = ctx.BeginStep(StepGetApp))
        {
            try
            {
                app = await axis.GetAppAsync(device.Serial, oak, ct).ConfigureAwait(false);
            }
            catch (AxisServiceException ex)
            {
                throw new InvalidOperationException(ex.SignInExpired ? AxisServiceTexts.Expired : WithNothingChanged(ex.Message), ex);
            }
            finally
            {
                oak = string.Empty;
            }

            step.Complete(app.FileName);
        }

        var client = new ApplicationApiClient(ctx.Vapix);
        EapManifest package;
        using (var step = ctx.BeginStep(StepInstall))
        {
            using (var read = new MemoryStream(app.Content, writable: false))
            {
                try
                {
                    package = await EapReader.ReadAsync(read, ct).ConfigureAwait(false);
                }
                catch (InvalidEapException ex)
                {
                    throw new InvalidOperationException("The app from Axis is not a valid package: " + ex.Message + " Nothing was changed.", ex);
                }
            }

            var allowUnsigned = await client.TryGetAllowUnsignedAsync(ct).ConfigureAwait(false);
            var installed = await client.ListAsync(ct).ConfigureAwait(false);
            var facts = new AcapDeviceFacts
            {
                Architecture = info.Architecture,
                FirmwareVersion = info.Version,
                AllowUnsigned = allowUnsigned,
                Model = info.ProdNbr,
                ShortName = info.ProdShortName,
                Soc = info.Soc,
            };
            var same = installed.FirstOrDefault(a => string.Equals(a.Name, package.AppName, StringComparison.Ordinal));
            var report = AcapCompatibility.Check(package, facts, same, allowDowngrade: false, installed);
            if (!report.IsCompatible)
            {
                foreach (var problem in report.Problems)
                {
                    ctx.Log(TaskLogLevel.Error, problem);
                }

                throw new InvalidOperationException(string.Join(" ", report.Problems) + " Nothing was changed.");
            }

            using (var upload = new MemoryStream(app.Content, writable: false))
            {
                await client.UploadAsync(upload, app.FileName, null, ct).ConfigureAwait(false);
            }

            ctx.Log(TaskLogLevel.Info, $"{package.DisplayName} {package.Version}: {report.KindText}.");
            step.Complete($"{package.DisplayName} {package.Version}");
        }

        using (var step = ctx.BeginStep(StepCheck))
        {
            var found = await WaitRunningAsync(client, package.AppName, ct).ConfigureAwait(false);
            if (found is null)
            {
                throw new InvalidOperationException(NotListed);
            }

            if (!found.IsRunning)
            {
                await client.ControlAsync(AcapControlAction.Start, package.AppName, ct).ConfigureAwait(false);
                found = await WaitRunningAsync(client, package.AppName, ct).ConfigureAwait(false);
                if (found is not { IsRunning: true })
                {
                    throw new InvalidOperationException(NotRunning);
                }
            }

            step.Complete($"{found.DisplayName} is running");
        }

        try
        {
            if (await axis.VendorIdAsync(ct).ConfigureAwait(false) is { } vendor && !string.IsNullOrWhiteSpace(vendor))
            {
                ctx.Log(TaskLogLevel.Info, VendorLine(vendor.Trim()));
            }
        }
        catch (AxisServiceException ex)
        {
            ctx.Log(TaskLogLevel.Warning, "The vendor ID could not be read: " + ex.Message);
        }
    }

    /// <summary>The app in the list, waiting up to the verify time for it to run (the camera starts it after the install).</summary>
    private async Task<InstalledApplication?> WaitRunningAsync(ApplicationApiClient client, string name, CancellationToken ct)
    {
        var until = _time.GetUtcNow() + _verifyTimeout;
        while (true)
        {
            var app = (await client.ListAsync(ct).ConfigureAwait(false)).FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal));
            if (app is null || app.IsRunning || _time.GetUtcNow() >= until)
            {
                return app;
            }

            await Task.Delay(_verifyInterval, _time, ct).ConfigureAwait(false);
        }
    }

    private static string WithNothingChanged(string message)
    {
        var text = message.Trim();
        return text.EndsWith("Nothing was changed.", StringComparison.Ordinal) ? text : text.TrimEnd('.') + ". Nothing was changed.";
    }
}

/// <summary>The settings of Turn on Developer Mode: none.</summary>
[System.ComponentModel.Description("Turn on Developer Mode takes no settings.")]
public sealed record DeveloperModePayload;
