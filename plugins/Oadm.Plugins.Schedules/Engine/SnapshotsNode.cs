using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

using Oadm.Plugins.Provisioning.Model;
using Oadm.Plugins.Provisioning.Nodes;
using Oadm.Plugins.Shared;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Vapix;

namespace Oadm.Plugins.Schedules.Engine;

/// <summary>Settings of Save snapshots.</summary>
/// <param name="Folder">The folder on the server the pictures go to.</param>
public sealed record SnapshotsSettings(string? Folder = null);

/// <summary>
/// Save snapshots (Schedules only, docs/spec/schedules.md "Save snapshots"): one picture of every sensor of the camera, its
/// first view area in the sensor's highest resolution, stored as the camera sends it in the action's folder as
/// <c>&lt;serial&gt;_&lt;sensor&gt;.jpg</c>. It only reads the camera. A picture is written to a temporary name and renamed,
/// so no half-written picture stands under its name. A run starts fresh: <see cref="DeletePictures"/>.
/// </summary>
public sealed partial class SnapshotsNode : DeviceNode<SnapshotsSettings>
{
    /// <summary>The largest picture stored.</summary>
    public const int MaxPictureBytes = 32 * 1024 * 1024;

    /// <summary>How long the camera has for one picture.</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(60);

    public const string NoVideo = "The device has no video.";
    public const string NoSerial = "The device has no serial number for a file name.";
    public const string NotAPicture = "The device did not send a JPEG picture.";
    public const string TooLarge = "The picture is larger than 32 MB.";

    private const int BufferSize = 81920;

    public override NodeKind Kind => NodeKind.Snapshots;

    public override string Name => "Save snapshots";

    public override string StepName => "Save the snapshots";

    public override object DefaultSettings => new SnapshotsSettings();

    /// <summary>"The folder cannot be written: Access to the path is denied."</summary>
    public static string CannotWrite(string reason) => "The folder cannot be written: " + NodeRules.Sentence(reason, "unknown error");

    /// <summary>The folder of a Save snapshots action in its full form, or null (another action, no usable folder).</summary>
    public static string? FolderOf(FlowNode action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action.Kind == NodeKind.Snapshots
            && NodeSettings.Read<SnapshotsSettings>(action.Settings)?.Folder?.Trim() is { Length: > 0 } folder
            && Path.IsPathFullyQualified(folder) && !folder.Any(char.IsControl)
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))
                : null;
    }

    /// <summary>Folders compared as the server's system does: by case only on Linux.</summary>
    public static StringComparer FolderComparer { get; } = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    [GeneratedRegex(@"^[0-9A-Fa-f]{12}_[0-9]+\.jpg\z")]
    private static partial Regex PictureName();

    [GeneratedRegex(@"^[0-9A-Fa-f]{12}\z")]
    private static partial Regex Serial();

    /// <summary>A picture on its way (a server that stopped mid-write leaves one): ".oadm-", 32 hex characters, ".tmp".</summary>
    [GeneratedRegex(@"^\.oadm-[0-9a-f]{32}\.tmp\z")]
    private static partial Regex TemporaryName();

    /// <summary>A file name OADM gives a picture: 12 hex characters, "_", digits, ".jpg".</summary>
    public static bool IsPictureName(string? name) => name is not null && PictureName().IsMatch(name);

    /// <summary>"B8A44F32A078_1.jpg": the sensor counted from 1; null when the serial number is not 12 hex characters.</summary>
    public static string? FileName(string? serial, int sensor) => serial is not null && Serial().IsMatch(serial)
        ? string.Create(CultureInfo.InvariantCulture, $"{serial.ToUpperInvariant()}_{sensor + 1}.jpg")
        : null;

    /// <summary>
    /// Deletes the pictures of the run before: one pass over the folder's file names, only files OADM names (and its own
    /// leftover temporary files). A file that cannot
    /// be deleted stays; a folder that cannot be read throws.
    /// </summary>
    public static void DeletePictures(string folder, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(folder);
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (!IsPictureName(name) && !TemporaryName().IsMatch(name))
            {
                continue;
            }

            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Open in another program: the new picture replaces it, or the step says why it could not.
            }
        }
    }

    protected override string? CheckSettings(SnapshotsSettings settings, ProfileCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var folder = settings.Folder?.Trim();
        if (string.IsNullOrEmpty(folder))
        {
            return ServerFolderTexts.ChooseFolder;
        }

        return Path.IsPathFullyQualified(folder) && !folder.Any(char.IsControl) ? null : PluginFolder.ChooseOnServer;
    }

    protected override async Task<NodeResult> RunOnAsync(SnapshotsSettings settings, NodeRun run, Guid deviceId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (await run.Host.Devices.FindAsync(deviceId, ct).ConfigureAwait(false) is not { } device)
        {
            return NodeResult.Error(NodeTexts.NotInOadm);
        }

        if (!device.HasVideo)
        {
            return NodeResult.NotNeeded(NoVideo);
        }

        if (FileName(device.Serial, 0) is null)
        {
            return NodeResult.Error(NoSerial);
        }

        var folder = Path.GetFullPath(settings.Folder!.Trim());
        if (!Directory.Exists(folder))
        {
            return NodeResult.Error(CannotWrite(ServerFolderTexts.NotFound));
        }

        var vapix = await run.Host.Vapix.CreateAsync(deviceId, ct).ConfigureAwait(false);
        IReadOnlyList<VideoSource> sensors;
        try
        {
            sensors = SensorViews.FirstViewAreas(await vapix.GetVideoSourcesAsync(ct).ConfigureAwait(false));
        }
        catch (NotSupportedException)
        {
            sensors = [];
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or JsonException)
        {
            return NodeResult.Error("The camera's video sources could not be read: " + NodeRules.Sentence(ex.Message, "no answer"));
        }

        if (sensors.Count == 0)
        {
            sensors = [new VideoSource(1, "Camera", 0, [])];
        }

        var saved = 0;
        var failed = new List<string>();
        foreach (var source in sensors)
        {
            var path = Path.Combine(folder, FileName(device.Serial, source.Sensor)!);
            string? problem;
            try
            {
                problem = await SaveAsync(vapix, source, path, run.Host.Time, ct).ConfigureAwait(false);
            }
            catch (FolderException ex)
            {
                return NodeResult.Error(CannotWrite(ex.Message));
            }

            if (problem is null)
            {
                saved++;
            }
            else
            {
                failed.Add(string.Create(CultureInfo.InvariantCulture, $"Sensor {source.Sensor + 1}: {NodeRules.Sentence(problem, "no picture")}"));
            }
        }

        var done = saved == 1 ? "Saved 1 picture." : string.Create(CultureInfo.InvariantCulture, $"Saved {saved} pictures.");
        if (failed.Count == 0)
        {
            return NodeResult.Success(done);
        }

        return saved == 0 ? NodeResult.Error(string.Join(" ", failed)) : NodeResult.Warning(done + " " + string.Join(" ", failed));
    }

    /// <summary>One picture to <paramref name="path"/>; the reason when the camera gave none. Throws <see cref="FolderException"/> for the folder.</summary>
    private static async Task<string?> SaveAsync(IVapixClient vapix, VideoSource source, string path, TimeProvider time, CancellationToken ct)
    {
        VideoResolution? resolution = source.Resolutions.Count > 0 ? VideoResolutions.Choose(source.Resolutions, int.MaxValue, int.MaxValue) : null;
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(CameraPicture.Uri(source.Camera, resolution), UriKind.Relative));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/jpeg"));
        request.Options.Set(VapixRequestOptions.Timeout, ReadTimeout);
        request.Options.Set(VapixRequestOptions.StreamResponse, true); // the 32 MB limit is checked while it is read
        using var timer = new CancellationTokenSource(ReadTimeout, time);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, ".oadm-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using var response = await vapix.SendAsync(request, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                return DeviceMessages.ForHttpStatus(status) ?? string.Create(CultureInfo.InvariantCulture, $"HTTP {status}");
            }

            if (response.Content.Headers.ContentLength > MaxPictureBytes)
            {
                return TooLarge;
            }

            await using var picture = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var head = new byte[4];
            var length = 0;
            var file = OnFolder(() => new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true));
            await using (file.ConfigureAwait(false))
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = await picture.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
                {
                    if (read > MaxPictureBytes - length)
                    {
                        return TooLarge;
                    }

                    if (length < head.Length)
                    {
                        buffer.AsSpan(0, Math.Min(read, head.Length - length)).CopyTo(head.AsSpan(length));
                    }

                    length += read;
                    await OnFolderAsync(() => file.WriteAsync(buffer.AsMemory(0, read), ct)).ConfigureAwait(false);
                }

                await OnFolderAsync(() => new ValueTask(file.FlushAsync(ct))).ConfigureAwait(false);
            }

            if (length < head.Length || !CameraPicture.IsJpeg(head))
            {
                return NotAPicture;
            }

            OnFolder(() =>
            {
                File.Move(temporary, path, overwrite: true);
                return true;
            });
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DeviceMessages.Timeout(ReadTimeout);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return DeviceMessages.Unreachable(ex.Message);
        }
        finally
        {
            try
            {
                File.Delete(temporary); // gone after a rename: nothing to do
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The folder is gone or closed: the step already says so.
            }
        }
    }

    private static T OnFolder<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FolderException(ex.Message, ex);
        }
    }

    private static async Task OnFolderAsync(Func<ValueTask> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FolderException(ex.Message, ex);
        }
    }

    /// <summary>A failure of the folder, not of the camera: the step ends.</summary>
    private sealed class FolderException(string message, Exception inner) : InvalidOperationException(message, inner);
}
