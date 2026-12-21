using Avalonia.Controls;
using Avalonia.Platform.Storage;

using Oadm.Sdk.Client;
using Oadm.Sdk.Devices;

namespace Oadm.Plugins.Firmware.Client;

/// <summary>Client part of "Upgrade AXIS OS": shows <see cref="FirmwareDialogWindow"/> and returns the payload.</summary>
public sealed class FirmwareTaskDialog : ITaskPluginDialog
{
    public string PluginId => FirmwareTaskPluginIds.PluginId;

    public async Task<string?> ShowAsync(ITaskDialogContext ctx, IReadOnlyList<IDeviceInfo> devices, Window owner) =>
        (await ShowForDevicesAsync(ctx, devices, owner).ConfigureAwait(true))?.PayloadJson;

    /// <summary>Runs only on the devices that install a file (not the ones up to date or without a file for them).</summary>
    public async Task<TaskDialogResult?> ShowForDevicesAsync(ITaskDialogContext ctx, IReadOnlyList<IDeviceInfo> devices, Window owner)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(owner);

        var window = new FirmwareDialogWindow();
        using var vm = new FirmwareDialogViewModel(ctx, devices, new StorageFirmwareFileSource(window));
        if (ctx.MyAxis is { } myAxis)
        {
            vm.SignInHandler = () => myAxis.SignInAsync(window);
        }

        window.DataContext = vm;
        using var cts = new CancellationTokenSource();
        window.Closed += (_, _) => cts.Cancel();
        _ = LoadStatusSafeAsync(vm, cts.Token);
        _ = LoadOnlineSafeAsync(vm, cts.Token);
        var payload = await window.ShowDialog<string?>(owner).ConfigureAwait(true);
        return payload is null ? null : new TaskDialogResult(payload, vm.RunDevices);
    }

    private static async Task LoadOnlineSafeAsync(FirmwareDialogViewModel vm, CancellationToken ct)
    {
        try
        {
            await vm.LoadOnlineAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // dialog closed
        }
    }

    private static async Task LoadStatusSafeAsync(FirmwareDialogViewModel vm, CancellationToken ct)
    {
        try
        {
            await vm.LoadStatusAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // dialog closed
        }
    }
}

/// <summary>File picker and size reader backed by the window's storage provider and the local file system.</summary>
public sealed class StorageFirmwareFileSource(TopLevel topLevel) : IFirmwareFileSource
{
    public async Task<IReadOnlyList<string>> PickAsync()
    {
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose AXIS OS files",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("AXIS OS files (*.bin)") { Patterns = ["*.bin"] },
                FilePickerFileTypes.All,
            ],
        }).ConfigureAwait(true);
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public async Task<string?> PickFolderAsync()
    {
        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose the folder with the AXIS OS files" }).ConfigureAwait(true);
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    public Task<IReadOnlyList<string>> ListFolderAsync(string folder, CancellationToken ct) => Task.Run<IReadOnlyList<string>>(
        () =>
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = FolderDepth, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
            var files = new List<string>();
            foreach (var file in Directory.EnumerateFiles(folder, "*.bin", options))
            {
                ct.ThrowIfCancellationRequested();
                files.Add(file);
            }

            return files;
        },
        ct);

    /// <summary>Levels of subfolders that are read (a folder per model, per version), so a whole drive does not take forever.</summary>
    private const int FolderDepth = 3;

    public Task<long> GetSizeAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException("The file does not exist.", path);
        }

        return Task.FromResult(info.Length);
    }
}
